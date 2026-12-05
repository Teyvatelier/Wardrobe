using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using SkinSwitchNative;

record MeshRef(string Indices,string Vertex,int[] Counts,string Positions=null);
record Reference(Costume Costume,Dictionary<string,string> Pixels,Dictionary<string,MeshRef> Models);

static class CatalogBuild {
    static string[] Strings(JsonElement e)=>e.EnumerateArray().Select(v=>v.GetString()).ToArray();
    internal static Reference ReadReference(string root,string json) {
        var dir=Path.GetDirectoryName(json);var name=Path.GetFileName(dir);
        var character=Path.GetRelativePath(root,dir).Split(Path.DirectorySeparatorChar)[0];
        var pixels=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in Directory.GetFiles(dir,"*.dds")) {
            using var file=File.OpenRead(path);if(file.Length<148)continue;
            var hdr=new byte[148];file.ReadExactly(hdr);
            if(!hdr.AsSpan(84,4).SequenceEqual("DX10"u8) || BitConverter.ToInt32(hdr,128) is not (98 or 99))continue;
            int w=BitConverter.ToInt32(hdr,16),h=BitConverter.ToInt32(hdr,12);
            if(w<=0||h<=0||w>8192||h>8192)continue;
            int size=((w+3)/4)*((h+3)/4)*16;if(file.Length-148<size)continue;
            var mip=new byte[size];file.ReadExactly(mip);pixels[Path.GetFileNameWithoutExtension(path)]=Files.Hash(mip);
        }
        using var doc=JsonDocument.Parse(File.ReadAllBytes(json));
        var components=new List<Component>();var models=new Dictionary<string,MeshRef>();
        foreach(var c in doc.RootElement.EnumerateArray()) {
            string Field(string key)=>c.TryGetProperty(key,out var v)?v.GetString()??"":"";
            var part=Field("component_name");var groups=Strings(c.GetProperty("object_classifications"));
            string groupPrefix=name+part;
            if(groups.Length>0 && Directory.GetFiles(dir,groupPrefix+groups[0]+"-vb0=*.txt").Length==0) {
                var alternatives=Directory.GetFiles(dir,"*"+groups[0]+"-vb0=*.txt");
                if(alternatives.Length==1)groupPrefix=Path.GetFileName(alternatives[0]).Split("-vb0=")[0][..^groups[0].Length];
            }
            var first=c.GetProperty("object_indexes").EnumerateArray().Select(v=>v.GetInt32()).ToArray();
            var maps=new List<MaterialMap>();int g=0;
            foreach(var material in c.GetProperty("texture_hashes").EnumerateArray()) {
                foreach(var texture in material.EnumerateArray()) {
                    var values=Strings(texture);if(values.Length<3 || !values[1].Equals(".dds",StringComparison.OrdinalIgnoreCase))continue;
                    var stem=name+part+groups[g]+values[0];
                    if(!pixels.ContainsKey(stem) && pixels.TryGetValue(groupPrefix+groups[g]+values[0],out var signature))pixels[stem]=signature;
                    maps.Add(new(groups[g],values[0],values[2],stem));
                }g++;
            }
            string ib=Field("ib"),pos=Field("position_vb");
            components.Add(new(part,pos,Field("blend_vb"),Field("texcoord_vb"),ib,groups,first,maps.ToArray()));
            if(ib.Length==0||groups.Length==0)continue;
            using var indices=new MemoryStream();using var writer=new BinaryWriter(indices);var counts=new List<int>();
            bool ok=true;
            for(int i=0;i<groups.Length;i++) {
                var txt=Path.Combine(dir,groupPrefix+groups[i]+"-ib="+ib+".txt");
                if(!File.Exists(txt)){var candidates=Directory.GetFiles(dir,groupPrefix+groups[i]+"-ib=*.txt");if(candidates.Length==1)txt=candidates[0];}
                if(!File.Exists(txt) || first[i]!=indices.Length/2){ok=false;break;}
                int start=(int)indices.Length;
                foreach(var line in File.ReadLines(txt)) {
                    if(line.Length==0 || !char.IsDigit(line[0]))continue;
                    foreach(var t in line.Split(' ',StringSplitOptions.RemoveEmptyEntries)){
                        if(!ushort.TryParse(t,out ushort v)){ok=false;break;}
                        writer.Write(v);
                    }if(!ok)break;
                }
                counts.Add(((int)indices.Length-start)/2);
                if(!ok)break;
            }
            var vb=Directory.EnumerateFiles(dir,groupPrefix+groups[0]+"-vb0=*.txt").FirstOrDefault();
            if(vb==null)continue;
            var line0=File.ReadLines(vb).Take(300).FirstOrDefault(l=>l.Contains(" POSITION:",StringComparison.Ordinal));
            if(line0==null)continue;
            var xyz=line0.Split(':')[1].Split(',').Select(x=>float.Parse(x,CultureInfo.InvariantCulture)).SelectMany(BitConverter.GetBytes).ToArray();
            string posDigest=null;
            if(!ok || indices.Length==0) {
                using var positions=new MemoryStream();
                foreach(var line in File.ReadLines(vb).Where(l=>l.Contains(" POSITION:",StringComparison.Ordinal))) {
                    foreach(var number in line.Split(':')[1].Split(','))positions.Write(BitConverter.GetBytes(float.Parse(number,CultureInfo.InvariantCulture)));
                }
                posDigest=Files.Hash(positions.ToArray());
            }
            models[part]=new(ok?Files.Hash(indices.ToArray()):null,Convert.ToHexString(xyz),counts.ToArray(),posDigest);
        }
        return new(new(name,character,components.ToArray()),pixels,models);
    }
    internal static void Build(string assetDir,string observed,string game,string legacyPath,string output) {
        var refs=File.Exists(assetDir)?Files.Read<Reference[]>(assetDir):ReadAll(assetDir);
        var entries=File.ReadLines(observed).Where(l=>l.Length>0).Select(l=>JsonSerializer.Deserialize<NativeAsset>(l)).ToArray();
        var graph=Files.Read<Dictionary<int,string[]>>(Path.Combine(Path.GetDirectoryName(observed),"owners.json"));
        var ownerNames=graph.Values.SelectMany(a=>a).Where(n=>!n.Contains('#')).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        bool Owns(NativeAsset a,string owner)=>graph[a.Id].Contains(owner,StringComparer.OrdinalIgnoreCase);
        var legacy=Files.Read<Profile>(legacyPath);var old=legacy.Targets.ToDictionary(t=>(t.File,t.Offset));
        var textures=entries.Where(a=>a.Pixels!=null &&
            a.Name.Contains("_Tex_",StringComparison.OrdinalIgnoreCase)).ToLookup(a=>a.Pixels);
        var meshes=entries.Where(a=>a.Mesh!=null).ToLookup(a=>(a.Indices,a.Vertex));
        var owners=refs.SelectMany(r=>r.Pixels.Values.Distinct().Select(sig=>(r.Costume.Id,sig))).ToLookup(t=>t.sig,t=>t.Id);
        var slots=new Dictionary<(string,int),Slot>();
        var built=new List<Costume>();
        var claimed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nativeBodies=new List<NativeBody>();
        void AddBody(string owner,string character,string prefix){
            var candidates=entries.Where(a=>a.Mesh?.Name=="Body" && Owns(a,owner) &&
                graph[a.Id].All(n=>n.Split('#')[0].Equals(owner,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(candidates.Length!=1)return;
            var a=candidates[0];var key=(a.File,a.Streaming.Offset);
            if(!old.TryGetValue(key,out var slot) && !slots.TryGetValue(key,out slot)) {
                slot=new(character+"_Mesh_"+a.Id,character,[],a.File,a.Streaming.Offset,a.Length,a.Streaming.Extent,a.Sha,
                    [a.Streaming.Field,a.Id],[a.Persistent.Field,a.Id]);
                if(slots.Values.Any(s=>s.Name==slot.Name))return;
                slots[key]=slot;
            }
            if(slot.Character==character)nativeBodies.Add(new(prefix,slot.Name,a.Mesh,a.Counts.Select((_,i)=>a.Counts.Take(i).Sum()).ToArray()));
        }
        void AddStockTextures(string owner,string character,string prefix) {
            if(owner==null)return;
            string marker="_"+owner+"_Tex_";
            var owned=entries.Where(a=>a.Pixels!=null && Owns(a,owner) && a.Name.Contains(marker,StringComparison.OrdinalIgnoreCase));
            foreach(var group in owned.GroupBy(a=>a.Name,StringComparer.OrdinalIgnoreCase)) {
                if(group.Count()!=1)continue;
                var a=group.First();var key=(a.File,a.Streaming.Offset);if(old.ContainsKey(key))continue;
                var suffix=a.Name[(a.Name.IndexOf(marker,StringComparison.OrdinalIgnoreCase)+marker.Length)..].Replace("_","");
                string alias=prefix+suffix;
                if(slots.TryGetValue(key,out var existing)){
                    if(existing.Character==character && !existing.Aliases.Contains(alias,StringComparer.OrdinalIgnoreCase))
                        slots[key]=existing with {Aliases=[..existing.Aliases,alias]};
                } else if(!slots.Values.Any(s=>s.Name==a.Name) && !legacy.Targets.Any(s=>s.Name==a.Name))
                    slots.Add(key,new(a.Name,character,[alias],a.File,a.Streaming.Offset,a.Length,a.Streaming.Extent,a.Sha,
                        [a.Streaming.Field,a.Id],[a.Persistent.Field,a.Id]));
            }
        }
        static string Prefix(string s){int i=s.IndexOf("_Tex_",StringComparison.OrdinalIgnoreCase);return i>=0?s[..i]:s;}
        foreach(var r in refs) {
            string character=r.Costume.Character;
            string desired=r.Costume.Id switch {
                "Jean"=>"Qin","JeanCN"=>"QinCostumeWic","Amber"=>"Ambor","AmberCN"=>"AmborCostumeWic",
                "RosariaCN"=>"RosariaCostumeWic","MonaCN"=>"MonaCostumeWic","KamisatoAyaka"=>"Ayaka",
                "TravelerGirl"=>"PlayerGirl","TravelerBoy"=>"PlayerBoy","XilonenCoat" or "XilonenSkates"=>"Xilonen",_=>r.Costume.Id};
            var owner=ownerNames.FirstOrDefault(n=>n.Equals(desired,StringComparison.OrdinalIgnoreCase) ||
                n.Replace("Costume","").Equals(desired,StringComparison.OrdinalIgnoreCase));
            if(owner==null){
                var votes=r.Pixels.Values.Distinct().SelectMany(sig=>textures[sig].SelectMany(a=>graph[a.Id]).Where(n=>!n.Contains('#')).Distinct())
                    .GroupBy(n=>n).OrderByDescending(g=>g.Count()).ToArray();
                if(votes.Length>0 && (votes.Length==1||votes[0].Count()>votes[1].Count()))owner=votes[0].Key;
            }
            NativeAsset[] Local(IEnumerable<NativeAsset> candidates)=>owner==null?candidates.ToArray():candidates.Where(a=>Owns(a,owner)).ToArray();
            var prefixes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var sig in r.Pixels.Values.Distinct()) {
                var hits=textures[sig].ToArray();if(hits.Length==1 && owners[sig].Distinct().Count()==1)prefixes.Add(Prefix(hits[0].Name));
            }
            string Bind(NativeAsset a,string alias) {
                var key=(a.File,a.Streaming.Offset);bool isMesh=a.Mesh!=null;
                if(old.TryGetValue(key,out var original))return original.Character==character?original.Name:null;
                if(!slots.TryGetValue(key,out var slot)) {
                    string slotName=isMesh?character+"_Mesh_"+a.Id:a.Name;
                    if(legacy.Targets.Any(t=>t.Name==slotName) || slots.Values.Any(t=>t.Name==slotName))return null;
                    slot=new(slotName,character,[],a.File,a.Streaming.Offset,a.Length,a.Streaming.Extent,a.Sha,
                        [a.Streaming.Field,a.Id],[a.Persistent.Field,a.Id]);slots[key]=slot;
                }
                if(slot.Character!=character)return null;
                if(alias!=null && !slot.Aliases.Contains(alias,StringComparer.OrdinalIgnoreCase))
                    slots[key]=slot with {Aliases=[..slot.Aliases,alias]};
                return slot.Name;
            }
            var parts=new List<Component>();
            foreach(var c in r.Costume.Components) {
                var mapped=new List<MaterialMap>();
                foreach(var mat in c.Materials) {
                    string target=null;
                    if(r.Pixels.TryGetValue(mat.Stem,out var sig)) {
                        var hits=Local(textures[sig].Where(a=>mat.Kind!="NormalMap" || a.Name.Contains("Normal",StringComparison.OrdinalIgnoreCase)));
                        if(hits.Length>1 || (owner==null && owners[sig].Distinct().Count()>1))hits=hits.Where(a=>prefixes.Contains(Prefix(a.Name))).ToArray();
                        if(hits.Length==1)target=Bind(hits[0],mat.Stem);
                    }
                    mapped.Add(mat with {Slot=target});
                }
                string slot=null;MeshLayout layout=null;
                if(r.Models.TryGetValue(c.Name,out var mesh)) {
                    var hits=mesh.Indices!=null?Local(meshes[(mesh.Indices,mesh.Vertex)].Where(a=>a.Counts.SequenceEqual(mesh.Counts))):
                        Local(entries.Where(a=>a.Mesh!=null && a.Vertex==mesh.Vertex && a.Counts.Length==c.First.Length &&
                            a.Counts.Select((_,i)=>a.Counts.Take(i).Sum()).SequenceEqual(c.First)))
                        .Where(a=>FullPositions(a,game)==mesh.Positions).ToArray();
                    if(hits.Length==1){slot=Bind(hits[0],null);if(slot!=null)layout=hits[0].Mesh;}
                }
                parts.Add(c with {Materials=mapped.ToArray(),MeshSlot=slot,Layout=layout});
            }
            built.Add(r.Costume with {Components=parts.ToArray()});
            if(owner!=null && r.Costume.Id==character){
                claimed.Add(owner);AddStockTextures(owner,character,r.Costume.Id);
                if(!parts.Any(p=>p.Layout?.Name=="Body"))AddBody(owner,character,r.Costume.Id);
            }
        }
        // Newer playable avatars and official outfits can receive named or manually assigned DDS
        // even when the external reference set lacks their original draw-buffer definitions.
        foreach(string owner in ownerNames.Where(n=>!claimed.Contains(n))){AddStockTextures(owner,owner,owner);AddBody(owner,owner,owner);}
        var files=new Dictionary<string,string>();
        foreach(var path in slots.Values.Select(s=>s.File).Distinct())files[path]=Files.Hash(NativeScan.Stock(game,path));
        var result=new CharacterCatalog(built.ToArray(),slots.Values.ToArray(),files,nativeBodies.ToArray());
        Files.Save(output,result);
        Console.WriteLine($"{built.Count} profiles, {built.Count(c=>c.Components.Any(p=>p.Layout!=null))} with matched meshes, {built.Count(c=>c.Components.Any(p=>p.Materials.Any(m=>m.Slot!=null)))} with matched textures, {slots.Count} new slots in {files.Count} archives.");
        if(Path.GetFileName(output).Equals("characters.json",StringComparison.OrdinalIgnoreCase))
            MaterialBuild.Run(game,Path.Combine(Path.GetDirectoryName(observed),"depths.json"),legacyPath,output,Path.Combine(Path.GetDirectoryName(output),"materials.json"));
    }
    internal static Reference[] ReadAll(string root)=>Directory.GetFiles(root,"hash.json",SearchOption.AllDirectories).Order().Select(p=>ReadReference(root,p)).ToArray();
    static string FullPositions(NativeAsset a,string game) {
        string temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".blk");
        try {
            NativeTextures.Init(Path.GetDirectoryName(temp));using(var s=File.OpenRead(NativeScan.Stock(game,a.File))){
                s.Position=a.Streaming.Offset;var bytes=new byte[a.Length];s.ReadExactly(bytes);File.WriteAllBytes(temp,bytes);}
            var raw=BlbProbe.Extract(BlbProbe.Inspect(temp));var o=SerializedProbe.Objects(raw).Single(x=>x.ID==a.Mesh.ObjectId);
            int ib=o.Offset+a.Mesh.IndexField,weight=(ib+7+BitConverter.ToInt32(raw,ib))&~3,n=BitConverter.ToInt32(raw,weight);
            int vertices=weight+4+n*32+48;var packed=new byte[n*12];
            for(int i=0;i<n;i++)raw.AsSpan(vertices+i*40,12).CopyTo(packed.AsSpan(i*12,12));
            return Files.Hash(packed);
        } finally{File.Delete(temp);}
    }
}
