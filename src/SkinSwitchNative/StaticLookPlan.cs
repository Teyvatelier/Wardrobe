using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal record StaticLookPlan(string Source,DrawAxis[] Axes,List<Choice> Initial,HashSet<string> Files,HashSet<string> Mapped,
    Func<int[],List<Choice>> Select,Func<DrawAxis,int[],bool> Visible,Dictionary<string,ControlForms> ModelControls=null);

internal sealed partial class ModManifest {
    static readonly Regex BranchLine=new(@"^(if|else\s*if|elif)\s+(.+)$",RegexOptions.IgnoreCase);
    static readonly Regex TestValue=new("^("+ManifestLinks.Variable+@")\s*(==|!=|<=|>=|<|>)\s*(-?\d+)$");
    static readonly Regex TruthTest=new(@"^(!?)\s*("+ManifestLinks.Variable+")$");
    static Match ParseTest(string term){
        var truth=TruthTest.Match(term);
        return TestValue.Match(truth.Success?truth.Groups[2].Value+(truth.Groups[1].Length==0?"!=0":"==0"):term);
    }
    static bool Compare(int actual,string op,int expected)=>op switch {
        "=="=>actual==expected,"!="=>actual!=expected,"<"=>actual<expected,"<="=>actual<=expected,">"=>actual>expected,">="=>actual>=expected,_=>false};
    static readonly Regex TexFxComponent=new(@"^CommandList\\TexFx\\(?:C|Component)(?:\.[01])?$",RegexOptions.IgnoreCase);

