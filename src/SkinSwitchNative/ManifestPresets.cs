using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    internal record PresetPlan(List<Choice> Choices,bool Incomplete,HashSet<string> Unused=null);
    static readonly Regex SwitchCondition=new(@"^(if|else\s+if|elif)\s+(\$\w+)\s*==\s*(-?\d+)$",RegexOptions.IgnoreCase);
    static readonly Regex DrawBinding=new(@"^(vb[01]|ib|this|ps-t\d+|resource\\gimi\\\w+)$",RegexOptions.IgnoreCase);
    static bool UnbindsIndices(string key,string value)=>Ci.Equals(key,"ib") && Ci.Equals(value,"null");

    // Project a finite switch into ordinary overrides, then reuse the same
    // hash, material and geometry binding code as a single-outfit manifest.
    readonly bool projectedComponentRanges;
    ModManifest(ModManifest source,IEnumerable<(string Name,List<string> Commands)> projection,bool componentRanges=false) {
        projectedComponentRanges=componentRanges;
        folder=source.folder;resources=source.resources;strides=source.strides;initialPositions=source.initialPositions;
        blendDraws=source.blendDraws;
        digests=source.digests;stockChannels=source.stockChannels;gameRoot=source.gameRoot;
        foreach(var (name,commands) in projection) {
            var values=new Dictionary<string,string>(Ci);
            foreach(string line in commands) {
                var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(kv.Length==2)values[kv[0]]=values.TryGetValue(kv[0],out string old) && !Ci.Equals(old,kv[1])?"":kv[1];
            }
            overrides.Add(values);sections.Add((name,values));lines.Add(values,commands);
        }
    }
    internal PresetPlan Presets(Costume costume,string path) {
        if(presetCycles.Count!=1)return null;
        var (variable,states)=presetCycles.Single();
        if(states.Length<2 || !defaults.TryGetValue(variable,out int initial) || !states.Contains(initial))return null;
        // A time/skill-driven write supersedes the keyboard cycle at runtime.
        if(sections.Any(s=>!s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) &&
            Commands(s.Values).Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var lhs,_] &&
                (Ci.Equals(lhs,variable)||Ci.Equals(lhs,"post "+variable)||Ci.Equals(lhs,"pre "+variable)))))return null;
        return Project(costume,path,variable,states,initial);
    }
    List<string> Commands(Dictionary<string,string> section)=>originalCommands.GetValueOrDefault(section)??lines[section];
    delegate bool PresetCommand(string line,string key,string value,bool conditional);
    bool WalkPreset(List<string> input,string variable,int state,ILookup<string,Dictionary<string,string>> local,
        PresetCommand visit,ref int steps,int depth=0,bool conditional=false) {
        if(depth>8)return false;
        var stack=new Stack<(bool Parent,bool Taken,bool End)>();bool enabled=true;
        foreach(string line in input) {
            if(++steps>65536)return false;
            var match=SwitchCondition.Match(line);
            if(match.Success) {
                if(!Ci.Equals(match.Groups[2].Value,variable) || !int.TryParse(match.Groups[3].Value,out int n))return false;
                bool hit=state==n;
                if(Ci.Equals(match.Groups[1].Value,"if")){stack.Push((enabled,hit,false));enabled&=hit;}
                else {
                    if(!stack.TryPop(out var old) || old.End)return false;
                    enabled=old.Parent && !old.Taken && hit;stack.Push((old.Parent,old.Taken||hit,false));
                }
                continue;
            }
            if(Ci.Equals(line,"else")){
                if(!stack.TryPop(out var old) || old.End)return false;
                enabled=old.Parent && !old.Taken;stack.Push((old.Parent,true,true));continue;
            }
            if(Ci.Equals(line,"endif")){if(!stack.TryPop(out var old))return false;enabled=old.Parent;continue;}
            var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(kv.Length==2 && Regex.IsMatch(kv[0],@"^(pre|post)\s+\$\w+$",RegexOptions.IgnoreCase) &&
                !Ci.Equals(kv[0].Split(' ').Last(),variable))continue;
            if(kv.Length!=2 || Regex.IsMatch(kv[0],@"\s") || line.StartsWith("if ",StringComparison.OrdinalIgnoreCase))return false;
            if(!enabled)continue;
            bool guarded=conditional || stack.Count>0;
            if(Ci.Equals(kv[0],"run") && local.Contains(kv[1])) {
                var calls=local[kv[1]].ToArray();
                if(calls.Length!=1 || !WalkPreset(Commands(calls[0]),variable,state,local,visit,ref steps,depth+1,guarded))return false;
            }else if(!visit(line,kv[0],kv[1],guarded))return false;
        }
        return stack.Count==0;
    }
    PresetPlan Project(Costume costume,string path,string variable,int[] states,int initial){
        bool hasModelFiles=Definitions.Any(d=>Path.GetExtension(d.File.Name).ToLowerInvariant() is ".ib" or ".buf" or ".vb");
        var local=sections.Where(s=>s.Name.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase)).ToLookup(s=>s.Name,s=>s.Values,Ci);
        var hashes=costume.Components.SelectMany(c=>new[]{c.Ib,c.Position,c.Blend,c.Texcoord}.Concat(c.Materials.Select(m=>m.Hash))).ToHashSet(Ci);
        var anchors=sections.Where(s=>overrides.Contains(s.Values) && hashes.Contains(s.Values["hash"])).ToArray();
        if(!anchors.Any(s=>Commands(s.Values).Any(l=>SwitchCondition.IsMatch(l) ||
            l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && Ci.Equals(k,"run") && local.Contains(v))))return null;
        var result=new List<Choice>();
        var issues=new HashSet<string>();
        var unused=new HashSet<string>(Ci);
        var keys=sections.Where(s=>s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) &&
            Ci.Equals(s.Values.GetValueOrDefault("type"),"cycle") && s.Values.ContainsKey("key") && s.Values.ContainsKey(variable)).ToArray();
        var text=keys.Length==1?keyText.GetValueOrDefault(keys[0].Values)?.ForColumns(keys[0].Values,[variable]):null;
        string caption=text?.Title??(keys.Length==1?KeyText.SectionTitle(keys[0].Name):variable);
        bool incomplete=false,switched=false;
        for(int index=0;index<states.Length;index++) {
            var projection=new List<(string,List<string>)>();bool missing=false;int steps=0;
            foreach(var (name,source) in anchors) {
                var commands=new List<string>();
                if(!WalkPreset(Commands(source),variable,states[index],local,
                    (line,key,value,conditional)=>Collect(line,key,value,conditional,commands),ref steps))return null;
                projection.Add((name,commands));
            }
            var view=new ModManifest(this,projection);
            // Explicit index slices are handled by the static draw reader only for a
            // globally skipped index buffer. Other rendering passes need their own handling.
            if(view.overrides.Any(s=>view.lines[s].Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] &&
                Ci.Equals(k,"drawindexed") && !Ci.Equals(v,"auto")) && !view.overrides.Any(other=>Ci.Equals(other["hash"],s["hash"]) &&
                view.lines[other].Count==2 && Ci.Equals(other.GetValueOrDefault("handling"),"skip"))))return null;
            var textures=new Dictionary<string,Choice>();
            var meshes=new Dictionary<Slot,List<PartFiles>>();
            void AddTexture(ImportFile file,Slot slot) {
                if(textures.TryGetValue(slot.Name,out var old) && !Ci.Equals(old.Name,file.Name)){missing=true;return;}
                textures[slot.Name]=new(file.Name,slot,file.Open,Declared:true,Sources:file.Sources,IsAtlas:file.IsAtlas);
            }
            view.Bind(costume,AddTexture,(s,p)=>{
                if(!meshes.TryGetValue(s,out var list))meshes[s]=list=[];
                if(list.Any(b=>b.Layout.ObjectId==p.Layout.ObjectId))missing=true;
                list.Add(p);
            },f=>unused.Add(f),(_,_)=>missing=true);
            bool expectsMesh=projection.Any(p=>p.Item2.Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,_] && Ci.Equals(k,"vb0")));
            if(missing || view.UnsupportedMeshes.Count>0 || (expectsMesh && meshes.Count==0) || (meshes.Count+textures.Count)==0){
                issues.UnionWith(view.DrawIssues);incomplete=true;continue;
            }
            BoundMaterials.UnionWith(view.BoundMaterials);
            issues.UnionWith(view.DrawIssues);
            var pieces=meshes.SelectMany(g=>g.Value).Where(p=>!p.Hidden).Select(p=>p.Positions.Name).ToArray();
            var folders=(pieces.Length>0?pieces:textures.Values.Select(t=>t.Name)).Select(Path.GetDirectoryName).Distinct(Ci).ToArray();
            string label=folders.Length==1?Path.GetFileName(folders[0]):null;
            var preset=new OutfitPreset(path,index,states[index]==initial,label,caption);
            result.AddRange(textures.Values.Select(t=>t with {Preset=preset}));
            foreach(var (slot,parts) in meshes) {
                result.Add(new(parts[0].Positions.Name,slot,null,parts,Declared:true,Preset:preset));
            }

            bool Collect(string line,string key,string value,bool conditional,List<string> output) {
                if(output.Count>=8192)return false;
                if(Ci.Equals(key,"run") && blendDraws.ContainsKey(value)){output.Add(line);return true;}
                if(Ci.Equals(key,"ps-t69") || IsTextureEffect(key,value)){output.Add(line);return true;}
                if(IsEffectSlot(key)){issues.Add(TextureEffectNotice);return true;}
                if(DrawBinding.IsMatch(key)) {
                    var target=StripRef(value);
                    if(!UnbindsIndices(key,value) && resources.GetValueOrDefault(target).File==null){
                        // A texture-only add-on may use a vertex override just to mark the character active.
                        if(!hasModelFiles && Ci.Equals(key,"vb0") && !conditional &&
                            !sections.Any(s=>s.Values.ContainsKey("ib") || s.Values.ContainsKey("drawindexed")))return true;
                        issues.Add(Locale.Text("manifestPresets.TheIniReferencesAnUnavailableResource", variable, states[index], target));
                        missing=true;
                    }
                    if(conditional)switched=true;
                } else if(Ci.Equals(key,"run") && !IsMaterialSetup(value))return false;
                else if(!key.StartsWith('$') && key.ToLowerInvariant() is not ("hash" or "match_priority" or "match_first_index" or "handling" or "draw" or "drawindexed" or "run"))return false;
                output.Add(line);return true;
            }
        }
        if(!switched)return null;
        DrawIssues.UnionWith(issues);
        var presets=result.Select(c=>c.Preset).Distinct().ToArray();
        var labels=presets.ToDictionary(p=>p,p=>p.Label);
        foreach(var group in presets.GroupBy(p=>p.Label,Ci).Where(g=>g.Count()>1 || string.IsNullOrWhiteSpace(g.Key))) {
            var members=group.ToHashSet();
            var distinctMaps=result.Where(c=>c.Parts==null && members.Contains(c.Preset)).GroupBy(c=>c.Slot.Name)
                .Select(g=>g.ToArray()).FirstOrDefault(maps=>maps.Length==members.Count &&
                    maps.Select(ImportLooks.FileLook).Distinct(Ci).Count()==members.Count && members.Count>1);
            if(distinctMaps!=null)foreach(var map in distinctMaps)labels[map.Preset]=ImportLooks.FileLook(map);
            else foreach(var p in members)labels[p]=drawLabels.State([variable],[states[p.Order]]);
        }
        var rows=presets.Select(p=>new[]{states[p.Order]}).ToArray();
        var display=DrawLabels.DistinctRows(presets.Select((p,i)=>text?.Option(rows[i])??labels[p]).ToArray(),[variable],rows);
        for(int i=0;i<presets.Length;i++)labels[presets[i]]=display[i];
        return new(result.Select(c=>c with {Preset=c.Preset with {Label=labels[c.Preset]}}).ToList(),incomplete,unused);
    }
}
