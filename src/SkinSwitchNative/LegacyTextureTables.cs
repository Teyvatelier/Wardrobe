namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // Old exporters sometimes label the two pixel inputs NormalMap/Diffuse even
    // though the game's material uses Diffuse/LightMap. Require evidence from
    // the original draw, both declarations and the files beside each one.
    void RecoverLegacyTextureTables(ILookup<string,ImportFile> files,Dictionary<string,string> declarations){
        if(missingResources.Count==0)return;
        var components=CharacterCatalog.Current.Costumes.SelectMany(c=>c.Components).ToArray();
        var lists=sections.Where(s=>s.Name.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase)).ToLookup(s=>s.Name,s=>s.Values,Ci);
        var callers=sections.SelectMany(s=>lines[s.Values].Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
            .Where(kv=>kv.Length==2 && Ci.Equals(kv[0],"run")).Select(kv=>(Target:kv[1],Caller:s.Values))).ToLookup(p=>p.Target,p=>p.Caller,Ci);
        var candidates=new Dictionary<string,HashSet<ImportFile>>(Ci);
        var validated=new HashSet<(Dictionary<string,string>,int)>();
        var pairs=new List<(string First,string Second)>();
        ImportFile Neighbor(string resource,string oldStem,string newStem){
            if(!declarations.TryGetValue(resource,out string path) || !Ci.Equals(Path.GetFileNameWithoutExtension(path),oldStem))return null;
            var matches=files[Path.Combine(Path.GetDirectoryName(path)??"",newStem+Path.GetExtension(path))].ToArray();
            return matches.Length==1?matches[0]:null;
        }
        void Propose(string resource,ImportFile file,Dictionary<string,string> section,int index){
            if(!candidates.TryGetValue(resource,out var set))candidates[resource]=set=[];
            set.Add(file);validated.Add((section,index));
        }
        foreach(var root in overrides){
            string hash=root["hash"];
            bool grouped=root.TryGetValue("match_first_index",out var offset);
            var maps=grouped?components.Where(c=>Ci.Equals(c.Ib,hash))
                .SelectMany(c=>c.Groups.Where((_,i)=>c.First[i].ToString()==offset).Select(g=>c.Materials.Where(m=>m.Group==g).ToArray())).ToArray()
                :components.SelectMany(c=>c.Materials).Where(m=>Ci.Equals(m.Hash,hash)).Select(m=>new[]{m}).ToArray();
            if(maps.Length==0 || maps.Any(ms=>!ms.Select(m=>m.Stem).SequenceEqual(maps[0].Select(m=>m.Stem),Ci)))continue;
            var native=maps[0];
            if(native.Length==0 || native[0].Kind!="Diffuse" || grouped && (native.Length!=2 || native[1].Kind!="LightMap"))continue;
            var pending=new Stack<Dictionary<string,string>>();pending.Push(root);
            var visited=new HashSet<Dictionary<string,string>>();
            while(pending.TryPop(out var row)){
                if(!visited.Add(row))continue;
                var commands=lines[row];
                for(int i=0;i<commands.Count;i++){
                    var kv=commands[i].Split('=',2,StringSplitOptions.TrimEntries);
                    if(kv.Length!=2)continue;
                    if(Ci.Equals(kv[0],"run")){
                        if(lists[kv[1]].ToArray() is [var next] && callers[kv[1]].All(c=>c==row))pending.Push(next);
                        continue;
                    }
                    if(!Ci.Equals(kv[0],"ps-t0") && (grouped || !Ci.Equals(kv[0],"this")))continue;
                    string first=StripRef(kv[1]),stem=native[0].Stem;
                    if(!missingResources.ContainsKey(first) || !stem.EndsWith("Diffuse",StringComparison.OrdinalIgnoreCase))continue;
                    var color=Neighbor(first,stem[..^7]+"NormalMap",stem);
                    if(color==null)continue;
                    if(grouped){
                        if(i+1>=commands.Count)continue;
                        var second=commands[i+1].Split('=',2,StringSplitOptions.TrimEntries);
                        if(second.Length!=2 || !Ci.Equals(second[0],"ps-t1"))continue;
                        string name=StripRef(second[1]);
                        var light=Neighbor(name,stem,native[1].Stem);
                        if(light==null || resources.GetValueOrDefault(name).File==null)continue;
                        Propose(name,light,row,i+1);pairs.Add((first,name));
                    }
                    Propose(first,color,row,i);
                }
            }
        }
        var safe=candidates.Where(p=>p.Value.Count==1).Select(p=>p.Key).ToHashSet(Ci);
        foreach(var (_,row) in sections)
            for(int i=0;i<lines[row].Count;i++){
                var kv=lines[row][i].Split('=',2,StringSplitOptions.TrimEntries);
                if(kv.Length==2 && !validated.Contains((row,i)))safe.Remove(StripRef(kv[1]));
            }
        bool changed;
        do{
            changed=false;
            foreach(var (first,second) in pairs)if(safe.Contains(first)!=safe.Contains(second)){
                changed|=safe.Remove(first);changed|=safe.Remove(second);
            }
        }while(changed);
        foreach(string name in safe){
            resources[name]=(candidates[name].Single(),0);
            if(missingResources.Remove(name,out string issue) && !missingResources.ContainsValue(issue))FileIssues.RemoveAll(s=>s==issue);
        }
    }
}
