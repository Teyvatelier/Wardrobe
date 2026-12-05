using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    sealed record PassGroup(string Buffer,Dictionary<string,string> Material,List<(int First,int Count)> Ranges);

    // Some exporters issue part of a material's draws inside another submesh.
    // Recover those triangles only when both the IB and all ordinary texture
    // bindings agree with their owning material, with no repeated draw range.
    ModManifest MaterialPasses(Costume costume){
        // Some exporters give two sequential draw sections the same caller.
        // Feed both explicit passes to the ordinary per-draw material reader.
        var joined=new Dictionary<Dictionary<string,string>,List<string>>();
        var consumed=new HashSet<Dictionary<string,string>>();
        foreach(var c in costume.Components.Where(c=>c.Layout!=null)){
            var hits=overrides.Where(s=>Ci.Equals(s["hash"],c.Ib)).ToArray();
            var global=hits.Where(s=>!s.ContainsKey("match_first_index")).ToArray();
            if(global.Length!=1 || Commands(global[0]).Count!=2 || !Ci.Equals(global[0].GetValueOrDefault("handling"),"skip"))continue;
            foreach(var matches in hits.Where(s=>s.ContainsKey("match_first_index")).GroupBy(s=>s["match_first_index"]).Where(g=>g.Count()>1)){
                var rows=matches.ToArray();
                if(!int.TryParse(matches.Key,out int first) || !c.First.Contains(first) || rows.Any(s=>!s.ContainsKey("drawindexed") ||
                    !s.TryGetValue("ib",out var buffer) || resources.GetValueOrDefault(StripRef(buffer)).File==null ||
                    Commands(s).Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is not [var k,var v] ||
                        !(k.ToLowerInvariant() is "hash" or "match_first_index" or "ib" or "drawindexed" ||
                          k.StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase) ||
                          Ci.Equals(k,"run") && Ci.Equals(v,@"CommandList\GIMI\SetTextures")))) ||
                    rows.Select(s=>s["ib"]).Distinct(Ci).Count()!=rows.Length)continue;
                var commands=Commands(rows[0]).ToList();
                commands.AddRange(rows.Skip(1).SelectMany(Commands).Where(l=>l.Split('=',2)[0].Trim().ToLowerInvariant() is not ("hash" or "match_first_index")));
                joined[rows[0]]=commands;consumed.UnionWith(rows.Skip(1));
            }
        }
        if(joined.Count>0){
            DrawIssues.Add(Locale.Text("materialPasses.ModelSectionsDrawnBySeparateIniCommandsFor"));
            return new ModManifest(this,sections.Where(s=>overrides.Contains(s.Values) && !consumed.Contains(s.Values))
                .Select(s=>(s.Name,joined.GetValueOrDefault(s.Values)??Commands(s.Values))));
        }
        var replacements=new Dictionary<Dictionary<string,string>,List<string>>();
        foreach(var c in costume.Components.Where(c=>c.Layout!=null)){
            var ib=overrides.Where(s=>Ci.Equals(s["hash"],c.Ib)).ToArray();
            if(!ib.Any(s=>s.TryGetValue("ib",out var value) && value==""))continue;
            var global=ib.Where(s=>!s.ContainsKey("match_first_index")).ToArray();
            if(global.Length!=1 || Commands(global[0]).Count!=2 || !Ci.Equals(global[0].GetValueOrDefault("handling"),"skip"))continue;
            var rows=c.First.Select(first=>ib.Where(s=>s.GetValueOrDefault("match_first_index")==first.ToString()).ToArray()).ToArray();
            if(rows.Any(s=>s.Length!=1) || ib.Length!=rows.Length+1)continue;
            var groups=new Dictionary<string,PassGroup>(Ci);
            var byRow=new Dictionary<Dictionary<string,string>,PassGroup>();
            bool Map(string key)=>Regex.IsMatch(key,@"^ps-t[0-7]$",RegexOptions.IgnoreCase)||key.StartsWith(@"Resource\GIMI\",StringComparison.OrdinalIgnoreCase);
            bool ok=true;
            foreach(var row in rows.Select(r=>r[0])){
                string own=null,buffer=null;var material=new Dictionary<string,string>(Ci);
                foreach(string line in Commands(row)){
                    var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(kv.Length!=2){ok=false;break;}
                    if(Ci.Equals(kv[0],"ib")){own??=kv[1];buffer=kv[1];}
                    if(Map(kv[0]) && Ci.Equals(buffer,own)){
                        string value=StripRef(kv[1]);if(resources.GetValueOrDefault(value).File==null ||
                            material.TryGetValue(kv[0],out var old) && !Ci.Equals(old,value)){ok=false;break;}
                        material[kv[0]]=value;
                    }
                }
                if(own==null || resources.GetValueOrDefault(own).Width is not (2 or 4) || !groups.TryAdd(own,new(own,material,[]))){ok=false;break;}
                byRow[row]=groups[own];
            }
            if(!ok)continue;
            foreach(var row in rows.Select(r=>r[0])){
                var material=new Dictionary<string,string>(Ci);
                PassGroup target=null;int[] args=new int[3];
                foreach(string line in Commands(row)){
                    var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(kv.Length!=2){ok=false;break;}
                    var key=kv[0].ToLowerInvariant();string value=kv[1];
                    if(key=="ib"){if(!groups.TryGetValue(value,out target)){ok=false;break;}continue;}
                    if(Map(key)){material[key]=StripRef(value);continue;}
                    if(key is "hash" or "match_first_index" || IsEffectSlot(key))continue;
                    if(key=="run" && (Ci.Equals(value,@"CommandList\global\ORFix\ORFix") || Ci.Equals(value,@"CommandList\global\ORFix\NNFix") ||
                        Ci.Equals(value,@"CommandList\GIMI\SetTextures")))continue;
                    var parameter=Regex.Match(key,@"^\$\\texfx\\_([123])$");
                    if(parameter.Success && int.TryParse(value,out int argument)){args[int.Parse(parameter.Groups[1].Value)-1]=argument;continue;}
                    int[] range;
                    if(key=="run" && (Ci.Equals(value,@"CommandList\TexFx\C")||Ci.Equals(value,@"CommandList\TexFx\Component"))){
                        range=args;args=new int[3];
                    }else if(key=="drawindexed"){
                        var parts=value.Split(',',StringSplitOptions.TrimEntries);
                        if(parts.Length!=3 || parts.Any(p=>!int.TryParse(p,out _))){ok=false;break;}
                        range=parts.Select(int.Parse).ToArray();
                    }else{ok=false;break;}
                    if(target==null || range[0]<=0 || range[0]%3!=0 || range[1]<0 || range[2]!=0){ok=false;break;}
                    bool foreign=target!=byRow[row];
                    if(foreign && (target.Material.Count==0 || !target.Material.Keys.ToHashSet(Ci).SetEquals(material.Keys)) ||
                        material.Any(p=>!Ci.Equals(target.Material.GetValueOrDefault(p.Key),p.Value))){ok=false;break;}
                    if(target.Ranges.Any(r=>range[1]<(long)r.First+r.Count && r.First<(long)range[1]+range[0])){ok=false;break;}
                    target.Ranges.Add((range[1],range[0]));
                }
                if(!ok || args.Any(n=>n!=0)){ok=false;break;}
            }
            if(!ok || groups.Values.Any(g=>g.Ranges.Count==0))continue;
            foreach(var (row,group) in byRow){
                var output=new List<string>{"hash = "+c.Ib,"match_first_index = "+row["match_first_index"],"ib = "+group.Buffer};
                output.AddRange(group.Material.Select(k=>k.Key+" = "+k.Value));
                output.AddRange(group.Ranges.Select(r=>$"drawindexed = {r.Count}, {r.First}, 0"));
                replacements[row]=output;
            }
        }
        if(replacements.Count==0)return null;
        DrawIssues.Add(Locale.Text("materialPasses.TrianglesFromMultiplePassesWereGroupedByMaterial"));
        return new ModManifest(this,sections.Where(s=>overrides.Contains(s.Values)).Select(s=>(s.Name,replacements.GetValueOrDefault(s.Values)??Commands(s.Values))));
    }
}
