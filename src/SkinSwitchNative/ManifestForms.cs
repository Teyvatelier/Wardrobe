using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // An old IB hash can change independently of all three vertex buffers.
    // Accept it only if the complete group boundaries identify one anchored component and one IB.
    internal void ResolveIndexGroups(Costume costume){
        var hashes=overrides.Select(s=>s["hash"]).ToHashSet(Ci);
        var known=costume.Components.SelectMany(c=>new[]{c.Ib,c.Position,c.Texcoord,c.Blend}.Concat(c.Materials.Select(m=>m.Hash))).ToHashSet(Ci);
        var candidates=costume.Components.Where(c=>c.Layout!=null && !hashes.Contains(c.Ib) &&
            new[]{c.Position,c.Texcoord,c.Blend}.All(h=>h.Length>0 && hashes.Contains(h))).ToArray();
        if(candidates.Length==0)return;
        var lists=sections.Where(s=>s.Name.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase)).ToLookup(s=>s.Name,s=>s.Values,Ci);
        bool Pass(Dictionary<string,string> row,bool needSkip,bool needDraw,bool needBuffer=false) {
            if(needSkip && needDraw && !needBuffer && Ci.Equals(row.GetValueOrDefault("handling"),"skip") &&
                Ci.Equals(row.GetValueOrDefault("drawindexed"),"auto"))return true;
            // A merger may delegate either the global skip or the per-material draw.
            // Prove the required commands for every state of a single authored key.
            int steps=0;
            bool Draws(string variable,int state){
                bool skip=false,auto=false,bound=false;
                bool Inspect(string line,string key,string value,bool conditional){
                    if(Ci.Equals(key,"handling"))return skip=Ci.Equals(value,"skip");
                    if(Ci.Equals(key,"drawindexed"))return auto=Ci.Equals(value,"auto") && (!needBuffer || bound);
                    if(Ci.Equals(key,"ib")){bound=resources.GetValueOrDefault(value).File!=null;return !needBuffer || bound;}
                    if(Ci.Equals(key,"run") && blendDraws.ContainsKey(value))return auto=!needBuffer || bound;
                    return key.ToLowerInvariant() is "hash" or "match_first_index" or "match_priority" || DrawBinding.IsMatch(key);
                }
                return WalkPreset(Commands(row),variable,state,lists,Inspect,ref steps) &&
                    (!needSkip || skip) && (!needDraw || auto) && (!needBuffer || bound);
            }
            return Draws("",0) || presetCycles.Any(cycle=>defaults.TryGetValue(cycle.Key,out int initial) &&
                cycle.Value.Append(initial).Distinct().All(state=>Draws(cycle.Key,state)));
        }
        IEnumerable<(ImportFile File,int Width)> Buffers(Dictionary<string,string> row,string register){
            var pending=new Stack<Dictionary<string,string>>();pending.Push(row);
            var seen=new HashSet<Dictionary<string,string>>();
            while(pending.TryPop(out var section)){
                if(!seen.Add(section))continue;
                foreach(string line in Commands(section)){
                    var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(kv.Length!=2)continue;
                    if(Ci.Equals(kv[0],register))yield return resources.GetValueOrDefault(kv[1]);
                    if(Ci.Equals(kv[0],"run"))foreach(var target in lists[kv[1]])pending.Push(target);
                }
            }
        }
        var matches=new List<(Component Part,Dictionary<string,string>[] Sections)>();
        foreach(var group in overrides.Where(s=>!known.Contains(s["hash"])).GroupBy(s=>s["hash"],Ci)){
            var rows=group.Where(s=>s.ContainsKey("match_first_index")).ToArray();
            bool global=group.Count()==rows.Length+1 && group.Any(s=>!s.ContainsKey("match_first_index") &&
                (Pass(s,true,true) || Pass(s,true,false) && rows.All(r=>Pass(r,false,true,true))));
            bool perGroup=rows.Length>1 && rows.Length==group.Count() && rows.All(r=>Pass(r,true,true));
            if(rows.Length==0 || !(global || perGroup))continue;
            // An explicitly unbound group keeps its original boundary even when
            // this variant removes all its triangles. Require evidence from a visible group.
            var buffers=rows.Where(row=>!IsUnboundIndexGroup(row)).Select(row=>Buffers(row,"ib").Distinct().ToArray()).ToArray();
            if(buffers.Length==0 || buffers.Any(b=>!b.Any(r=>r.File!=null && r.Width is 2 or 4) || b.Any(r=>r.File!=null && r.Width is not (2 or 4))))continue;
            var first=rows.Select(r=>int.TryParse(r["match_first_index"],out int i)?i:-1).Order().ToArray();
            var parts=candidates.Where(c=>first.SequenceEqual(c.First)).ToArray();
            // A sole group starting at zero is common even on unrelated objects in the same mod.
            // Require its index range to reach the end of the explicitly bound vertex buffer.
            if(parts.Length>0 && first.Length==1){
                var extents=new HashSet<long>();
                foreach(var (ib,width) in buffers[0]){
                    if(ib==null){extents.Add(0);break;}
                    var raw=ib.Bytes(16*1024*1024);
                    if(raw.Length==0 || raw.Length%(3*width)!=0){extents.Add(0);break;}
                    uint last=0;
                    for(int at=0;at<raw.Length;at+=width)last=Math.Max(last,width==4?BitConverter.ToUInt32(raw,at):BitConverter.ToUInt16(raw,at));
                    extents.Add(40L*(last+1L));
                }
                if(extents.Count!=1 || extents.Contains(0))continue;
                parts=parts.Where(c=>{
                    var pos=overrides.Where(s=>Ci.Equals(s["hash"],c.Position)).SelectMany(s=>Buffers(s,"vb0")).Select(r=>r.File).Distinct().ToArray();
                    return pos.Length>0 && pos.All(f=>f!=null && extents.Contains(f.Bytes(40*1024*1024).Length));
                }).ToArray();
            }
            if(parts.Length==1)matches.Add((parts[0],group.ToArray()));
        }
        foreach(var match in matches.Where(m=>matches.Count(other=>other.Part==m.Part)==1)){
            foreach(var row in match.Sections){
                row["hash"]=match.Part.Ib;
                foreach(var commands in new[]{lines[row],Commands(row)}.Distinct()){
                    for(int i=0;i<commands.Count;i++)
                        if(Ci.Equals(commands[i].Split('=',2)[0].Trim(),"hash"))commands[i]="hash = "+match.Part.Ib;
                }
            }
        }
    }

    internal List<Choice> FormChoices(Costume costume,string path){
        var form=FormVariant.All.SingleOrDefault(f=>f.Character==costume.Character);
        if(form==null)return null;
        Dictionary<string,string> Trigger(string hash){
            var hits=overrides.Where(s=>Ci.Equals(s["hash"],hash)).ToArray();return hits.Length==1?hits[0]:null;
        }
        var normal=Trigger(form.BaseTrigger);var alternate=Trigger(form.AlternateTrigger);
        if(normal==null || alternate==null)return null;
        string[] Body(Dictionary<string,string> s)=>Commands(s).Where(l=>!Regex.IsMatch(l,@"^(hash|match_priority)\s*=",RegexOptions.IgnoreCase)).ToArray();
        var a=Body(normal);var b=Body(alternate);
        if(b.Length==3 && Trigger(form.MenuTrigger) is {} menu){
            var guard=Regex.Match(b[0],@"^if\s+(\$\w+)\s*==\s*0$",RegexOptions.IgnoreCase);
            if(!guard.Success || !Ci.Equals(b[2],"endif") || !menu.TryGetValue(guard.Groups[1].Value,out var flag) || flag!="1")return null;
            string menuFlag=Regex.Escape(guard.Groups[1].Value);
            if(!sections.Any(s=>Ci.Equals(s.Name,"Present") && Commands(s.Values).Any(l=>
                Regex.IsMatch(l,@"^post\s+"+menuFlag+@"\s*=\s*0$",RegexOptions.IgnoreCase))))return null;
            b=[b[1]];
        }
        if(a.Length!=1 || b.Length!=1)return null;
        var first=a[0].Split('=',2,StringSplitOptions.TrimEntries);var second=b[0].Split('=',2,StringSplitOptions.TrimEntries);
        if(first.Length!=2 || second.Length!=2 || !Regex.IsMatch(first[0],@"^\$\w+$") || !Ci.Equals(first[0],second[0]) ||
            !int.TryParse(first[1],out int light) || !int.TryParse(second[1],out int dark) || light==dark)return null;
        var writes=new Regex(@"^(?:(?:pre|post)\s+)?"+Regex.Escape(first[0])+@"\s*=(?!=)",RegexOptions.IgnoreCase);
        if(sections.Any(s=>s.Values!=normal && s.Values!=alternate && Commands(s.Values).Any(writes.IsMatch)))return null;
        var plan=Project(costume,path,first[0],[light,dark],defaults.GetValueOrDefault(first[0])==dark?dark:light);
        if(plan==null || plan.Incomplete)return null;
        var lightChoices=plan.Choices.Where(c=>c.Preset.Order==0).ToDictionary(c=>c.Slot.Name);
        var darkChoices=plan.Choices.Where(c=>c.Preset.Order==1).ToDictionary(c=>c.Slot.Name);
        if(!lightChoices.Keys.ToHashSet().SetEquals(darkChoices.Keys))return null;
        // The native form transition switches materials on a shared mesh. If the
        // manifest replaces that mesh per form, expose its complete static outfits.
        foreach(var (slot,basis) in lightChoices.Where(p=>p.Value.Parts!=null)){
            var other=darkChoices[slot].Parts;
            if(other==null)return null;
            if(other.Count!=basis.Parts.Count || other.Zip(basis.Parts).Any(pair=>
                (pair.First with {Indices=pair.Second.Indices})!=pair.Second || !pair.First.Indices.SequenceEqual(pair.Second.Indices))){
                DrawIssues.Add(Locale.Text("manifestForms.TheFormsUseDifferent3DModelsChooseA"));
                return plan.Choices;
            }
        }
        var result=lightChoices.Values.Select(c=>c with {Preset=null}).ToList();
        foreach(var (slot,other) in darkChoices){
            var basis=lightChoices[slot];
            if(other.Parts!=null || basis.Parts!=null){
                if(other.Parts==null || basis.Parts==null)return null;
                continue;
            }
            if(Ci.Equals(basis.Name,other.Name))continue;
            var target=FormProfile.Alternate(costume.Character,basis.Slot);
            if(target==null)return null;
            result.Add(other with {Slot=target,Preset=null});
        }
        return result;
    }

    // When each form ships a full mesh in its own folder, pair a loose named map
    // (such as the face) with that form only if every folder has one clear match.
    internal void IncludeFormFolderTextures(List<Choice> choices,List<ImportFile> files,string character){
        var states=choices.GroupBy(item=>item.Preset).Select(group=>new {
            Preset=group.Key,Slots=group.Select(c=>c.Slot.Name).ToHashSet(Ci),
            Folders=group.SelectMany(c=>c.Parts??[]).Where(p=>!p.Hidden)
                .Select(p=>Path.GetDirectoryName(p.Positions.Name)).Distinct(Ci).ToArray()
        }).ToArray();
        if(states.Any(s=>s.Folders.Length!=1) || states.Select(s=>s.Folders[0]).Distinct(Ci).Count()!=states.Length)return;
        var stateByFolder=states.ToDictionary(s=>s.Folders[0],Ci);
        var declared=Definitions.Select(r=>r.File.Name).ToHashSet(Ci);
        var extras=new List<Choice>();
        foreach(var file in files){
            if(!PngTexture.IsTexture(file.Name) || declared.Contains(file.Name) ||
                !stateByFolder.TryGetValue(Path.GetDirectoryName(file.Name),out var state))continue;
            var slots=Profile.NamedSlots(Path.GetFileNameWithoutExtension(file.Name),character);
            if(slots.Length==1 && !state.Slots.Contains(slots[0].Name))
                extras.Add(new(file.Name,slots[0],file.Open,Preset:state.Preset));
        }
        foreach(var group in extras.GroupBy(c=>c.Slot.Name))
            if(group.Count()==states.Length && group.Select(c=>c.Preset).Distinct().Count()==states.Length)choices.AddRange(group);
    }
}
