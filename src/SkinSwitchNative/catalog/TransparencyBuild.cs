using SkinSwitchNative;
using System.Text;
static partial class MaterialBuild {
    static void BuildTransparency(string game,string output,CharacterCatalog catalog,Dictionary<string,Slot> slots,
        Dictionary<int,Entry> entries,Dictionary<Pointer,List<Pointer[]>> rows,Dictionary<Entry,HashSet<Pointer>> prefabs,
        Func<Entry,(byte[] raw,string sha)> read){
        var byCab=entries.Values.GroupBy(e=>e.Cab).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var hosts=new Dictionary<int,Slot>();var routes=new Dictionary<string,string[]>();
        var materials=new Dictionary<string,TextureSource>();var hashes=new Dictionary<string,string>();
        var owners=new Dictionary<string,HashSet<string>>();
        var uses=new Dictionary<Pointer,HashSet<(Pointer Mesh,int Group)>>();
        foreach(var (mesh,sets) in rows)
            foreach(var row in sets)
                for(int group=0;group<row.Length;group++)if(row[group] is {} ptr){
                    if(!uses.TryGetValue(ptr,out var seen))uses[ptr]=seen=[];
                    seen.Add((mesh,group));
                }
        TextureSource shader=null;long shaderId=0;
        var checkedShaders=new HashSet<Pointer>();
        foreach(var slot in slots.Values.Where(s=>s.Aliases.Length==0 && entries.ContainsKey(s.Streaming[1]))){
            var cab=entries[slot.Streaming[1]].Cab;var names=new List<string>();
            foreach(var (entry,meshes) in prefabs.Where(p=>p.Value.Any(m=>m.Cab==cab))){
                if(!hosts.TryGetValue(entry.Id,out var host)){
                    var (_,sha)=read(entry);
                    host=new("Renderer_"+entry.Id,slot.Character,[],entry.File,entry.Streaming.Offset,entry.Length,entry.Streaming.Extent,sha,
                        [entry.Streaming.Field,entry.Id],[entry.Persistent.Field,entry.Id]);
                    hosts.Add(entry.Id,host);
                    if(!hashes.ContainsKey(entry.File))hashes.Add(entry.File,Files.Hash(NativeScan.Stock(game,entry.File)));
                }
                names.Add(host.Name);
                foreach(var ptr in meshes.Where(m=>m.Cab==cab).SelectMany(m=>rows[m]).SelectMany(a=>a).Where(p=>p!=null)){
                    if(!owners.TryGetValue(ptr.Cab,out var characters))owners[ptr.Cab]=characters=[];
                    characters.Add(slot.Character);
                    if(materials.ContainsKey(ptr.Cab)||!byCab.TryGetValue(ptr.Cab,out var e))continue;
                    var (raw,sha)=read(e);var objects=SerializedProbe.Objects(raw);
                    var mat=objects.SingleOrDefault(o=>o.ClassID==21&&o.ID==ptr.Id);if(mat==null||raw[17]!=0)continue;
                    materials.Add(ptr.Cab,new(e.File,e.Streaming.Offset,e.Length,sha));
                    var sp=Ref(raw,mat.Offset+4+((I(raw,mat.Offset)+3)&~3),Externals(raw,objects));
                    if(shader!=null||sp==null||!checkedShaders.Add(sp)||!byCab.TryGetValue(sp.Cab,out var se))continue;
                    var (sr,ssha)=read(se);
                    var so=SerializedProbe.Objects(sr).SingleOrDefault(o=>o.ClassID==48&&o.ID==sp.Id);
                    byte[] name=Encoding.ASCII.GetBytes("miHoYo/Avatar/Character_Uber_Transparent");
                    int at=so==null?-1:sr.AsSpan(so.Offset,so.Size).IndexOf(name);
                    if(at>=4 && I(sr,so.Offset+at-4)==name.Length){
                        shader=new(se.File,se.Streaming.Offset,se.Length,ssha);shaderId=sp.Id;
                    }
                }
            }
            if(names.Count>0)routes[slot.Name]=names.Distinct().Order().ToArray();
        }
        if(shader==null)throw new InvalidDataException("Native transparent character shader missing.");
        TransparentPreset preset=null;int best=int.MaxValue;
        foreach(var (cab,source) in materials){
            var (raw,_)=read(byCab[cab]);var objects=SerializedProbe.Objects(raw);
            foreach(var mat in objects.Where(o=>o.ClassID==21)){
                int p=MaterialObjects.AfterString(raw,mat.Offset);
                var ptr=Ref(raw,p,Externals(raw,objects));
                if(ptr?.Id!=shaderId || !byCab.TryGetValue(ptr.Cab,out var target) || target.File!=shader.File || target.Streaming.Offset!=shader.Offset)continue;
                string keywords=Encoding.ASCII.GetString(raw,p+16,I(raw,p+12));
                var words=keywords.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(words.Length==0 || !words.Contains("BACK_FACE_ON") || words.Length>=best)continue;
                bool Float(string key,float value){
                    var name=Encoding.ASCII.GetBytes(key);
                    for(int i=p+12;i+8+MaterialObjects.Align(name.Length)<=mat.Offset+mat.Size;i+=4)
                        if(I(raw,i)==name.Length&&raw.AsSpan(i+4,name.Length).SequenceEqual(name))
                            return BitConverter.ToSingle(raw,i+4+MaterialObjects.Align(name.Length))==value;
                    return false;
                }
                if(Float("_SrcBlendMode",5) && Float("_DstBlendMode",10) && Float("_CullMode",0)){
                    best=words.Length;preset=new(source,mat.ID);
                }
            }
        }
        if(preset==null)throw new InvalidDataException("Native transparent material preset missing.");
        var targets=new Dictionary<string,Slot>();
        foreach(var (cab,source) in materials){
            if(owners[cab].Count!=1)continue;
            // A canonical material replacement reaches every renderer using it. Only publish an isolated draw.
            if(uses.Any(p=>p.Key.Cab==cab && p.Value.Count!=1))continue;
            var entry=byCab[cab];
            targets[cab]=new("SurfaceMaterial_"+entry.Id,owners[cab].Single(),[],source.File,source.Offset,source.Length,
                entry.Streaming.Extent,source.Sha,[entry.Streaming.Field,entry.Id],[entry.Persistent.Field,entry.Id]);
            if(!hashes.ContainsKey(source.File))hashes[source.File]=Files.Hash(NativeScan.Stock(game,source.File));
        }
        Files.Save(output,new TransparencyCatalog(shader,shaderId,hosts.Values.OrderBy(s=>s.Name).ToArray(),routes,materials,hashes,preset,targets));
    }
}
