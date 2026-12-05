using System.Text;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // Legacy exporters can reverse pixel registers and qualify both resource and
    // file names with a variant. Only use a channel both names identify uniquely.
    static MaterialMap NamedTextureChannel(MaterialMap[] maps,string reference,ImportFile file){
        if(file==null)return null;
        MaterialMap Identify(string name){
            MaterialMap found=null;
            foreach(var map in maps){
                int at=name.LastIndexOf(map.Kind,StringComparison.OrdinalIgnoreCase);
                if(at<0)continue;
                int end=at+map.Kind.Length;
                if(end<name.Length && !(name[end] is '_' or '-' or '.' or ' ' || char.IsAsciiDigit(name[end])))continue;
                if(found!=null)return null;
                found=map;
            }
            return found;
        }
        var declared=Identify(reference);
        return declared!=null && declared==Identify(Path.GetFileNameWithoutExtension(file.Name))?declared:null;
    }
    static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
    readonly List<Dictionary<string,string>> overrides=[];
    readonly Dictionary<string,(ImportFile File,int Width)> resources=new(Ci);
    readonly Dictionary<string,ImportFile> initialPositions=new(Ci);
    readonly string folder;
    internal readonly HashSet<(string Folder,string Slot,long Object)> MissingPositions=[];
    readonly Dictionary<string,Slot> slots=Profile.ByName;
    readonly Dictionary<Dictionary<string,string>,List<string>> lines=new();
    readonly List<(string Name,Dictionary<string,string> Values)> sections=[];
    readonly Dictionary<string,int> defaults=new(Ci);
    internal readonly List<string> FileIssues=[];
    readonly Dictionary<string,string> missingResources=new(Ci);
    internal readonly HashSet<string> DrawIssues=[];
    internal readonly HashSet<string> EffectFiles=new(Ci);
    internal readonly Dictionary<string,SortedSet<int>> AuxiliaryInputs=new(Ci);
    internal readonly HashSet<string> OverlayTextures=new(Ci);
    internal readonly HashSet<string> UnreferencedTextures=new(Ci);
    // A draw can replace a material property through its original streamed texture.
    // Keep that property occupied even when its private override is not emitted.
    internal readonly HashSet<(string Folder,Slot Slot)> BoundMaterials=[];
    internal IEnumerable<string> ObjectHashes=>overrides.Select(o=>o["hash"]);
    internal bool HasCustomShader=>sections.Any(s=>s.Name.StartsWith("CustomShader",StringComparison.OrdinalIgnoreCase) &&
        s.Values.Keys.Any(k=>k.ToLowerInvariant() is "vs" or "ps" or "cs" or "gs"));
    readonly Dictionary<string,int[]> cycles=new(Ci);
    readonly Dictionary<string,int[]> presetCycles=new(Ci);
    readonly Dictionary<Dictionary<string,string>,List<string>> originalCommands=[];
    readonly List<DrawAxis> drawAxes=[];
    readonly DrawLabels drawLabels=new();
    readonly Dictionary<Dictionary<string,string>,KeyText> keyText=[];
    readonly HashSet<string> unknownDrawWrites=new(Ci);
    bool UsesVerticalOffset(IEnumerable<Dictionary<string,string>> group)=>
        group.Any(s=>lines[s].Any(l=>Regex.IsMatch(l,@"^\s*run\s*=\s*CommandList\\global\\offset\\Offset\s*$",RegexOptions.IgnoreCase)));
    internal readonly HashSet<(string Position,string Slot,long Object)> UnsupportedMeshes=[];
    readonly HashSet<string> inactiveTextures=new(Ci);
    internal bool HasSwitching { get; }
    internal bool HasUnmappedHide(Costume costume,IEnumerable<MeshHideRequest> resolved) {
        var known=costume.Components.SelectMany(c=>new[]{c.Ib,c.Blend,c.Position,c.Texcoord}).ToHashSet(Ci);
        known.UnionWith(resolved.Select(r=>r.Hash));
        return overrides.Any(s=>!known.Contains(s["hash"]) && Ci.Equals(s.GetValueOrDefault("handling"),"skip") &&
            !s.ContainsKey("ib") && !s.ContainsKey("draw") && !s.ContainsKey("drawindexed"));
    }
    internal IEnumerable<(Component Component,MeshHideRequest Request)> HideRules(Costume costume) {
        var anchors=costume.Components.Where(c=>c.Layout!=null && overrides.Any(o=>Ci.Equals(o["hash"],c.Position))).ToArray();
        var known=costume.Components.SelectMany(c=>new[]{c.Ib,c.Blend,c.Position,c.Texcoord}).ToHashSet(Ci);
        var bundles=anchors.GroupBy(c=>c.MeshSlot).ToArray();
        var anchor=bundles.Length==1?bundles[0].OrderByDescending(c=>c.Groups.Length).First():null;
        if(anchor!=null)foreach(var group in overrides.Where(s=>!known.Contains(s["hash"])).GroupBy(s=>s["hash"],Ci)){
            var global=group.Where(s=>!s.ContainsKey("match_first_index")).ToArray();
            var rows=group.Where(s=>s.ContainsKey("match_first_index")).ToArray();
            if(global.Length!=1 || rows.Length==0 || !Regex.IsMatch(group.Key,@"\A[0-9a-fA-F]{8}\z") ||
                Commands(global[0]).Count!=3 || !Ci.Equals(global[0].GetValueOrDefault("handling"),"skip") ||
                !Ci.Equals(global[0].GetValueOrDefault("drawindexed"),"auto") || !rows.All(IsUnboundIndexGroup))continue;
            var first=rows.Select(s=>int.TryParse(s["match_first_index"],out int index)?index:-1).Order().ToArray();
            if(first[0]==0 && first.Distinct().Count()==first.Length)
                yield return(anchor,new(anchor.Ib,group.Key.ToLowerInvariant(),first));
        }
        foreach(var s in overrides.Where(v=>!known.Contains(v["hash"]) && Ci.Equals(v.GetValueOrDefault("handling"),"skip"))) {
            string hash=s["hash"];
            if(!Regex.IsMatch(hash,@"\A[0-9a-fA-F]{8}\z") || overrides.Count(v=>Ci.Equals(v["hash"],hash))!=1)continue;
            var commands=lines[s].Where(l=>!Regex.IsMatch(l,@"^(hash|match_priority)\s*=",RegexOptions.IgnoreCase)).ToArray();
            Component[] candidates=[];
            if(anchor!=null && (commands.Length==1 && Regex.IsMatch(commands[0],@"^handling\s*=\s*skip$",RegexOptions.IgnoreCase) ||
                !s.ContainsKey("match_first_index") && IsUnboundIndexGroup(s)))candidates=[anchor];
            if(commands.Length==3 && Regex.IsMatch(commands[1],@"^handling\s*=\s*skip$",RegexOptions.IgnoreCase) && Ci.Equals(commands[2],"endif")) {
                var guard=Regex.Match(commands[0],@"^if\s+(\$\w+)(?:\s*==\s*1)?$",RegexOptions.IgnoreCase);
                if(guard.Success)candidates=anchors.Where(c=>TracksPosition(guard.Groups[1].Value,c.Position)).ToArray();
            }
            if(candidates.Length==1)yield return(candidates[0],new(candidates[0].Ib,hash.ToLowerInvariant()));
        }
    }
    bool TracksPosition(string variable,string position) {
        if(!defaults.TryGetValue(variable,out int initial) || initial!=0)return false;
        bool activated=false,reset=false;
        foreach(var (name,values) in sections) {
            int depth=0;
            foreach(string line in lines[values]) {
                if(Regex.IsMatch(line,@"^if\s",RegexOptions.IgnoreCase)){depth++;continue;}
                if(Ci.Equals(line,"endif")){if(--depth<0)return false;continue;}
                var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)continue;
                if(Ci.Equals(pair[0],"post "+variable) && pair[1]=="0" && Ci.Equals(name,"Present") && depth==0){reset=true;continue;}
                if(!Ci.Equals(pair[0],variable) && !Ci.Equals(pair[0],"pre "+variable) && !Ci.Equals(pair[0],"post "+variable))continue;
                if(!Ci.Equals(values.GetValueOrDefault("hash"),position) || !overrides.Contains(values) ||
                    Ci.Equals(pair[0],"post "+variable) || pair[1]!="1" || depth!=0)return false;
                activated=true;
            }
            if(depth!=0)return false;
        }
        return activated && reset;
    }
    internal static string ReadIni(ImportFile ini){
        using var reader=new StreamReader(new MemoryStream(ini.Bytes(4*1024*1024)),Encoding.UTF8,detectEncodingFromByteOrderMarks:true);
        return reader.ReadToEnd();
    }
    readonly string gameRoot;
    readonly Func<string,bool> packageVariableWrite;
    readonly Dictionary<string,ImportFile> stockChannels=new(Ci);
    // A loose texture can corroborate an undeclared reference in a standalone
    // texture override: the file stem must match its game hash and resource name.
    void RecoverTextureReferences(ILookup<string,ImportFile> files){
        var unresolved=sections.SelectMany(s=>lines[s.Values].Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
            .Where(kv=>kv.Length==2 && StripRef(kv[1]).StartsWith("Resource",StringComparison.OrdinalIgnoreCase) &&
                !resources.ContainsKey(StripRef(kv[1]))).Select(kv=>(Section:s.Values,Key:kv[0],Name:StripRef(kv[1]))))
            .GroupBy(u=>u.Name,Ci);
        foreach(var refs in unresolved){
            string hash=refs.First().Section.GetValueOrDefault("hash");
            if(hash==null || sections.Any(s=>Ci.Equals(s.Name,refs.Key)) ||
                refs.Any(u=>!(Ci.Equals(u.Key,"ps-t0")||Ci.Equals(u.Key,"this")) || !overrides.Contains(u.Section) ||
                    !Ci.Equals(hash,u.Section.GetValueOrDefault("hash")) || u.Section.ContainsKey("match_first_index")))continue;
            string spelling=refs.Key["Resource".Length..];
            var candidates=CharacterCatalog.Current.Costumes.SelectMany(c=>c.Components).SelectMany(c=>c.Materials)
                .Where(m=>Ci.Equals(m.Hash,hash)).Select(m=>m.Stem).Distinct(Ci)
                .Where(stem=>stem.Length==spelling.Length && stem.Where((ch,i)=>char.ToUpperInvariant(ch)!=char.ToUpperInvariant(spelling[i])).Take(2).Count()<=1)
                .SelectMany(stem=>new[]{".dds",".png"}.SelectMany(ext=>files[Path.Combine(folder,stem+ext)])).Distinct().ToArray();
            if(candidates.Length!=1)continue;
            resources.Add(refs.Key,(candidates[0],0));
            FileIssues.Add(Locale.Text("modManifest.TheIniReferencesAnUndeclaredResourceMatchedBy", refs.Key, Path.GetFileName(candidates[0].Name)));
        }
    }
    internal ModManifest(ImportFile ini,ILookup<string,ImportFile> files,Func<string,bool> packageWrites=null,string gameRoot=null) {
        this.gameRoot=gameRoot;packageVariableWrite=packageWrites;
        folder=Path.GetDirectoryName(ini.Name)??"";
        var text=ReadIni(ini);
        Dictionary<string,string> values=null;
        var drawGuards=new Stack<(string Variable,int Value)>();
        string partName=null;
        bool drawSection=false,keySection=false;
        foreach(var line in DrawableCommands(text,packageWrites,ini.Name)) {
            var raw=line.Trim();
            if(raw.StartsWith(';')){
                var comment=raw[1..].TrimStart();
                if(keySection && comment.StartsWith("wardrobe.",StringComparison.OrdinalIgnoreCase)){
                    if(!keyText.TryGetValue(values,out var textForKey))keyText[values]=textForKey=new();
                    textForKey.Read(comment);
                    continue;
                }
                var part=Regex.Match(raw,@"^;\s*(.+?)\s+\(\d+\)\s*$");
                partName=part.Success?part.Groups[1].Value:null;
                continue;
            }
            var clean=raw.Split(';',2)[0].Trim();
            if(clean.StartsWith('[') && clean.EndsWith(']')) {
                var sectionName=clean[1..^1].Trim();
                keySection=sectionName.StartsWith("Key",StringComparison.OrdinalIgnoreCase);
                drawSection=sectionName.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase)||sectionName.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase);
                partName=null;drawGuards.Clear();values=new(Ci);sections.Add((sectionName,values));lines[values]=[];continue;
            }
            if(values==null || clean.Length==0)continue;
            if(drawSection){
                // Exporters put object names immediately before a draw. Only attribute a name
                // to an explicitly tested state, never to an unconditional or nested draw.
                var branch=BranchLine.Match(clean);
                if(branch.Success && Ci.Equals(branch.Groups[1].Value,"if"))drawGuards.Push(Guard(clean));
                else if(drawGuards.Count>0 && (branch.Success || Ci.Equals(clean,"else"))){
                    var previous=drawGuards.Pop();var next=Guard(clean);
                    drawGuards.Push(previous.Variable!=null && Ci.Equals(previous.Variable,next.Variable) && previous.Value!=next.Value?next:default);
                }else if(Ci.Equals(clean,"endif") && drawGuards.Count>0)drawGuards.Pop();
                else if(partName!=null && drawGuards.Count==1 && drawGuards.Peek() is ({} variable,var value) &&
                    Regex.IsMatch(clean,@"^drawindexed\s*=\s*[1-9]\d*\s*,",RegexOptions.IgnoreCase))drawLabels.Add(variable,value,partName);
            }
            partName=null;
            lines[values].Add(clean);
            var kv=clean.Split('=',2,StringSplitOptions.TrimEntries);
            if(kv.Length!=2)continue;
            if(values.TryGetValue(kv[0],out string old) && !Ci.Equals(old,kv[1]))values[kv[0]]="";
            else values[kv[0]]=kv[1];
        }
        var referenced=sections.Where(s=>!s.Name.StartsWith("Resource",StringComparison.OrdinalIgnoreCase))
            .SelectMany(s=>lines[s.Values]).SelectMany(line=>Regex.Matches(line,@"\bResource[\w.-]+",RegexOptions.IgnoreCase).Select(m=>m.Value)).ToHashSet(Ci);
        var declaredTextures=new Dictionary<string,string>(Ci);
        foreach(var (name,v) in sections) {
            if(Ci.Equals(name,"Constants"))foreach(var (declaration,value) in v) {
                var words=declaration.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(words.Length>=2 && Ci.Equals(words[0],"global") && words[^1].StartsWith('$') && int.TryParse(value,out int initial))
                    defaults[words[^1]]=initial;
            }
            if(name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && Ci.Equals(v.GetValueOrDefault("type"),"cycle") && v.ContainsKey("key")) {
                foreach(var (variable,sequence) in v.Where(p=>p.Key.StartsWith('$'))) {
                    var tokens=sequence.Split(',',StringSplitOptions.TrimEntries);
                    if(tokens.Length is <2 or >32 || !tokens.All(t=>int.TryParse(t,out _)))continue;
                    var states=tokens.Select(int.Parse).ToArray();
                    if(states.Distinct().Count()==states.Length)cycles[variable]=states;
                }
            }
            if(name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && v.ContainsKey("key"))
                HasSwitching=true;
            if(name.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase) && v.ContainsKey("hash"))overrides.Add(v);
            if(!v.TryGetValue("filename",out string file) ||
                (!name.StartsWith("Resource",StringComparison.OrdinalIgnoreCase) && !v.ContainsKey("format")))continue;
            string rel=file.Trim('"').Replace('/',Path.DirectorySeparatorChar);
            if(Path.IsPathRooted(rel) || rel.Contains(':')){FileIssues.Add(Locale.Text("modManifest.PathOutsideThePackage", file));continue;}
            var pieces=new List<string>();
            bool outside=false;
            foreach(string piece in Path.Combine(folder,rel).Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)){
                if(piece==".")continue;
                if(piece!=".."){pieces.Add(piece);continue;}
                if(pieces.Count==0){outside=true;break;}
                pieces.RemoveAt(pieces.Count-1);
            }
            if(outside){FileIssues.Add(Locale.Text("modManifest.PathOutsideThePackage", file));continue;}
            string path=string.Join(Path.DirectorySeparatorChar,pieces);
            if(PngTexture.IsTexture(path) && !declaredTextures.TryAdd(name,path))declaredTextures[name]="";
            var item=files[path].ToArray();
            if(item.Length!=1){
                if(PngTexture.IsTexture(rel) || Path.GetExtension(rel).ToLowerInvariant() is ".buf" or ".ib" or ".vb"){
                    if(item.Length>1)FileIssues.Add(Locale.Text("modManifest.DuplicateFilePath", file));
                    else if(referenced.Contains(name)){
                        string issue=Locale.Text("modManifest.TheModReferencesAMissingFile", file);
                        missingResources[name]=issue;FileIssues.Add(issue);
                    }
                }
                continue;
            }
            int width=v.GetValueOrDefault("format")?.ToUpperInvariant() switch {"R32_UINT" or "DXGI_FORMAT_R32_UINT"=>4,"R16_UINT" or "DXGI_FORMAT_R16_UINT"=>2,_=>0};
            if(!resources.TryAdd(name,(item[0],width))) resources[name]=default;
            if(int.TryParse(v.GetValueOrDefault("stride"),out int stride))strides[item[0].Name]=stride;
        }
        ReadNotificationLabels();
        ReadBlendDraws();
        RecoverLegacyTextureTables(files,declaredTextures);
        RecoverTextureReferences(files);
        IdentifyOverlayTextures();
        foreach(var (name,binding) in resources)
            if(!referenced.Contains(name) && binding.File is {} file && PngTexture.IsTexture(file.Name))
                UnreferencedTextures.Add(file.Name);
        UnreferencedTextures.ExceptWith(resources.Where(p=>referenced.Contains(p.Key) && p.Value.File!=null).Select(p=>p.Value.File.Name));
        var constants=sections.Where(s=>Ci.Equals(s.Name,"Constants")).ToArray();
        ReadShapeEndpoints(files);
        if(constants.Length>0)ReadInitialPositions(constants.Select(s=>lines[s.Values]),sections.ToLookup(s=>s.Name,s=>s.Values,Ci));
        // Preserve authored alternatives before specializing the single-look fallback.
        presetCycles=new(cycles,Ci);
        foreach(var section in overrides)ResolveTextureDefaults(section);
        foreach(var line in sections.SelectMany(s=>Commands(s.Values))){
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length==2 && IsEffectSlot(pair[0]) && resources.GetValueOrDefault(StripRef(pair[1])).File is {} f)EffectFiles.Add(f.Name);
            if(pair.Length==2 && pair[0].StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(pair[0].AsSpan(4),out int register) && register is >=64 and <128 &&
                resources.GetValueOrDefault(StripRef(pair[1])).File is {} auxiliary && PngTexture.IsTexture(auxiliary.Name)){
                if(!AuxiliaryInputs.TryGetValue(auxiliary.Name,out var inputs))AuxiliaryInputs[auxiliary.Name]=inputs=[];
                inputs.Add(register);
            }
            if(pair.Length==2 && IsTextureEffect(pair[0],pair[1]) && !SupportedOpacityCommand(pair[1]))
                DrawIssues.Add(Locale.Text("modManifest.UnsupportedTexfxTransparencyMode", pair[1]));
        }
        ReadDrawAxes(ini.Name);
        static (string Variable,int Value) Guard(string line){
            var m=SwitchCondition.Match(line);
            return m.Success && int.TryParse(m.Groups[3].Value,out var value)?(m.Groups[2].Value,value):default;
        }
    }
    // Pack exporters show the author’s outfit names via a small string buffer.
    // Associate only direct notification assignments in a single key’s own table.
    void ReadNotificationLabels(){
        var lookup=sections.ToLookup(s=>s.Name,s=>s.Values,Ci);
        foreach(var (name,key) in sections.Where(s=>s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) &&
            Ci.Equals(s.Values.GetValueOrDefault("type"),"cycle") && s.Values.ContainsKey("run"))){
            var columns=key.Keys.Where(k=>k.StartsWith('$')).ToArray();
            if(columns is not [string variable] || lookup[key["run"]].ToArray() is not [var table])continue;
            var labels=new Dictionary<int,string>();
            int depth=0;int? state=null;
            foreach(string line in Commands(table)){
                var branch=BranchLine.Match(line);
                if(branch.Success){
                    if(Ci.Equals(branch.Groups[1].Value,"if"))depth++;
                    var test=ParseTest(branch.Groups[2].Value);
                    state=depth==1 && test.Success && Ci.Equals(test.Groups[1].Value,variable) && test.Groups[2].Value=="==" &&
                        int.TryParse(test.Groups[3].Value,out int value)?value:null;
                }else if(Ci.Equals(line,"endif")){depth--;state=null;}
                else if(Ci.Equals(line,"else"))state=null;
                else if(state is int n && line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var r] &&
                    Regex.IsMatch(k,@"^(?:(?:pre|post)\s+)?Resource\\ShaderFixes\\help\.ini\\Notification$",RegexOptions.IgnoreCase) &&
                    lookup[StripRef(r)].ToArray() is [var buffer] && buffer.GetValueOrDefault("data") is string literal &&
                    literal.Length is >=3 and <=162 && literal.StartsWith('"') && literal.EndsWith('"') && !literal[1..^1].Contains('"')){
                    if(!labels.TryAdd(n,literal[1..^1]))labels[n]=null;
                }
            }
            if(depth!=0 || labels.Count==0)continue;
            if(!keyText.TryGetValue(key,out var text))keyText[key]=text=new();
            foreach(var (n,label) in labels)
                if(label!=null && text.Option([n])==null)text.Read("wardrobe.option."+n+"="+label);
        }
    }
    void ReadDrawAxes(string path) {
        var used=overrides.Where(s=>s.ContainsKey("drawindexed")).SelectMany(s=>lines[s])
            .Where(l=>Regex.IsMatch(l,@"^(if|else\s+if|elif)\s",RegexOptions.IgnoreCase))
            .SelectMany(l=>Regex.Matches(l,@"\$\w+").Select(m=>m.Value)).ToHashSet(Ci);
        if(used.Count==0)return;
        bool ShortcutCovered(string[] vars,Dictionary<string,string> shortcut){
            if(vars.Length<2)return false;
            foreach(string variable in vars){
                var values=shortcut[variable].Split(',',StringSplitOptions.TrimEntries);
                bool covered=sections.Any(s=>s.Values!=shortcut && s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) &&
                    s.Values.ContainsKey("key") && Ci.Equals(s.Values.GetValueOrDefault("type"),"cycle") &&
                    s.Values.Keys.Count(used.Contains)==1 && s.Values.TryGetValue(variable,out var sequence) &&
                    !values.Except(sequence.Split(',',StringSplitOptions.TrimEntries)).Any());
                if(!covered)return false;
            }
            return true;
        }
        var assigned=new HashSet<string>(Ci);
        var shortcutColumns=new HashSet<string>(Ci);
        foreach(var (name,section) in sections) {
            string[] vars=section.Keys.Where(used.Contains).ToArray();
            bool cycle=name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && Ci.Equals(section.GetValueOrDefault("type"),"cycle") && section.ContainsKey("key");
            if(!cycle){
                foreach(var line in lines[section]){
                    string lhs=line.Split('=',2)[0].Trim();
                    lhs=Regex.Replace(lhs,@"^(pre|post)\s+","",RegexOptions.IgnoreCase);
                    if(used.Contains(lhs))unknownDrawWrites.Add(lhs);
                }
                continue;
            }
            if(vars.Length==0)continue;
            // Some authors add a quick outfit shortcut to independent detail
            // controls. Every shortcut row is already reachable from those controls.
            if(ShortcutCovered(vars,section)){shortcutColumns.UnionWith(vars);continue;}
            foreach(string v in vars)if(!assigned.Add(v))unknownDrawWrites.Add(v);
            var columns=vars.Select(v=>section[v].Split(',',StringSplitOptions.TrimEntries)).ToArray();
            int count=columns[0].Length;
            if(count is <2 or >32 || vars.Any(v=>!defaults.ContainsKey(v)) ||
                columns.Any(c=>c.Length!=count || c.Any(t=>!int.TryParse(t,out _)))){unknownDrawWrites.UnionWith(vars);continue;}
            // A texture binding already specialized to its starting value freezes its whole key.
            if(vars.Any(v=>cycles.TryGetValue(v,out var fixedValues) && fixedValues.Length==1)){
                foreach(string v in vars)cycles[v]=[defaults[v]];
                continue;
            }
            var rows=new List<int[]>();
            for(int i=0;i<count;i++){
                var row=columns.Select(c=>int.Parse(c[i])).ToArray();
                if(!rows.Any(r=>r.SequenceEqual(row)))rows.Add(row);
            }
            int[] initial=vars.Select(v=>defaults[v]).ToArray();
            int at=rows.FindIndex(r=>r.SequenceEqual(initial));
            if(at<0){rows.Insert(0,initial);at=0;}
            if(rows.Count>1){
                drawAxes.Add(new(path+"|"+name,name,vars,rows.ToArray(),at,drawLabels,keyText.GetValueOrDefault(section)?.ForColumns(section,vars)));
            }
        }
        // The standalone key owns its full range, regardless of where the shortcut appeared in the INI.
        foreach(var axis in drawAxes.Where(a=>a.Variables.Length==1 && shortcutColumns.Contains(a.Variables[0])))
            cycles[axis.Variables[0]]=axis.Rows.Select(row=>row[0]).ToArray();
    }
    // A mod may initialize the bound position resource from a file, then animate a
    // working copy each frame. Only follow explicit, unconditional startup copies.
    void ReadInitialPositions(IEnumerable<List<string>> blocks,ILookup<string,Dictionary<string,string>> sections) {
        var assigned=new HashSet<string>(Ci);
        foreach(var commands in blocks){
            int depth=0;
            foreach(string line in commands) {
                var words=line.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(Ci.Equals(words[0],"if")){depth++;continue;}
                if(Ci.Equals(words[0],"endif")){if(--depth<0){initialPositions.Clear();return;}continue;}
                var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)continue;
                string target=Regex.Replace(pair[0],@"^(?:pre|post)\s+","",RegexOptions.IgnoreCase);
                if(!target.StartsWith("Resource",StringComparison.OrdinalIgnoreCase))continue;
                if(!assigned.Add(target)){initialPositions.Remove(target);continue;}
                var declaration=sections[target].ToArray();
                if(depth!=0 || !Ci.Equals(target,pair[0]) || declaration.Length!=1 || declaration[0].ContainsKey("filename"))continue;
                var src=pair[1].Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                if(src.Length!=2 || !Ci.Equals(src[0],"copy"))continue;
                var file=resources.GetValueOrDefault(src[1]).File;
                if(file!=null && strides.GetValueOrDefault(file.Name)==40 &&
                    (Ci.Equals(Path.GetExtension(file.Name),".buf") || Ci.Equals(Path.GetExtension(file.Name),".vb")))
                    initialPositions[target]=file with {InitialPosition=true};
            }
            if(depth!=0){initialPositions.Clear();return;}
        }
        if(initialPositions.Count==0)return;
        var pending=new Queue<Dictionary<string,string>>(this.sections.Where(s=>Ci.Equals(s.Name,"Present") || overrides.Contains(s.Values) ||
            (s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && s.Values.ContainsKey("key"))).Select(s=>s.Values));
        var visited=new HashSet<Dictionary<string,string>>();
        while(pending.TryDequeue(out var block)) {
            if(!visited.Add(block))continue;
            foreach(string command in lines[block]) {
                var kv=command.Split('=',2,StringSplitOptions.TrimEntries);
                if(kv.Length!=2)continue;
                string key=Regex.Replace(kv[0],@"^(pre|post)\s+","",RegexOptions.IgnoreCase);
                if(Ci.Equals(key,"run") && kv[1].StartsWith("CommandList",StringComparison.OrdinalIgnoreCase))
                    foreach(var next in sections[kv[1]])pending.Enqueue(next);
                else if(initialPositions.TryGetValue(key,out var original))initialPositions[key]=original with {UpdatedDuringPlay=true};
            }
        }
    }
    (ImportFile File,int Width) Binding(Dictionary<string,string> section,string key)=>Binding(key,section.GetValueOrDefault(key)??"");
    (ImportFile File,int Width) Binding(string key,string name) {
        if(Ci.Equals(key,"vb0") && initialPositions.TryGetValue(name,out var initial))return(initial,0);
        return resources.GetValueOrDefault(name);
    }
    // Specialize simple texture switches to the author's initial state. A related
    // geometry switch must use the same state or the selected maps could be mismatched.
    void ResolveTextureDefaults(Dictionary<string,string> section) {
        var edited=new List<string>();var disabled=new List<string>();var frozen=new HashSet<string>(Ci);
        var input=lines[section];
        for(int i=0;i<input.Count;i++) {
            var condition=System.Text.RegularExpressions.Regex.Match(input[i],@"^if\s+(\$\w+)\s*==\s*(\d+)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            string variable=condition.Groups[1].Value;
            if(!condition.Success || !cycles.ContainsKey(variable) || !defaults.TryGetValue(variable,out int initial) ||
                !int.TryParse(condition.Groups[2].Value,out int value)){edited.Add(input[i]);continue;}
            bool use=initial==value;int j=i+1;var keep=new List<string>();var omit=new List<string>();
            for(;j<input.Count && !Ci.Equals(input[j],"endif");j++) {
                if(Ci.Equals(input[j],"else")){use=initial!=value;continue;}
                var kv=input[j].Split('=',2,StringSplitOptions.TrimEntries);
                if(kv.Length!=2 || !(kv[0].StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase) ||
                    kv[0].StartsWith("ps-t",StringComparison.OrdinalIgnoreCase)))break;
                if(use)keep.Add(input[j]);else omit.Add(kv[1].StartsWith("ref ",StringComparison.OrdinalIgnoreCase)?kv[1][4..].Trim():kv[1]);
            }
            if(j==input.Count || !Ci.Equals(input[j],"endif") || (keep.Count+omit.Count)==0){edited.Add(input[i]);continue;}
            edited.AddRange(keep);disabled.AddRange(omit);frozen.Add(variable);i=j;
        }
        if(frozen.Count==0)return;
        originalCommands[section]=input;
        lines[section]=edited;section.Clear();
        foreach(string line in edited){
            var kv=line.Split('=',2,StringSplitOptions.TrimEntries);if(kv.Length!=2)continue;
            section[kv[0]]=section.TryGetValue(kv[0],out string first) && !Ci.Equals(first,kv[1])?"":kv[1];
        }
        foreach(string variable in frozen)cycles[variable]=[defaults[variable]];
        foreach(string key in disabled)if(resources.GetValueOrDefault(key).File is {} f)inactiveTextures.Add(f.Name);
    }
    internal IEnumerable<(ImportFile File,int Width)> Definitions=>resources.Values.Where(v=>v.File!=null);
    internal IEnumerable<(string File,string Slot,long Object)> PositionBindings(Costume costume){
        var byHash=overrides.ToLookup(s=>s["hash"],Ci);
        foreach(var component in costume.Components.Where(c=>c.Layout!=null && c.Position.Length!=0))
            foreach(var row in byHash[component.Position])
                if(Binding(row,"vb0").File is {} file)
                    yield return(file.Name,component.MeshSlot,component.Layout.ObjectId);
    }
    internal PartFiles StockBody(NativeBody body,bool selected) {
        ImportFile Buffer(string suffix,string key) {
            var choices=overrides.Select(s=>Binding(s,key).File).Where(f=>f!=null && (f.InitialPosition || f.Name.EndsWith(".buf",StringComparison.OrdinalIgnoreCase))).Distinct().ToArray();
            var named=choices.Where(f=>Path.GetFileName(f.Name).Equals(body.Prefix+suffix+".buf",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(named.Length==1)return named[0];
            if(selected) {
                int expected=suffix=="Blend"?32:suffix=="Position"?40:body.Layout.UvStride;
                var typed=choices.Where(f=>strides.GetValueOrDefault(f.Name)==expected).ToArray();if(typed.Length==1)return typed[0];
            }
            return null;
        }
        var pos=Buffer("Position","vb0");if(pos==null)return null;
        var weights=Buffer("Blend","vb1");var uv=NativeUvs(Buffer("Texcoord","vb1"),body.Layout);if(weights==null||uv==null)return null;
        var candidates=new List<PartFiles>();
        foreach(var group in overrides.Where(s=>s.ContainsKey("ib")).GroupBy(s=>s["hash"],Ci)) {
            var rows=group.Select(s=>(first:int.TryParse(s.GetValueOrDefault("match_first_index"),out int i)?i:-1,resource:Binding(s,"ib")))
                .Where(r=>r.resource.File!=null && r.resource.Width!=0).OrderBy(r=>r.first).ToArray();
            if(rows.Length!=body.First.Length)continue;
            if(rows.Length==1 && rows[0].first==-1)rows[0].first=0;
            if(!rows.Select(r=>r.first).SequenceEqual(body.First))continue;
            candidates.Add(new(body.Layout,pos,weights,uv,rows.Select(r=>r.resource).ToArray(),ManifestFolder:folder,UsesVerticalOffset:UsesVerticalOffset(group)));
        }
        return candidates.Count==1?candidates[0]:null;
    }
    readonly Dictionary<string,int> strides=new(Ci);
    ImportFile NativeUvs(ImportFile file,MeshLayout layout){
        if(file==null || layout==null || !strides.TryGetValue(file.Name,out int source) || source==layout.UvStride)return file;
        // The two layouts start with COLOR followed by one to four float2 UVs.
        // Preserve their common channels and zero-fill trailing absent attributes.
        int target=layout.UvStride;
        return file with {Open=()=>{
            if(source is not (12 or 20 or 28 or 36) || target is not (12 or 20 or 28 or 36))
                throw new InvalidDataException(Locale.Text("modManifest.UnknownTextureCoordinateFormat", file.Name));
            var bytes=file.Bytes(1024*1024*source);
            if(bytes.Length%source!=0)throw new InvalidDataException(Locale.Text("modManifest.IncompleteTextureCoordinateRecord", file.Name));
            var result=new byte[bytes.Length/source*target];int copied=Math.Min(source,target);
            for(int from=0,to=0;from<bytes.Length;from+=source,to+=target)
                bytes.AsSpan(from,copied).CopyTo(result.AsSpan(to,copied));
            return new MemoryStream(result,false);
        }};
    }
    ImportFile CombinedBlend(IEnumerable<Dictionary<string,string>> positionOverrides,ImportFile position) {
        // Some exporters bind both skinning streams on the position override.
        // VB1 on the texcoord override serves a different pass.
        if(strides.GetValueOrDefault(position.Name)!=40)return null;
        ImportFile blend=null;
        foreach(var section in positionOverrides.Where(s=>s.ContainsKey("vb0") || s.ContainsKey("vb1"))) {
            if(Binding(section,"vb0").File!=position || Binding(section,"vb1").File is not {} file ||
                file==position || strides.GetValueOrDefault(file.Name)!=32 || blend!=null && blend!=file)return null;
            foreach(string line in Commands(section)){
                var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)return null;
                var key=pair[0].ToLowerInvariant();
                if(key is not ("hash" or "match_priority" or "vb0" or "vb1" or "handling" or "draw") && !key.StartsWith('$'))return null;
            }
            blend=file;
        }
        return blend;
    }
    internal Costume[] Detect() {
        var hashes=overrides.Select(v=>v["hash"]).ToHashSet(Ci);
        if(hashes.Count==0)return [];
        var scores=new List<(Costume c,int score)>();
        foreach(var costume in CharacterCatalog.Current.Costumes) {
            // Many renderers can share a stock texture. Its one identifier is one
            // match regardless of how often this outfit uses it.
            int geometry=costume.Components.SelectMany(c=>new[]{c.Position,c.Blend,c.Texcoord,c.Ib})
                .Where(h=>h.Length>0).Distinct(Ci).Count(hashes.Contains);
            int maps=costume.Components.SelectMany(c=>c.Materials).Select(m=>m.Hash)
                .Where(h=>!string.IsNullOrEmpty(h)).Distinct(Ci).Count(hashes.Contains);
            int score=geometry*8+maps;
            if(score>0)scores.Add((costume,score));
        }
        if(scores.Count==0)return [];
        int max=scores.Max(v=>v.score);
        return scores.Where(v=>v.score==max).Select(v=>v.c).ToArray();
    }
    internal void Bind(Costume costume,Action<ImportFile,Slot> addTexture,Action<Slot,PartFiles> addMesh,Action<string> unusedTexture,Action<ImportFile,Slot> conflict) {
        foreach(string file in inactiveTextures)unusedTexture(file);
        foreach(var row in overrides.Where(IsUnboundIndexGroup))
            foreach(var (key,value) in row)
                if((key.StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) || key.StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase)) &&
                    resources.GetValueOrDefault(StripRef(value)).File is {} unused)unusedTexture(unused.Name);
        if(MaterialPasses(costume) is {} composed){
            composed.Bind(costume,addTexture,addMesh,unusedTexture,conflict);
            BoundMaterials.UnionWith(composed.BoundMaterials);
            UnsupportedMeshes.UnionWith(composed.UnsupportedMeshes);MissingPositions.UnionWith(composed.MissingPositions);
            DrawIssues.UnionWith(composed.DrawIssues);
            return;
        }
        var byHash=overrides.ToLookup(v=>v["hash"],Ci);
        var assignments=new List<SurfaceMap>();
        var directSlots=new Dictionary<string,HashSet<string>>(Ci);
        var meshes=new List<(Slot Slot,PartFiles Part)>();
        var inheritedGroups=new HashSet<(Component,int)>();
        void Mesh(Slot slot,PartFiles part)=>meshes.Add((slot,part));
        (ImportFile File,int Width) Resource(IEnumerable<Dictionary<string,string>> sections,string key) {
            var bindings=sections.Where(v=>v.ContainsKey(key)).Select(v=>Binding(v,key));
            var hits=(key=="vb0"?bindings:bindings.Where(r=>r.File!=null)).Distinct().ToArray();
            return hits.Length==1?hits[0]:default;
        }
        void Texture(MaterialMap map,ImportFile file,bool perMaterial=false){
            if(file==null || !PngTexture.IsTexture(file.Name))return;
            void Assign(Slot slot) {
                if(perMaterial)assignments.Add(new(file,slot,map));
                else {
                    addTexture(file,slot);
                    if(!directSlots.TryGetValue(file.Name,out var names))directSlots[file.Name]=names=new(Ci);
                    names.Add(slot.Name);
                }
            }
            if((perMaterial || map.Slot==null) && Profile.Materials.Routes.TryGetValue(costume.Id+"/"+map.Stem,out string route)){
                Assign(slots[route]);return;
            }
            if(map.Slot!=null){Assign(slots[map.Slot]);return;}
            if(!perMaterial)return;
            var matches=slots.Values.Where(s=>s.Character==costume.Character && s.Aliases.Contains(map.Stem,Ci)).ToArray();
            if(matches.Length==1)Assign(matches[0]);
        }
        var materialHashes=costume.Components.SelectMany(c=>c.Materials).ToLookup(m=>m.Hash,Ci);
        foreach(var sameHash in materialHashes){
            var destinations=sameHash.Select(map=>Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+map.Stem)??map.Slot).Distinct(Ci).ToArray();
            bool singleDestination=sameHash.Count()==1 || destinations is [string];
            foreach(var m in sameHash){
                var direct=Resource(byHash[m.Hash],"this").File;
                if(direct==null){
                    var assigned=byHash[m.Hash].Select(s=>s.GetValueOrDefault(@"Resource\GIMI\"+m.Kind))
                        .Where(v=>v!=null).Select(v=>resources.GetValueOrDefault(StripRef(v)).File).Distinct().ToArray();
                    if(assigned.Length==1)direct=assigned[0];
                }
                // A standalone texture override can bind its sole pixel resource directly to t0.
                if(direct==null && singleDestination){
                    var sections=byHash[m.Hash].Where(s=>Commands(s).All(line=>
                        line.Split('=',2,StringSplitOptions.TrimEntries) is [var key,var value] &&
                        (Ci.Equals(key,"hash") || Ci.Equals(key,"match_priority") || Ci.Equals(key,"ps-t0") ||
                         Ci.Equals(key,"run") && (Ci.Equals(value,@"CommandList\global\ORFix\ORFix") || Ci.Equals(value,@"CommandList\global\ORFix\NNFix")))));
                    direct=Resource(sections,"ps-t0").File;
                }
                Texture(m,direct);
                if(sameHash.Count()!=1 || m.Hash.Length==0 || !m.Stem.EndsWith(m.Kind,StringComparison.OrdinalIgnoreCase))continue;
                foreach(var row in byHash[m.Hash].Where(s=>Commands(s).Any(line=>line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
                    Ci.Equals(k,"run") && Ci.Equals(v,@"CommandList\GIMI\SetTextures")))){
                    foreach(var kind in new[]{"Diffuse","LightMap","NormalMap"}){
                        if(Ci.Equals(kind,m.Kind) || !row.TryGetValue(@"Resource\GIMI\"+kind,out var reference))continue;
                        string stem=m.Stem[..^m.Kind.Length]+kind;
                        if(Profile.Materials.Routes.ContainsKey(costume.Id+"/"+stem))
                            Texture(new(m.Group,kind,"",stem),resources.GetValueOrDefault(StripRef(reference)).File,true);
                    }
                }
            }
        }
        foreach(var c in costume.Components) {
            if(c.Ib.Length==0)continue;
            var pos=Resource(byHash[c.Position],"vb0").File;var uv=NativeUvs(Resource(byHash[c.Texcoord],"vb1").File,c.Layout);
            if(c.Layout!=null && pos==null && byHash[c.Position].Any(v=>v.ContainsKey("vb0")))
                MissingPositions.Add((folder,c.MeshSlot,c.Layout.ObjectId));
            var weights=Resource(byHash[c.Blend],"vb1").File;
            if(c.Layout!=null && pos!=null && !byHash[c.Blend].Any(s=>s.ContainsKey("vb1")) && byHash[c.Position].Any(s=>s.ContainsKey("vb1"))){
                weights=CombinedBlend(byHash[c.Position],pos);
                if(weights==null){
                    UnsupportedMeshes.Add((pos.Name,c.MeshSlot,c.Layout.ObjectId));
                    DrawIssues.Add(Locale.Text("modManifest.CouldNotVerifyACommonVertexAndBone", c.Layout.Name));
                }
            }
            // Repeating an unconditional global skip has the same effect as one skip.
            // Preserve duplicate draws and any overrides with additional commands.
            bool seenSkip=false;
            var ibSections=byHash[c.Ib].Where(row=>{
                if(Commands(row).Count!=2 || !Ci.Equals(row.GetValueOrDefault("handling"),"skip"))return true;
                if(seenSkip)return false;
                seenSkip=true;return true;
            }).ToArray();
            var masks=new List<SurfaceMask>();
            var global=ibSections.Where(s=>!s.ContainsKey("match_first_index")).ToArray();
            if(c.Layout!=null && ibSections.Length==1 && global.Length==1 && (Commands(global[0]).Count==2 || IsUnboundIndexGroup(global[0])) &&
                Ci.Equals(global[0].GetValueOrDefault("handling"),"skip") &&
                costume.Components.Any(s=>s!=c && byHash[s.Position].Any())){
                var empty=ImportFile.Hidden(folder,c.Name);
                Mesh(slots[c.MeshSlot],new(c.Layout,empty,empty,empty,c.Groups.Select(_=>(empty,2)).ToArray(),ManifestFolder:folder,Hidden:true));
                foreach(var m in c.Materials)if(resources.GetValueOrDefault("Resource"+m.Stem).File is {} unused)unusedTexture(unused.Name);
                continue;
            }
            // Only an unconditional bare skip suppresses omitted original material groups.
            bool explicitDraws=global.Length==1 && lines[global[0]].Count==2 && Ci.Equals(global[0].GetValueOrDefault("handling"),"skip") &&
                ibSections.All(s=>s==global[0] || int.TryParse(s.GetValueOrDefault("match_first_index"),out int first) && c.First.Contains(first));
            bool bareSkip=explicitDraws;
            bool rebound=ibSections.Any(s=>s.Any(p=>string.IsNullOrEmpty(p.Value) && (Ci.Equals(p.Key,"ib") ||
                p.Key.StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) && !IsEffectSlot(p.Key) || p.Key.StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase))));
            bool ProjectedComponent(string line)=>line.Split('=',2,StringSplitOptions.TrimEntries) is [var key,var value] &&
                Ci.Equals(key,"run") && TexFxComponent.IsMatch(value);
            bool componentOpacity=projectedComponentRanges && ibSections.Any(s=>Commands(s).Any(ProjectedComponent));
            if((rebound || componentOpacity) && bareSkip && c.Layout!=null && pos!=null && weights!=null && uv!=null){
                try{if(MultiMaterialDraws(costume,c,ibSections,pos,weights,uv,Texture,Mesh))continue;}
                catch(InvalidDataException ex){DrawIssues.Add(ex.Message);}
            }
            if(rebound)explicitDraws=false;
            var draws=new StaticMeshDraws();var hidden=new List<string>();
            var indices=new List<(ImportFile,int)>();
            int suppressed=0;
            for(int i=0;i<c.Groups.Length;i++) {
                var group=byHash[c.Ib].Where(v=>v.GetValueOrDefault("match_first_index")==c.First[i].ToString()).ToArray();
                if(group.Length==0 && c.Groups.Length==1)group=global.Where(v=>v.ContainsKey("ib")).ToArray();
                if(bareSkip && group.Length==0)suppressed++;
                if(group.Length==1 && (IsUnboundIndexGroup(group[0]) || bareSkip && EmptyDrawGroup(group[0]))){
                    suppressed++;
                    // Indexed draws cannot emit triangles with the index buffer unbound.
                    indices.Add((new ImportFile(Path.Combine(folder,c.Groups[i]+" (ib = null)"),()=>Stream.Null),2));
                    if(explicitDraws)draws.Add(null,null,0);
                    foreach(var (key,value) in group[0]){
                        if((key.StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) || key.StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase)) &&
                            resources.GetValueOrDefault(StripRef(value)).File is {} file)unusedTexture(file.Name);
                    }
                    continue;
                }
                var ib=Resource(group,"ib");if(ib.File!=null && ib.Width>0)indices.Add(ib);
                var maps=c.Materials.Where(m=>m.Group==c.Groups[i]).ToArray();
                if(ib.File!=null && group.Length==1 && global.All(row=>Commands(row).All(KeepsMaterial)) &&
                    Commands(group[0]).All(KeepsMaterial))inheritedGroups.Add((c,i));
                if(group.Any(row=>Commands(row).Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
                    (IsTextureEffect(k,v) || Ci.Equals(k,"run") && blendDraws.ContainsKey(v))))){
                    var diffuse=maps.FirstOrDefault(m=>m.Kind=="Diffuse");
                    string slot=diffuse==null?null:Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+diffuse.Stem)??diffuse.Slot;
                    var mask=group.Length==1?ReadBlendSurface(Commands(group[0]),slot,i)??ReadSurfaceMask(Commands(group[0]),slot,i):null;
                    if(mask!=null && c.MeshSlot!=null && TransparencyCatalog.Current.Routes.ContainsKey(c.MeshSlot))masks.Add(mask);
                    else if(group.SelectMany(Commands).Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && Ci.Equals(k,"run") && blendDraws.ContainsKey(v)))
                        DrawIssues.Add(Locale.Text("modManifest.CouldNotBindThisGroupSSeparateTransparency", c.Groups[i]));
                    else DrawIssues.Add(TextureEffectNotice);
                }
                if(explicitDraws) {
                    int callerCount=c.First[i]==0 && i+1<c.First.Length?c.First[i+1]:0;
                    var commands=group.Length==1?lines[group[0]]:null;
                    var geometryCommands=componentOpacity?commands?.Where(l=>!ProjectedComponent(l)):commands;
                    explicitDraws=group.Length<=1 && draws.Add(geometryCommands?.ToArray(),ib.File,ib.Width,callerCount);
                    if(group.Length==0)foreach(var m in maps) {
                        var unused=resources.GetValueOrDefault("Resource"+m.Stem).File;
                        if(unused!=null)hidden.Add(unused.Name);
                    }
                }
                // Prefer a declared resource semantic. Arbitrary names need a complete, ordered binding.
                foreach(var v in group) {
                    foreach(var map in maps) {
                        if(!v.TryGetValue(@"Resource\GIMI\"+map.Kind,out var value))continue;
                        string name=value.StartsWith("ref ",StringComparison.OrdinalIgnoreCase)?value[4..].Trim():value;
                        Texture(map,resources.GetValueOrDefault(name).File,true);
                    }
                    var bound=v.Where(p=>p.Key.StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) && !IsEffectSlot(p.Key) &&
                        resources.GetValueOrDefault(p.Value).File is {} f && PngTexture.IsTexture(f.Name)).ToArray();
                    var primary=Enumerable.Range(0,maps.Length).Select(i=>"ps-t"+i).ToHashSet(Ci);
                    bool ordered=maps.Length>0 && primary.IsSubsetOf(bound.Select(p=>p.Key));
                    // Additional shader inputs can end in "Diffuse" too. Once the ordinary
                    // register table is complete, those inputs cannot supply another outfit.
                    if(ordered)bound=bound.Where(p=>primary.Contains(p.Key)).ToArray();
                    var targets=new Dictionary<string,MaterialMap>(Ci);
                    foreach(var pair in bound){
                        string semantic=Regex.Replace(pair.Value,@"(?:\.\d+)+$","");
                        var named=maps.Where(m=>semantic.EndsWith(m.Kind,StringComparison.OrdinalIgnoreCase)).ToArray();
                        if(named.Length==0 && primary.Contains(pair.Key) &&
                            NamedTextureChannel(maps,semantic,resources[pair.Value].File) is {} channel)named=[channel];
                        if(named.Length==0 && !ordered){
                            var stem=Path.GetFileNameWithoutExtension(resources[pair.Value].File.Name);
                            named=maps.Where(m=>Ci.Equals(m.Stem,stem)).ToArray();
                            // A qualified variant can be used on another native material.
                            // Require agreement between the declaration and the DDS channel
                            // before recovering a binding from an incomplete register table.
                            string family=semantic.Split('.')[0];
                            if(named.Length==0 && primary.Contains(pair.Key) && family!=semantic)
                                named=maps.Where(m=>family.EndsWith(m.Kind,StringComparison.OrdinalIgnoreCase) &&
                                    stem.EndsWith(m.Kind,StringComparison.OrdinalIgnoreCase)).ToArray();
                        }
                        if(named.Length==1)targets[pair.Key]=named[0];
                        else if(ordered)targets[pair.Key]=maps[int.Parse(pair.Key.AsSpan(4))];
                    }
                    // Legacy resource names can imply the same channel twice. A complete
                    // register table still specifies one distinct channel at each position.
                    if(ordered && targets.Values.Distinct().Count()!=maps.Length)
                        for(int k=0;k<maps.Length;k++)targets["ps-t"+k]=maps[k];
                    foreach(var pair in bound) {
                        if(!targets.TryGetValue(pair.Key,out var target))continue;
                        if(!primary.Contains(pair.Key)){
                            if(targets.Any(t=>primary.Contains(t.Key) && t.Value==target))continue;
                            var file=resources[pair.Value].File;
                            var destination=Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+target.Stem)??target.Slot;
                            if(directSlots.TryGetValue(file.Name,out var explicitSlots)){
                                if(!explicitSlots.Contains(destination))continue;
                            }else{
                                var namedSlots=Profile.NamedSlots(Path.GetFileNameWithoutExtension(file.Name),costume.Character);
                                if(namedSlots.Length>0 && namedSlots.All(s=>!Ci.Equals(s.Name,destination)))continue;
                            }
                        }
                        Texture(target,resources[pair.Value].File,true);
                    }
                }
            }
            if(c.Layout==null || pos==null || weights==null || uv==null)continue;
            if(bareSkip && suppressed==c.Groups.Length){
                var empty=ImportFile.Hidden(folder,c.Name);
                Mesh(slots[c.MeshSlot],new(c.Layout,pos,weights,uv,c.Groups.Select(_=>(empty,2)).ToArray(),ManifestFolder:folder,Hidden:true));
                foreach(string file in hidden)unusedTexture(file);
                continue;
            }
            var buffers=new PartFiles(c.Layout,pos,weights,uv,indices.ToArray(),ManifestFolder:folder,UsesVerticalOffset:UsesVerticalOffset(ibSections),Masks:masks.Count==0?null:masks.ToArray());
            var variants=explicitDraws?draws.Build(buffers,cycles,defaults,drawAxes,unknownDrawWrites,drawLabels):[];
            if(variants.Count>0) {
                if(componentOpacity)DrawIssues.Add(Locale.Text("modManifest.CouldNotApplyTheOpacityMaskToThis"));
                foreach(var variant in variants)Mesh(slots[c.MeshSlot],variant);
                foreach(string file in hidden)unusedTexture(file);
            } else if(rebound ||
                bareSkip && ibSections.Any(s=>lines[s].Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && IsRangeDraw(k,v)))) {
                UnsupportedMeshes.Add((pos.Name,c.MeshSlot,c.Layout.ObjectId));
                string extra=string.Join(", ",ibSections.SelectMany(s=>Commands(s))
                    .Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
                    .Where(kv=>kv.Length==2 && Ci.Equals(kv[0],"run") && kv[1].StartsWith(@"CommandList\TexFx\",StringComparison.OrdinalIgnoreCase))
                    .Select(kv=>kv[1]).Distinct(Ci));
                var reason=rebound?Locale.Text("modManifest.TheModReassignsIndicesOrMaterialsBetweenDraw"):Locale.Text("modManifest.TheTriangleRangesDependOnUnsupportedCommands");
                if(extra.Length>0)reason=Locale.Text("report.withCommands",reason,extra);
                DrawIssues.Add(Locale.Text("report.detail",c.Layout.Name??Locale.Text("modManifest.Model"),reason));
            } else if(indices.Count==c.Groups.Length){
                // Some exporters hide a whole component by replacing every stream, including
                // every material group's index buffer, with an explicitly bound empty file.
                bool replacesOriginal=global.Length==1 && Ci.Equals(global[0].GetValueOrDefault("handling"),"skip");
                bool empty=replacesOriginal && indices.Count>0 && !pos.UpdatedDuringPlay && pos.IsEmpty() && weights.IsEmpty() && uv.IsEmpty() &&
                    indices.All(i=>i.Item1.IsEmpty()) && ibSections.All(s=>Commands(s).All(line=>
                        line.Split('=',2,StringSplitOptions.TrimEntries) is not [var key,var value] ||
                        !Ci.Equals(key,"drawindexed") || Ci.Equals(value,"auto") || StaticMeshDraws.EmptyIndexedDraw(value)));
                Mesh(slots[c.MeshSlot],empty?buffers with {Hidden=true}:buffers);
            }
        }
        ResolveSharedMaterials(costume,assignments,meshes,inheritedGroups);
        foreach(var (slot,part) in meshes)addMesh(slot,part);
        foreach(var group in assignments.GroupBy(a=>a.Slot.Name)) {
            var files=group.Select(a=>a.File).Distinct().ToArray();
            bool shared=files.Length>1 && group.Select(a=>a.Map.Stem).Distinct(Ci).Skip(1).Any();
            bool incompatible=shared && files.Select(Digest).Distinct().Skip(1).Any();
            if(shared && !incompatible){
                addTexture(files[0] with {Sources=files.SelectMany(f=>f.Sources??[f.Name]).Distinct(Ci).ToArray()},group.First().Slot);
                continue;
            }
            foreach(var f in files) {
                if(incompatible)conflict(f,group.First().Slot);else addTexture(f,group.First().Slot);
            }
        }
    }
    static bool IsMaterialSetup(string command)=>Ci.Equals(command,@"CommandList\GIMI\SetTextures") ||
        Ci.Equals(command,@"CommandList\global\ORFix\ORFix") || Ci.Equals(command,@"CommandList\global\ORFix\NNFix");
    bool IsUnboundIndexGroup(Dictionary<string,string> section){
        if(!Ci.Equals(section.GetValueOrDefault("ib"),"null"))return false;
        bool unbound=false;
        foreach(string line in Commands(section)){
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2)return false;
            string key=pair[0].ToLowerInvariant();
            if(UnbindsIndices(key,pair[1]))unbound=true;
            else if(key=="drawindexed"){if(!unbound)return false;}
            else if(key is not ("hash" or "match_first_index" or "match_priority") && !(key=="handling" && Ci.Equals(pair[1],"skip")) &&
                !key.StartsWith("ps-t") && !key.StartsWith(@"resource\gimi\") &&
                !(key=="run" && IsMaterialSetup(pair[1])))return false;
        }
        return unbound;
    }
    bool EmptyDrawGroup(Dictionary<string,string> section){
        var commands=Commands(section);
        return section.ContainsKey("drawindexed") && commands.All(line=>
            line.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
            (DrawBinding.IsMatch(k) || k.ToLowerInvariant() is "hash" or "match_first_index" or "match_priority" ||
            Ci.Equals(k,"drawindexed") && StaticMeshDraws.EmptyIndexedDraw(v) || Ci.Equals(k,"handling") && Ci.Equals(v,"skip") ||
            Ci.Equals(k,"run") && IsMaterialSetup(v)));
    }
}