    // Interpret only static resource bindings and explicit draw ranges. The key table is
    // evaluated one selected row at a time, including columns that change together.
    internal StaticLookPlan StaticLooks(Costume costume,string path,HashSet<string> notices,bool linked=false,Dictionary<string,string> missingControls=null) {
        costume=CharacterCatalog.Current.WithNativeBody(costume);
        var hashes=costume.Components.SelectMany(c=>new[]{c.Ib,c.Position,c.Blend,c.Texcoord}.Concat(c.Materials.Select(m=>m.Hash))).ToHashSet(Ci);
        bool AuxiliaryHide(Dictionary<string,string> row)=>!row.ContainsKey("match_first_index") && Ci.Equals(row.GetValueOrDefault("ib"),"null") &&
            Ci.Equals(row.GetValueOrDefault("handling"),"skip") && Commands(row).All(l=>BranchLine.IsMatch(l) || Ci.Equals(l,"endif") ||
                l.Split('=',2)[0].Trim().ToLowerInvariant() is "hash" or "match_priority" or "ib" or "handling");
        // A dispatcher can choose its vertex streams and legacy IBs in separate
        // command lists. Keep plausible groups until the selected streams are known.
        var declaredHashes=overrides.Select(o=>o["hash"]).ToHashSet(Ci);
        var anchors=costume.Components.Where(c=>c.Layout!=null && !declaredHashes.Contains(c.Ib) &&
            new[]{c.Position,c.Blend,c.Texcoord}.All(h=>h.Length>0 && declaredHashes.Contains(h))).ToArray();
        var deferred=overrides.Where(o=>!hashes.Contains(o["hash"])).GroupBy(o=>o["hash"],Ci)
            .Where(g=>g.Any(o=>Commands(o).Any(l=>l.StartsWith("run",StringComparison.OrdinalIgnoreCase))) &&
                anchors.Any(c=>c.First.SequenceEqual(g.Where(o=>o.ContainsKey("match_first_index"))
                    .Select(o=>int.TryParse(o["match_first_index"],out int n)?n:-1).Order())))
            .Select(g=>g.Key).ToHashSet(Ci);
        var matching=sections.Where(s=>overrides.Contains(s.Values) && (hashes.Contains(s.Values["hash"]) || deferred.Contains(s.Values["hash"]) || AuxiliaryHide(s.Values))).ToArray();
        var roots=matching.Where(s=>!StateMarker(Commands(s.Values))).ToArray();
        var lists=sections.Where(s=>s.Name.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase)).ToLookup(s=>s.Name,s=>s.Values,Ci);
        var reachable=new HashSet<Dictionary<string,string>>();
        var calls=new List<(Dictionary<string,string> Caller,Dictionary<string,string> Target)>();
        var rangeSections=new HashSet<Dictionary<string,string>>();
        var pending=new Stack<Dictionary<string,string>>(roots.Select(r=>r.Values));
        while(pending.TryPop(out var s)){
            if(!reachable.Add(s))continue;
            foreach(string l in Commands(s)){
                var pair=l.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)continue;
                if(IsRangeDraw(pair[0],pair[1]))rangeSections.Add(s);
                if(Ci.Equals(pair[0],"run"))foreach(var next in lists[pair[1]]){pending.Push(next);calls.Add((s,next));}
            }
        }
        bool EffectLine(string line)=>line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && (IsEffectSlot(k)||IsTextureEffect(k,v));
        bool OpacityLine(string l)=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && (Ci.Equals(k,"ps-t69")||IsTextureEffect(k,v));
        var effectLists=calls.Select(c=>c.Target).Distinct().Where(s=>Commands(s).Any(EffectLine) && !Commands(s).Any(OpacityLine) &&
            Commands(s).All(l=>EffectLine(l)||BranchLine.IsMatch(l)||Ci.Equals(l,"else")||Ci.Equals(l,"endif"))).ToHashSet();
        var commands=reachable.Except(effectLists).SelectMany(Commands).ToArray();
        var conditions=commands.Select(l=>BranchLine.Match(l)).Where(m=>m.Success).Select(m=>m.Groups[2].Value).ToArray();
        if(conditions.Length==0 && !calls.Any(c=>Commands(c.Target).Any(OpacityLine)) && !commands.Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
            Ci.Equals(k,"run") && TexFxComponent.IsMatch(v)))return null;
        var variables=conditions.SelectMany(l=>Regex.Matches(l,ManifestLinks.Variable).Select(m=>m.Value)).ToHashSet(Ci);
        var computed=ComputedSelectors(variables).ToArray();
        var outfit=computed.Length==0?OutfitAssignments(variables,roots.Select(r=>r.Values).ToArray()):null;
        var visibility=VisibilityMarkers(costume,variables,out var directPresence);
        bool sharedMaps=costume.Components.SelectMany(c=>c.Materials.Where(m=>matching.Any(s=>Ci.Equals(s.Values["hash"],c.Ib)))
            .Select(m=>(m.Stem,Slot:Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+m.Stem)??m.Slot)))
            .Where(m=>m.Slot!=null).GroupBy(m=>m.Slot,Ci).Any(g=>g.Select(m=>m.Stem).Distinct(Ci).Skip(1).Any());
        // Keep the ordinary fast path for simple geometry-only draw menus.
        if(!linked && !sharedMaps && computed.Length==0 && outfit==null && visibility.Count==0 && reachable.Count==roots.Length && !conditions.Any(s=>s.Contains('(')) &&
            !variables.Any(v=>!defaults.ContainsKey(v) && conditions.Contains(v[1..],Ci)) &&
            !commands.Any(l=>l.Contains("||") || l.Contains(@"\TexFx\",StringComparison.OrdinalIgnoreCase)) &&
            !reachable.Any(s=>Commands(s).Any(l=>BranchLine.IsMatch(l)) && Commands(s).SkipWhile(l=>!BranchLine.IsMatch(l))
                .Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var key,_] && DrawBinding.IsMatch(key))))return null;
        Dictionary<string,DrawCondition> expressions;
        try{expressions=conditions.Distinct(Ci).ToDictionary(s=>s,DrawCondition.Parse,Ci);}
        catch(InvalidDataException ex){notices.Add(Locale.Text("report.detail",Path.GetFileName(path),ex.Message));return null;}
        var termsInConditions=expressions.Values.SelectMany(e=>e.Terms()).Concat(outfit?.Bank.Terms??Enumerable.Empty<string>()).Distinct(Ci).ToArray();
        var derived=computed.Select(s=>s.Target).ToHashSet(Ci);
        var keyTable=computed.Length==0 && outfit==null?KeyedTable(path,variables,conditions):null;
        var drivers=outfit?.Drivers??new(Ci);
        if(outfit!=null){
            derived.UnionWith(outfit.Bank.Targets);
            derived.UnionWith(outfit.Updates.SelectMany(b=>b.Targets).Where(v=>!cycles.ContainsKey(v)));
            variables.UnionWith(outfit.Bank.Sources);
            variables.UnionWith(drivers);
        }
        if(keyTable!=null)derived.Add(keyTable.Index);
        if(computed.Any(s=>s.Inputs.Any(derived.Contains)))return null;
        variables.UnionWith(computed.SelectMany(s=>s.Inputs));
        var formInputs=computed.Select(s=>s.Test).Concat(derived).Concat(drivers).ToHashSet(Ci);
        if(matching.Except(roots).SelectMany(s=>Commands(s.Values)).Select(l=>l.Split('=',2)[0].Trim())
            .Any(k=>variables.Contains(k) && !formInputs.Contains(k)))return null;
        var initialState=new Dictionary<string,int>(outfit?.Declared??defaults,Ci);
        var inferred=new HashSet<string>(Ci);
        var visibilityOptions=new HashSet<string>(Ci);
        foreach(var variable in variables.Where(v=>!initialState.ContainsKey(v))){
            // Some exports spell the same undeclared visibility flag both with and
            // without '$'. Only infer it for isolated, literal triangle draws.
            if(variable.StartsWith('$') && !variable.Contains('\\') && conditions.Contains(variable[1..],Ci) &&
                conditions.Contains(variable,Ci) && packageVariableWrite?.Invoke(variable)!=true &&
                sections.All(s=>!Commands(s.Values).Any(l=>Ci.Equals(Regex.Replace(l.Split('=',2)[0].Trim(),@"^(pre|post)\s+","",RegexOptions.IgnoreCase),variable))) &&
                reachable.All(s=>OnlyGuardsDraws(Commands(s),variable))){
                visibilityOptions.Add(variable);initialState[variable]=1;continue;
            }
            var terms=termsInConditions
                .Where(term=>Regex.Matches(term,ManifestLinks.Variable).Any(m=>Ci.Equals(m.Value,variable))).Select(ParseTest).ToArray();
            if(missingControls?.ContainsKey(variable)!=true || terms.Length==0 || terms.Any(t=>!t.Success || t.Groups[2].Value!="==") ||
                packageVariableWrite?.Invoke(variable)==true || commands.Any(l=>Ci.Equals(l.Split('=',2)[0].Trim(),variable)))return null;
            var values=terms.Select(t=>int.TryParse(t.Groups[3].Value,out int value)?(int?)value:null).Distinct().ToArray();
            if(values.Length is <2 or >32 || !values.Contains(0) || values.Contains(null))return null;
            inferred.Add(variable);initialState[variable]=0;
        }
        // A frame counter refreshed by a visible draw and decremented after present
        // denotes the equipped character. Evaluate its consumers while equipped.
        var counters=new HashSet<string>(Ci);
        foreach(string variable in variables.Where(v=>defaults.GetValueOrDefault(v)==0)){
            var decrement="post "+variable+" = "+variable+" - 1";
            if(!sections.Where(s=>Ci.Equals(s.Name,"Present")).Any(s=>Commands(s.Values).Contains(decrement,Ci)))continue;
            var writes=commands.Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries)).Where(p=>p.Length==2 && Ci.Equals(p[0],variable))
                .Select(p=>p[1]).Distinct().ToArray();
            if(writes.Length==1 && int.TryParse(writes[0],out int value) && value>0){
                initialState[variable]=value;counters.Add(variable);
            }
        }
        var axes=new List<DrawAxis>();var used=new HashSet<string>(Ci);
        var dependencies=new Dictionary<string,(string Variable,int Value)>(Ci);
        var keyRequirements=new Dictionary<string,(string Variable,int Value)[]>(Ci);
        if(keyTable!=null){
            axes.AddRange(keyTable.Axes);
            foreach(var (key,gate) in keyTable.Gates)dependencies[key]=gate;
        }
        foreach(var (name,section) in sections){
            if(!name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) || !Ci.Equals(section.GetValueOrDefault("type"),"cycle") || !section.ContainsKey("key"))continue;
            var cols=section.Where(k=>variables.Contains(k.Key) && !drivers.Contains(k.Key)).Select(k=>(k.Key,Parts:k.Value.Split(',',StringSplitOptions.TrimEntries))).ToArray();
            if(cols.Length==0 || cols.All(c=>c.Parts.Length==1))continue;
            // Some exporters repeat the last value of a column. A trailing
            // duplicate cannot introduce a new look once all columns have ended.
            int n=cols.Min(c=>c.Parts.Length);
            if(n is <2 or >64 || cols.Any(c=>c.Parts.Length>64 || c.Parts.Skip(n).Any(t=>t!=c.Parts[n-1]) ||
                c.Parts.Any(t=>!int.TryParse(t,out _)) || !used.Add(c.Key)))return null;
            var names=cols.Select(c=>c.Key).ToArray();
            var rows=Enumerable.Range(0,n).Select(i=>cols.Select(c=>int.Parse(c.Parts[i])).ToArray()).ToList();
            var initial=names.Select(v=>initialState[v]).ToArray();int start=rows.FindIndex(row=>row.SequenceEqual(initial));
            if(start<0){rows.Insert(0,initial);start=0;}
            string key=path+"|"+name;
            if(sections.Count(s=>Ci.Equals(s.Name,name))>1)key+="|"+names[0];
            axes.Add(new(key,name,names,rows.ToArray(),start,drawLabels,keyText.GetValueOrDefault(section)?.ForColumns(section,names)));
            var deps=(section.GetValueOrDefault("condition")??"").Split("&&",StringSplitOptions.TrimEntries).Select(ParseTest)
                .ToArray();
            var required=deps.Where(m=>m.Success && m.Groups[2].Value=="==" && variables.Contains(m.Groups[1].Value) &&
                    !names.Contains(m.Groups[1].Value,Ci) && int.TryParse(m.Groups[3].Value,out _))
                .Select(m=>(Variable:m.Groups[1].Value,Value:int.Parse(m.Groups[3].Value))).ToArray();
            if(required.Length==1)dependencies[key]=required[0];
            else if(required.Length>1 && required.Length==deps.Length){
                dependencies[key]=required[0];
                keyRequirements[key]=required;
            }
        }
        // A state set by the game can still describe explicit static outfits in the manifest.
        var fixedConstants=new HashSet<string>(Ci);
        var runtimeWrites=sections.Where(s=>!Ci.Equals(s.Name,"Constants")).SelectMany(s=>Commands(s.Values))
            .Select(l=>l.Split('=',2)[0].Trim()).Select(k=>Regex.Replace(k,@"^(?:pre|post)\s+","",RegexOptions.IgnoreCase)).ToHashSet(Ci);
        foreach(string v in variables.Except(used,Ci).Except(derived,Ci).Except(counters,Ci)){
            if(visibilityOptions.Contains(v)){
                axes.Add(new(path+"|"+v,v,[v],[new[]{1},new[]{0}],0,drawLabels));continue;
            }
            // Reduced editions can retain the full conditional program while
            // omitting both its keys and the corresponding variant assets.
            if(!inferred.Contains(v) && !HasSwitching && missingResources.Count>0 && !runtimeWrites.Contains(v) && packageVariableWrite?.Invoke(v)!=true){
                fixedConstants.Add(v);continue;
            }
            var values=termsInConditions.Select(ParseTest)
                .Where(m=>m.Success && Ci.Equals(m.Groups[1].Value,v) && m.Groups[2].Value=="==")
                .Select(m=>int.TryParse(m.Groups[3].Value,out int value)?value:(int?)null).OfType<int>().Append(initialState[v]).Distinct().Order().ToArray();
            // The observed renderer writes one and the frame reset writes zero,
            // even when the consumer spells the second branch just "else".
            if(visibility.Values.Contains(v,Ci))values=new[]{0,1,defaults[v]}.Distinct().Order().ToArray();
            KeyText labels=null;
            if(drivers.Contains(v)){
                var comparisonsForDriver=termsInConditions.Select(ParseTest).Where(t=>t.Success && Ci.Equals(t.Groups[1].Value,v) && int.TryParse(t.Groups[3].Value,out _))
                    .Select(t=>(Op:t.Groups[2].Value,Value:int.Parse(t.Groups[3].Value))).Distinct().ToArray();
                var literals=sections.SelectMany(s=>Commands(s.Values)).Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
                    .Where(p=>p.Length==2 && Ci.Equals(p[0],v) && int.TryParse(p[1],out _)).Select(p=>int.Parse(p[1]));
                var candidates=new[]{initialState[v]}.Concat(cycles.GetValueOrDefault(v)??[]).Concat(literals).Concat(values);
                values=candidates.DistinctBy(n=>string.Concat(comparisonsForDriver.Select(t=>Compare(n,t.Op,t.Value)?'1':'0'))).Order().ToArray();
                labels=PaletteNames(v,values,roots.Select(r=>r.Values));
            }
            if(values.Length>1 && values.Length<=32)axes.Insert(0,new(path+"|"+v,v,[v],values.Select(n=>new[]{n}).ToArray(),Array.IndexOf(values,initialState[v]),drawLabels,labels));
        }
        // A linked preset can put all of its controls behind the same outer
        // guard, including controls read in lists several calls away.
        var readsByGuard=new Dictionary<string,HashSet<(string,int)>>(Ci);
        var meshGates=new HashSet<(string,int)>();
        foreach(var root in roots){
            var contents=Commands(root.Values).Where(l=>!Regex.IsMatch(l,@"^(?:hash|match_priority|match_first_index)\s*=",RegexOptions.IgnoreCase) &&
                !counters.Contains(l.Split('=',2)[0].Trim())).ToArray();
            (string,int) gate=default;
            var branch=contents.Length>0?BranchLine.Match(contents[0]):Match.Empty;
            var test=branch.Success?ParseTest(branch.Groups[2].Value):Match.Empty;
            if(test.Success && test.Groups[2].Value=="==" && int.TryParse(test.Groups[3].Value,out int n)){
                int depth=1;
                for(int i=1;i<contents.Length;i++){
                    string line=contents[i];
                    if(line.StartsWith("if ",StringComparison.OrdinalIgnoreCase))depth++;
                    else if(Ci.Equals(line,"endif"))depth--;
                    else if(depth==1 && (Ci.Equals(line,"else") || BranchLine.IsMatch(line)))break;
                    if(depth==0){if(i==contents.Length-1)gate=(test.Groups[1].Value,n);break;}
                }
            }
            if(contents.Any(l=>Regex.IsMatch(l,@"^(?:vb[01]|ib)\s*=",RegexOptions.IgnoreCase)))meshGates.Add(gate);
            var stack=new Stack<Dictionary<string,string>>();stack.Push(root.Values);
            var visited=new HashSet<Dictionary<string,string>>();
            while(stack.TryPop(out var section)){
                if(!visited.Add(section))continue;
                foreach(string line in Commands(section)){
                    var b=BranchLine.Match(line);
                    if(b.Success)foreach(Match v in Regex.Matches(b.Groups[2].Value,ManifestLinks.Variable)){
                        if(!readsByGuard.TryGetValue(v.Value,out var set))readsByGuard[v.Value]=set=[];
                        set.Add(gate);
                    }
                    if(line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var val] && Ci.Equals(k,"run"))
                        foreach(var called in lists[val])stack.Push(called);
                }
            }
        }
        foreach(var a in axes){
            var scopes=a.Variables.SelectMany(v=>readsByGuard.GetValueOrDefault(v)??[]).Distinct().ToArray();
            if(scopes is [{Item1:not null} outer] && !a.Variables.Contains(outer.Item1,Ci))dependencies[a.Key]=outer;
        }
        if(meshGates.Count==1 && meshGates.First() is {Item1:not null} master && initialState.GetValueOrDefault(master.Item1)==master.Item2 &&
            roots.All(s=>!Commands(s.Values).Any(l=>DrawBinding.IsMatch(l.Split('=',2)[0].Trim())) ||
                Commands(s.Values).Any(l=>BranchLine.IsMatch(l) && Regex.Matches(l,ManifestLinks.Variable).Any(m=>Ci.Equals(m.Value,master.Item1)))))
            axes.RemoveAll(a=>a.Variables.Length==1 && Ci.Equals(a.Variables[0],master.Item1));
        axes=axes.OrderBy(a=>dependencies.ContainsKey(a.Key)).ToList();
        // Observe the calling branch as well as the conditions inside a local
        // command list. An unrelated package's selector must stay out of this look.
        var gateLines=roots.Select(s=>Commands(s.Values));
        if(linked && calls.Count>0){
            var expanded=new List<string>();
            int steps=0;
            bool Inline(Dictionary<string,string> section,int depth){
                if(depth>8)return false;
                foreach(string line in Commands(section)){
                    if(++steps>65536)return false;
                    if(line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && Ci.Equals(k,"run") && lists.Contains(v)){
                        foreach(var target in lists[v])if(!Inline(target,depth+1))return false;
                    }else expanded.Add(line);
                }
                return true;
            }
            gateLines=roots.All(r=>Inline(r.Values,0))?[expanded]:[];
        }
        var gates=NestedAxisGates(gateLines,axes,dependencies,computed.Length==0 && (calls.Count==0 || linked));
        Dictionary<string,int> State(int[] rows,HashSet<string> sources=null){
            var values=new Dictionary<string,int>(initialState,Ci);
            for(int i=0;i<axes.Count;i++){
                if(keyTable!=null && keyTable.Gates.TryGetValue(axes[i].Key,out var gate) && values[gate.Variable]!=gate.Value)continue;
                for(int j=0;j<axes[i].Variables.Length;j++)values[axes[i].Variables[j]]=axes[i].Rows[rows[i]][j];
            }
            foreach(var selector in computed)selector.Apply(values);
            keyTable?.Apply(values);
            outfit?.Resolve(values,sources);
            return values;
        }
        var files=new HashSet<string>(Ci);
        // If the only draw is inside a disabled call, the group must stay empty.
        var callers=calls.ToLookup(edge=>edge.Target,edge=>edge.Caller);
        var ranges=new Queue<Dictionary<string,string>>(rangeSections);
        while(ranges.TryDequeue(out var targetSection))
            foreach(var caller in callers[targetSection])if(rangeSections.Add(caller))ranges.Enqueue(caller);
        var unresolved=new HashSet<string>(Ci);
        var missingTexturesUsed=new HashSet<string>(Ci);
        var adjustments=new HashSet<string>();
        foreach(string v in visibilityOptions)adjustments.Add(Locale.Text("staticLookPlan.TheIniUsesWithoutAnInitialValueThe", v));
        if(inferred.Count>0)adjustments.Add(Locale.Text("staticLookPlan.TheArchiveIsMissingExternalSelectorsTheEditor"));
        var comparisons=termsInConditions.ToDictionary(t=>t,t=>ParseTest(visibilityOptions.Contains("$"+t)?"$"+t:t),Ci);
        var indexSizes=new Dictionary<ImportFile,int>();
        foreach(string line in commands){
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2 || !DrawBinding.IsMatch(pair[0]) || IsEffectSlot(pair[0])&&!Ci.Equals(pair[0],"ps-t69"))continue;
            string target=StripRef(pair[1]);
            if(Binding(pair[0],target).File is {} f)files.Add(f.Name);
            else if(missingResources.ContainsKey(target))unresolved.Add(target);
        }
        var rules=HideRules(costume).ToArray();
        bool textureTable=!commands.Any(l=>Regex.IsMatch(l,@"^(?:vb[01]|ib|drawindexed)\s*=",RegexOptions.IgnoreCase)) &&
            roots.Any(r=>costume.Components.Any(c=>c.Materials.Any(m=>Ci.Equals(m.Hash,r.Values["hash"]))));
        List<Choice> Render(int[] rows,HashSet<string> unused=null){
            var state=State(rows);
            var projection=new List<(string,List<string>)>();
            int steps=0;
            foreach(var (name,source) in roots){
                var output=new List<string>();
                var savedSlots=new Dictionary<string,string>(Ci);
                var restoredSlots=new HashSet<string>(Ci);
                int? componentCount=null,componentFirst=null;
                ImportFile componentMask=null;
                void Expand(Dictionary<string,string> section,int depth){
                    if(depth>8)throw new InvalidDataException(Locale.Text("staticLookPlan.NestedCommandListsFormACycle"));
                    if(effectLists.Contains(section)){adjustments.Add(TextureEffectNotice);return;}
                    var stack=new Stack<(bool Parent,bool Taken,bool End)>();
                    bool enabled=true;
                    foreach(string l in Commands(section)){
                        if(++steps>65536)throw new InvalidDataException(Locale.Text("staticLookPlan.TooManyCommandsInOneLookDefinition"));
                        var branch=BranchLine.Match(l);
                        if(branch.Success){
                            bool first=Ci.Equals(branch.Groups[1].Value,"if");
                            if(!first && stack.Count==0){
                                adjustments.Add(Locale.Text("staticLookPlan.AnElseIfHasNoPrecedingIfWardrobe"));first=true;
                            }
                            bool pass=expressions[branch.Groups[2].Value].Evaluate(term=>{
                                var t=comparisons[term];
                                if(!t.Success || !state.TryGetValue(t.Groups[1].Value,out int actual) || !int.TryParse(t.Groups[3].Value,out int expected))
                                    throw new InvalidDataException(Locale.Text("staticLookPlan.UnsupportedConditionIn", name, term));
                                return Compare(actual,t.Groups[2].Value,expected);
                            });
                            if(first){stack.Push((enabled,pass,false));enabled&=pass;}
                            else{var parent=stack.Pop();if(parent.End)throw new InvalidDataException(Locale.Text("staticLookPlan.RepeatedBranchAfterElseIn", name));
                                enabled=parent.Parent && !parent.Taken && pass;stack.Push((parent.Parent,parent.Taken||pass,false));}
                            continue;
                        }
                        if(Ci.Equals(l,"else")){
                            if(!stack.TryPop(out var parent)||parent.End)throw new InvalidDataException(Locale.Text("staticLookPlan.UnmatchedElseBranchIn", name));
                            enabled=parent.Parent && !parent.Taken;stack.Push((parent.Parent,true,true));continue;
                        }
                        if(Ci.Equals(l,"endif")){
                            if(stack.TryPop(out var parent))enabled=parent.Parent;
                            else adjustments.Add(Locale.Text("staticLookPlan.TheDefinitionContainsAnExtraEndifWardrobeUses"));
                            continue;
                        }
                        var pair=l.Split('=',2,StringSplitOptions.TrimEntries);
                        if(pair.Length!=2)throw new InvalidDataException(Locale.Text("staticLookPlan.UnknownCommandIn", name, l));
                        var key=pair[0].ToLowerInvariant();string value=pair[1];
                        if(!enabled)continue;
                        if(key.StartsWith("resource") && !key.Contains('\\') && !resources.ContainsKey(key)){
                            if(Regex.IsMatch(value,@"^ref(?:erence)?\s+ps-t\d+$",RegexOptions.IgnoreCase)){savedSlots[key]=StripRef(value);continue;}
                            if(Ci.Equals(value,"null") && savedSlots.Remove(key))continue;
                        }
                        if(key.StartsWith("ps-t") && savedSlots.TryGetValue(StripRef(value),out string captured) && Ci.Equals(captured,key)){
                            // Preserve a restore as a boundary. It can only be discarded
                            // when nothing subsequently draws with the restored register.
                            string restore=key+" = "+value;restoredSlots.Add(restore);output.Add(restore);continue;
                        }
                        if(key=="run" && lists.Contains(value)){
                            var targets=lists[value].ToArray();
                            if(targets.Length!=1)throw new InvalidDataException(Locale.Text("staticLookPlan.AmbiguousCommandList", value));
                            Expand(targets[0],depth+1);continue;
                        }
                        if(key is @"$\texfx\_1" or @"$\texfx\_2"){
                            // Nonliteral assignments invalidate earlier values; only a draw that
                            // actually uses them needs to reject this selection.
                            int? literal=int.TryParse(value,out int n) && n>=0?n:null;
                            if(key.EndsWith('1'))componentCount=literal;else componentFirst=literal;
                            continue;
                        }
                        if(key=="run" && TexFxComponent.IsMatch(value)){
                            if(componentCount is not int count || count%3!=0 || componentFirst is not int first)
                                throw new InvalidDataException(Locale.Text("staticLookPlan.RequiresAnExplicitTriangleIndexCountAndRange", value));
                            if(componentMask!=null && count>0 && costume.Components.Any(c=>Ci.Equals(c.Ib,source.GetValueOrDefault("hash")) &&
                                c.MeshSlot!=null && TransparencyCatalog.Current.Routes.ContainsKey(c.MeshSlot)))output.Add("run = "+value);
                            else adjustments.Add(TextureEffectNotice);
                            output.Add($"drawindexed = {count}, {first}, 0");
                            componentCount=componentFirst=null;
                            continue;
                        }
                        if(Ci.Equals(key,"ps-t69"))componentMask=resources.GetValueOrDefault(StripRef(value)).File;
                        if(Ci.Equals(key,"ps-t69") || IsTextureEffect(key,value)){output.Add(key+" = "+value);continue;}
                        if(IsEffectSlot(key)){
                            adjustments.Add(TextureEffectNotice);continue;
                        }
                        if(key=="run" && blendDraws.ContainsKey(value)){output.Add(l);continue;}
                        if(key=="run" && SingleShaderDraw(value)){
                            output.Add("handling = skip");output.Add("drawindexed = auto");
                            adjustments.Add(Locale.Text("staticLookPlan.AStandardGameMaterialWasUsedForThe"));continue;
                        }
                        if(key=="run" && !IsMaterialSetup(value))
                            throw new InvalidDataException(Locale.Text("staticLookPlan.ThisLookRequiresTheCommand", value));
                        if(key.StartsWith('$')){
                            if(variables.Contains(key) && !counters.Contains(key) && !directPresence.Contains(key) &&
                                outfit?.Bank.Sources.Contains(key)!=true)throw new InvalidDataException(Locale.Text("staticLookPlan.CommandChangesStateWhileDrawing", key));
                            continue;
                        }
                        if(DrawBinding.IsMatch(key) && !UnbindsIndices(key,value) && Binding(key,StripRef(value)).File==null){
                            if(!(key.StartsWith("ps-t") || key.StartsWith(@"resource\gimi\")) ||
                                !missingResources.ContainsKey(StripRef(value)))
                                throw new InvalidDataException(Locale.Text("staticLookPlan.ResourceWasNotFoundIn", value, name));
                            missingTexturesUsed.Add(StripRef(value));
                            adjustments.Add(Locale.Text("staticLookPlan.TheGameMaterialWasUsedForTheMissing"));
                        }
                        // Before the first draw a second assignment replaces the initial one.
                        // Keep rebindings after a draw, so Bind can reject a multi-pass material.
                        if(DrawBinding.IsMatch(key) && !output.Any(s=>s.StartsWith("drawindexed",StringComparison.OrdinalIgnoreCase)))
                            output.RemoveAll(s=>Ci.Equals(s.Split('=',2)[0].Trim(),key));
                        output.Add(l);
                    }
                    if(stack.Count!=0)throw new InvalidDataException(Locale.Text("staticLookPlan.UnclosedConditionIn", name));
                }
                Expand(source,0);
                if(output.All(l=>l.Split('=',2)[0].Trim().ToLowerInvariant() is "hash" or "match_priority" or "match_first_index"))continue;
                int lastDraw=output.FindLastIndex(l=>Regex.IsMatch(l,@"^(?:drawindexed|draw|run)\s*=",RegexOptions.IgnoreCase));
                if(output.Take(lastDraw+1).Any(restoredSlots.Contains))
                    throw new InvalidDataException(Locale.Text("staticLookPlan.TheNextPassUsesTheRestoredGameTexture", name));
                output.RemoveAll(restoredSlots.Contains);
                output.RemoveAll(l=>Ci.Equals(l.Split('=',2)[0].Trim(),"match_priority"));
                NormalizeOrFixSlots(output);
                // A stale whole-buffer draw may exceed the shipped IB. Retain
                // only complete triangles present in a single zero-based draw.
                if(source.ContainsKey("match_first_index") && Commands(source).Count(l=>l.StartsWith("drawindexed",StringComparison.OrdinalIgnoreCase))==1 &&
                    roots.Any(r=>Ci.Equals(r.Values["hash"],source["hash"]) && !r.Values.ContainsKey("match_first_index") &&
                        Ci.Equals(r.Values.GetValueOrDefault("handling"),"skip") && !Commands(r.Values).Any(BranchLine.IsMatch)) &&
                    output.Count(l=>l.StartsWith("drawindexed",StringComparison.OrdinalIgnoreCase))==1 &&
                    output.Count(l=>Regex.IsMatch(l,@"^ib\s*=",RegexOptions.IgnoreCase))==1){
                    int line=output.FindIndex(l=>Regex.IsMatch(l,@"^drawindexed\s*=\s*\d+\s*,\s*0\s*,\s*0$",RegexOptions.IgnoreCase));
                    if(line>=0 && int.TryParse(output[line].Split('=',',')[1].Trim(),out int requested) && requested>0 && requested%3==0){
                        var binding=output.Take(line).FirstOrDefault(l=>Regex.IsMatch(l,@"^ib\s*=",RegexOptions.IgnoreCase));
                        var (buffer,width)=binding==null?default:resources.GetValueOrDefault(StripRef(binding.Split('=',2)[1].Trim()));
                        if(buffer!=null && width is 2 or 4){
                            if(!indexSizes.TryGetValue(buffer,out int bytes))indexSizes[buffer]=bytes=buffer.Bytes(16*1024*1024).Length;
                            if(bytes>0 && bytes%(width*3)==0 && bytes/width<requested){
                                output[line]=$"drawindexed = {bytes/width}, 0, 0";
                                adjustments.Add(Locale.Text("staticLookPlan.TheIniSpecifiesIndicesButTheFileContains", Path.GetFileName(buffer.Name), requested, bytes/width));
                            }
                        }
                    }
                }
                if(rangeSections.Contains(source) && !output.Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
                    (Ci.Equals(k,"drawindexed") || Ci.Equals(k,"run") && blendDraws.ContainsKey(v))))output.Add("drawindexed = 0");
                // Hash and first index identify the override outside the command flow.
                if(!output.Any(l=>Ci.Equals(l.Split('=',2)[0].Trim(),"hash")))output.Insert(0,"hash = "+source["hash"]);
                projection.Add((name,output));
            }
            var view=new ModManifest(this,projection,componentRanges:true);
            if(deferred.Count>0)view.ResolveIndexGroups(costume);
            var selectedRules=rules.Concat(view.HideRules(costume)).DistinctBy(r=>(r.Component,r.Request.Anchor,r.Request.Hash)).ToArray();
            var choices=new Dictionary<string,Choice>(Ci);
            view.Bind(costume,(file,slot)=>{
                if(choices.TryGetValue(slot.Name,out var prior) && !Ci.Equals(prior.Name,file.Name))throw new InvalidDataException(Locale.Text("staticLookPlan.MultipleTexturesForMaterial", slot.Name));
                choices[slot.Name]=new(file.Name,slot,file.Open,Declared:true,Sources:file.Sources,IsAtlas:file.IsAtlas);
            },(slot,p)=>{
                if(!choices.TryGetValue(slot.Name,out var group))choices[slot.Name]=group=new(p.Positions.Name,slot,null,[],true);
                group.Parts.Add(p with {Hides=selectedRules.Where(r=>r.Component.Layout.ObjectId==p.Layout.ObjectId).Select(r=>r.Request).ToArray(),
                    HiddenInPreview=visibility.TryGetValue(p.Layout,out string flag) && state[flag]==0});
            },f=>unused?.Add(f),(_,s)=>throw new InvalidDataException(Locale.Text("staticLookPlan.OneMaterialRequiresMultipleTextures", s.Name)));
            if(view.UnsupportedMeshes.Count>0 || !(textureTable && choices.Count>0) && !choices.Values.Any(c=>c.Parts!=null))
                throw new InvalidDataException(view.DrawIssues.FirstOrDefault(issue=>issue!=TextureEffectNotice)??Locale.Text("staticLookPlan.TheModelCommandsRequireMultipleDrawPassesOr"));
            if(unused!=null){
                BoundMaterials.UnionWith(view.BoundMaterials);
                adjustments.UnionWith(view.DrawIssues);
                unused.UnionWith(choices.Values.SelectMany(c=>c.Parts??[]).SelectMany(p=>p.Masks??[]).SelectMany(m=>m.Inputs));
                foreach(var item in choices.Values.Where(c=>c.Parts==null))BoundMaterials.Add((item.Variant,item.Slot));
            }
            return choices.Values.ToList();
        }
        try{
            var rows=axes.Select(a=>a.Initial).ToArray();
            var mapped=new HashSet<string>(Ci);
            var initial=Render(rows,mapped);
            mapped.UnionWith(initial.Where(c=>c.Parts==null).SelectMany(c=>c.Inputs));
            var candidates=files.Where(PngTexture.IsTexture).ToHashSet(Ci);
            bool probeLinked=linked && gates.Count>0 && axes.Count<=12;
            if(keyTable!=null || probeLinked || textureTable && axes.Aggregate(1,(n,a)=>Math.Min(65,n*a.Rows.Length))<=64){
                int visited=0;
                bool More()=>!candidates.IsSubsetOf(mapped) && (!probeLinked || keyTable!=null || visited<128);
                void MapTable(int at){
                    if(at==axes.Count){
                        visited++;
                        try{mapped.UnionWith(Render(rows,mapped).SelectMany(c=>c.Inputs));}
                        catch(InvalidDataException){/* The editor reports the unavailable selection. */}
                        return;
                    }
                    if(!Visible(axes[at],rows)){MapTable(at+1);return;}
                    for(int i=0;i<axes[at].Rows.Length && More();i++){rows[at]=i;MapTable(at+1);}
                    rows[at]=axes[at].Initial;
                }
                if(More())MapTable(0);
            }
            // Most textures are unconditional. Probe authored settings only while
            // there are referenced maps whose destination has not yet been seen.
            for(int i=0;i<axes.Count && !candidates.IsSubsetOf(mapped);i++){
                if(!Visible(axes[i],rows))continue;
                for(int j=0;j<axes[i].Rows.Length && !candidates.IsSubsetOf(mapped);j++){
                    if(j==axes[i].Initial)continue;
                    rows[i]=j;
                    try{mapped.UnionWith(Render(rows,mapped).Where(c=>c.Parts==null).SelectMany(c=>c.Inputs));}
                    catch(InvalidDataException){/* The selector displays the error for this particular state. */}
                }
                rows[i]=axes[i].Initial;
            }
            // A texture can first appear when two independent switches are on.
            // Probe the rows named by compound guards without expanding every outfit.
            foreach(var clause in expressions.Values.SelectMany(c=>c.Clauses())){
                if(candidates.IsSubsetOf(mapped))break;
                var terms=clause.Select(ParseTest).ToArray();
                if(terms.Length<2 || terms.Any(t=>!t.Success))continue;
                var probe=axes.Select(a=>a.Initial).ToArray();bool found=true;
                foreach(var term in terms){
                    int axis=axes.FindIndex(a=>a.Variables.Contains(term.Groups[1].Value,Ci));
                    if(axis<0){found=false;break;}
                    var control=axes[axis];
                    int row=Array.FindIndex(control.Rows,r=>terms.All(t=>{
                        int col=Array.FindIndex(control.Variables,v=>Ci.Equals(v,t.Groups[1].Value));
                        return col<0 || int.TryParse(t.Groups[3].Value,out int value) && Compare(r[col],t.Groups[2].Value,value);
                    }));
                    if(row<0){found=false;break;}
                    probe[axis]=row;
                }
                if(found && probe.Where((r,i)=>r!=rows[i]).Count()>1){
                    try{mapped.UnionWith(Render(probe,mapped).Where(c=>c.Parts==null).SelectMany(c=>c.Inputs));}
                    catch(InvalidDataException){/* Selection-specific errors remain visible in the editor. */}
                }
            }
            bool Visible(DrawAxis axis,int[] indices){
                var sources=outfit==null?null:new HashSet<string>(Ci);
                Dictionary<string,int> state;
                try{state=State(indices,sources);}
                catch(InvalidDataException) when(outfit!=null){return true;} // Keep the controls accessible; Select reports the invalid combination.
                if(outfit!=null && axis.Variables.All(outfit.Bank.Sources.Contains))return axis.Variables.Any(sources.Contains);
                return (!keyRequirements.TryGetValue(axis.Key,out var requirements)||requirements.All(r=>state[r.Variable]==r.Value)) &&
                    (!dependencies.TryGetValue(axis.Key,out var d)||state[d.Variable]==d.Value) &&
                    (!gates.TryGetValue(axis.Key,out var gate)||gate(state));
            }
            if((computed.Length>0 || fixedConstants.Count>0) && unresolved.Count>0){
                int visited=0;
                bool CheckStates(int at){
                    if(at==axes.Count){
                        if(++visited>128)return false;
                        try{mapped.UnionWith(Render(rows).Where(c=>c.Parts==null).SelectMany(c=>c.Inputs));return true;}
                        catch(InvalidDataException){return false;}
                    }
                    var axis=axes[at];
                    if(!Visible(axis,rows))return CheckStates(at+1);
                    for(int i=0;i<axis.Rows.Length;i++){
                        rows[at]=i;if(!CheckStates(at+1)){rows[at]=axis.Initial;return false;}
                    }
                    rows[at]=axis.Initial;return true;
                }
                // Only suppress stale references when every selectable look resolves.
                if(axes.Count<=12 && CheckStates(0)){
                    var dormant=unresolved.Except(missingTexturesUsed,Ci).Select(r=>missingResources[r]).ToHashSet(Ci);
                    dormant.ExceptWith(missingTexturesUsed.Select(r=>missingResources[r]));
                    dormant.ExceptWith(missingResources.Where(p=>!unresolved.Contains(p.Key)).Select(p=>p.Value));
                    FileIssues.RemoveAll(dormant.Contains);
                }
            }
            if(keyTable!=null && keyTable.RuntimeKeys.Length>0)
                adjustments.Add(Locale.Text("staticLookPlan.ThisInGameEventOrBehaviorHasNo", string.Join(", ",keyTable.RuntimeKeys)));
            if(keyTable!=null || computed.Length>0 || axes.Any(a=>a.Variables.Any(v=>!used.Contains(v) && runtimeWrites.Contains(v))))
                adjustments.Add(Locale.Text("staticLookPlan.VariantsThatTheModSwitchesDuringGameplayCan"));
            foreach(string variable in inferred)notices.Remove(missingControls[variable]);
            notices.UnionWith(adjustments);
            var defaultRows=axes.Select(a=>a.Initial).ToArray();
            return new(path,axes.ToArray(),initial,files,mapped,selection=>selection.AsSpan().SequenceEqual(defaultRows)?initial:Render(selection),Visible,
                ModelControls(costume,visibility,roots.Select(r=>r.Values),lists,axes,computed));
        }catch(InvalidDataException e){notices.Add(Locale.Text("report.detail",Path.GetFileName(path),e.Message));return null;}
    }
    static string StripRef(string value)=>value.StartsWith("ref ",StringComparison.OrdinalIgnoreCase)?value[4..].Trim():
        value.StartsWith("reference ",StringComparison.OrdinalIgnoreCase)?value[10..].Trim():value;

    static bool OnlyGuardsDraws(List<string> lines,string variable){
        for(int i=0;i<lines.Count;i++){
            var branch=BranchLine.Match(lines[i]);
            if(!branch.Success)continue;
            string test=branch.Groups[2].Value.Trim();
            if(!Regex.IsMatch(test,@"(?<![\w\\])\$?"+Regex.Escape(variable[1..])+@"(?!\w)",RegexOptions.IgnoreCase))continue;
            if(!Ci.Equals(branch.Groups[1].Value,"if") || !(Ci.Equals(test,variable)||Ci.Equals(test,variable[1..])))return false;
            int first=++i;
            while(i<lines.Count && Regex.IsMatch(lines[i],@"^drawindexed\s*=\s*\d+\s*,\s*\d+\s*,\s*-?\d+$",RegexOptions.IgnoreCase))i++;
            if(i==first || i==lines.Count || !Ci.Equals(lines[i],"endif"))return false;
        }
        return true;
    }

    // ORFix exporters that bind a normal map in t0 use diffuse in t1 and light in t2.
    // Identify this layout from the bound maps before interpreting numeric registers.
    void NormalizeOrFixSlots(List<string> commands){
        var pending=new Dictionary<string,int>(Ci);
        var consecutive=new Dictionary<string,int>(Ci);
        var overwritten=new HashSet<int>();
        for(int i=0;i<commands.Count;i++){
            var pair=commands[i].Split('=',2,StringSplitOptions.TrimEntries);
            // A local list can replace the caller's setup before anything uses it.
            // Only discard writes in an uninterrupted sequence of file bindings.
            if(pair.Length==2 && pair[0].ToLowerInvariant() is ("ps-t0" or "ps-t1" or "ps-t2") &&
                resources.GetValueOrDefault(StripRef(pair[1])).File!=null){
                if(consecutive.TryGetValue(pair[0],out int earlier))overwritten.Add(earlier);
                consecutive[pair[0]]=i;
            }else consecutive.Clear();
            if(pair.Length!=2)continue;
            if(pair[0].ToLowerInvariant() is "ps-t0" or "ps-t1" or "ps-t2"){pending[pair[0]]=i;continue;}
            if(Ci.Equals(pair[0],"run") && Ci.Equals(pair[1],@"CommandList\global\ORFix\ORFix") &&
                pending.TryGetValue("ps-t0",out int n) && pending.TryGetValue("ps-t1",out int d) && pending.TryGetValue("ps-t2",out int l)){
                string Value(int at)=>commands[at].Split('=',2)[1].Trim();
                bool Role(int at,string role){
                    string id=StripRef(Value(at));
                    return id.Contains(role,StringComparison.OrdinalIgnoreCase) ||
                        Path.GetFileNameWithoutExtension(resources.GetValueOrDefault(id).File?.Name??"").Contains(role,StringComparison.OrdinalIgnoreCase);
                }
                if(Role(n,"Normal") && (Role(d,"Diffuse") || Role(l,"Light"))){
                    commands[n]=@"Resource\GIMI\NormalMap = "+Value(n);
                    commands[d]=@"Resource\GIMI\Diffuse = "+Value(d);
                    commands[l]=@"Resource\GIMI\LightMap = "+Value(l);
                }
            }
            if(Ci.Equals(pair[0],"run") || Ci.Equals(pair[0],"drawindexed"))pending.Clear();
        }
        if(overwritten.Count>0){int line=0;commands.RemoveAll(_=>overwritten.Contains(line++));}
    }
    readonly record struct Guard(string Variable,int Number,bool Equal){
        internal bool Matches(Dictionary<string,int> state)=>state.TryGetValue(Variable,out int n) && (n==Number)==Equal;
    }
    // A key used only inside another branch has no effect outside it. Preserve
    // option IDs and put the controlling keys first so saved recipes still work.
    static Dictionary<string,Func<Dictionary<string,int>,bool>> NestedAxisGates(IEnumerable<List<string>> sections,
        List<DrawAxis> axes,Dictionary<string,(string Variable,int Value)> dependencies,bool direct){
        var gates=new Dictionary<string,Func<Dictionary<string,int>,bool>>(Ci);
        if(!direct)return gates;
        var uses=new Dictionary<string,List<Guard[]>>(Ci);
        foreach(var lines in sections){
            var stack=new List<(List<Guard> Earlier,Guard? Current)>();
            foreach(string line in lines){
                if(Ci.Equals(line,"endif")){if(stack.Count==0)return gates;stack.RemoveAt(stack.Count-1);continue;}
                if(Ci.Equals(line,"else")){
                    if(stack.Count==0 || stack[^1].Current is not {} prev)return gates;
                    stack[^1].Earlier.Add(prev with {Equal=!prev.Equal});stack[^1]=(stack[^1].Earlier,null);continue;
                }
                var branch=BranchLine.Match(line);if(!branch.Success)continue;
                var term=ParseTest(branch.Groups[2].Value);
                if(!term.Success || term.Groups[2].Value is not ("==" or "!=") || !int.TryParse(term.Groups[3].Value,out int number))return gates;
                var test=new Guard(term.Groups[1].Value,number,term.Groups[2].Value=="==");
                if(!Ci.Equals(branch.Groups[1].Value,"if")){
                    if(stack.Count==0 || stack[^1].Current is not {} prev)return gates;
                    stack[^1].Earlier.Add(prev with {Equal=!prev.Equal});stack[^1]=(stack[^1].Earlier,null);
                }else stack.Add(([],null));
                var ancestors=stack.SelectMany(f=>f.Current is {} guard?f.Earlier.Append(guard):f.Earlier)
                    .Where(g=>!Ci.Equals(g.Variable,test.Variable)).ToArray();
                if(!uses.TryGetValue(test.Variable,out var reads))uses[test.Variable]=reads=[];
                reads.Add(ancestors);
                stack[^1]=(stack[^1].Earlier,test);
            }
            if(stack.Count!=0)return gates;
        }
        var parents=new Dictionary<string,HashSet<string>>(Ci);
        foreach(var axis in axes){
            var before=parents[axis.Key]=new(Ci);
            if(dependencies.TryGetValue(axis.Key,out var dependency))before.Add(dependency.Variable);
            if(axis.Variables.Any(v=>!uses.ContainsKey(v)))continue;
            var paths=axis.Variables.SelectMany(v=>uses[v]).ToArray();
            if(paths.Any(p=>p.Length==0))continue;
            foreach(var guard in paths.SelectMany(p=>p))before.Add(guard.Variable);
            gates[axis.Key]=state=>paths.Any(p=>p.All(g=>g.Matches(state)));
        }
        var pending=axes.ToList();var ordered=new List<DrawAxis>();
        while(pending.Count>0){
            int index=pending.FindIndex(a=>!pending.Any(b=>b!=a && b.Variables.Any(parents[a.Key].Contains)));
            if(index<0){gates.Clear();return gates;}
            ordered.Add(pending[index]);pending.RemoveAt(index);
        }
        axes.Clear();axes.AddRange(ordered);return gates;
    }
    static bool IsEffectSlot(string key)=>Ci.Equals(key,"ps-t69") || Ci.Equals(key,"ps-t70");
    static bool IsRangeDraw(string key,string value)=>Ci.Equals(key,"drawindexed") && !Ci.Equals(value,"auto") ||
        Ci.Equals(key,"run") && TexFxComponent.IsMatch(value);
    static string TextureEffectNotice=>Locale.Text("staticLookPlan.TheStaticOutfitDoesNotReproduceTheTexfx");
    static bool SupportedOpacityCommand(string value)=>Regex.IsMatch(value,@"^CommandList\\TexFx\\(?:T|Transparency)(?:\.[01])?$",RegexOptions.IgnoreCase);
    internal static bool IsTextureEffect(string key,string value)=>Ci.Equals(key,"run") && Regex.IsMatch(value,@"^CommandList\\TexFx\\(?:T|Transparency)(?:\.\d+)?$",RegexOptions.IgnoreCase);
}
