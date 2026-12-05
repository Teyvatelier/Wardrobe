using System.Text;
using SkinSwitchNative;

// Follow the renderer's material array in submesh order. Both halves of a Unity pointer
// (external serialized file and object ID) must match before publishing a binding.
static partial class MaterialBuild {
    record Entry(int Id,string File,Location Streaming,Location Persistent,int Length,string Cab,int Nodes);
    record Pointer(string Cab,long Id);
    record Texture(Entry Entry,string Name,string Sha);
    record Material(Entry Entry,string Name,string Sha,Dictionary<string,Texture> Properties);
    record Match(Costume Costume,MaterialMap Map,Material Material,string Property,Texture Texture);
    static int I(byte[] b,int n)=>BitConverter.ToInt32(b,n);
    static string[] Externals(byte[] raw,ProbeObject[] objects) {
        using var reader=new BinaryReader(new MemoryStream(raw));
        reader.BaseStream.Position=objects.Max(o=>o.SizeField)+8;
        int scripts=reader.ReadInt32();reader.BaseStream.Position+=12L*scripts;
        int count=reader.ReadInt32();if(count<0 || count>10000)throw new InvalidDataException("Invalid external table");
        var names=new string[count+1];
        for(int i=1;i<=count;i++) {
            while(reader.ReadByte()!=0){}reader.BaseStream.Position+=20;
            int pos=(int)reader.BaseStream.Position;while(reader.ReadByte()!=0){}
            names[i]=Encoding.ASCII.GetString(raw,pos,(int)reader.BaseStream.Position-pos-1).Split('/').Last().ToLowerInvariant();
        }
        return names;
    }
    static Pointer Ref(byte[] raw,int at,string[] ext) {
        int i=I(raw,at);return i>0 && i<ext.Length?new(ext[i],BitConverter.ToInt64(raw,at+4)):null;
    }
    internal static void Run(string game,string depthPath,string legacyPath,string catalogPath,string output,bool previewFaces=false,bool transparency=false) {
        var tmp=Directory.CreateTempSubdirectory("wardrobe-material-catalog-").FullName;
        try {Build(game,depthPath,legacyPath,catalogPath,output,tmp,previewFaces,transparency);}finally{Directory.Delete(tmp,true);}
    }
    static void Build(string game,string depthPath,string legacyPath,string catalogPath,string output,string tmp,bool previewFaces,bool transparency) {
        var legacy=Files.Read<Profile>(legacyPath);var catalog=Files.Read<CharacterCatalog>(catalogPath);
        var original=legacy.Targets.Concat(catalog.Slots).ToArray();
        var byName=original.ToDictionary(s=>s.Name);
        var depths=Files.Read<Dictionary<int,Dictionary<string,int>>>(depthPath);
        bool InScope(int id,int depth)=>depths[id].Any(p=>p.Value<=depth &&
            (!p.Key.Contains('#') || transparency && p.Key.EndsWith("#remote",StringComparison.Ordinal)));
        NativeTextures.Init(tmp);
        Dictionary<int,Location> Locations(string dir)=>new NativeIndex(BlbProbe.Extract(BlbProbe.Inspect(NativeScan.Stock(game,dir+"/"+Profile.Index))),new(),false).Entries;
        var streaming=Locations("StreamingAssets");var persistent=Locations("Persistent");
        var data=Path.Combine(game,"GenshinImpact_Data");
        var blocks=Directory.EnumerateFiles(Path.Combine(data,"StreamingAssets","AssetBundles","blocks"),"*.blk",SearchOption.AllDirectories)
            .GroupBy(Path.GetFileNameWithoutExtension).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>Path.GetRelativePath(data,g.Single()).Replace('\\','/'));
        var entries=new Dictionary<int,Entry>();
        foreach(int id in depths.Keys.Where(i=>InScope(i,2)).Order()) {
            if(!streaming.TryGetValue(id,out var s) || !persistent.TryGetValue(id,out var p) ||
                (s.Block,s.Offset,s.Extent)!=(p.Block,p.Offset,p.Extent) || !blocks.TryGetValue(s.Block.ToString("D8"),out string rel))continue;
            using var stream=File.OpenRead(NativeScan.Stock(game,rel));stream.Position=s.Offset;
            var head=new byte[28];stream.ReadExactly(head);if(I(head,0)!=0x03626c42 || I(head,4) is <56 or >2000000)continue;
            var encoded=new byte[I(head,4)];stream.ReadExactly(encoded);var h=BlbWriter.Decode(head[12..],encoded);
            int n=I(h,28),length=I(h,0);if(n is not (1 or 2) || length<=0 || length>96*1024*1024 || length>stream.Length-s.Offset)continue;
            int nameField=checked(48+(int)BitConverter.ToInt64(h,40));int at=checked(nameField+(int)BitConverter.ToInt64(h,nameField));
            int end=Array.IndexOf(h,(byte)0,at);if(end<=at)continue;
            string cab=Encoding.ASCII.GetString(h,at,end-at).ToLowerInvariant();
            entries[id]=new(id,rel,s,p,length,cab,n);
        }
        var byCab=entries.Values.ToLookup(e=>e.Cab);
        string packed=Path.Combine(tmp,"entry.blk");
        (byte[] raw,string sha) Read(Entry entry,bool first=false) {
            var bytes=new byte[entry.Length];using(var s=File.OpenRead(NativeScan.Stock(game,entry.File))){s.Position=entry.Streaming.Offset;s.ReadExactly(bytes);}
            File.WriteAllBytes(packed,bytes);var b=BlbProbe.Inspect(packed);
            if(first && b.Nodes.Length==2 && b.Nodes[0].Size<=b.RawSizes[0]) {
                b.CompressedSizes=[b.CompressedSizes[0]];b.RawSizes=[b.RawSizes[0]];
            }
            return(BlbProbe.Extract(b),Files.Hash(bytes));
        }
        var renderers=new Dictionary<Pointer,List<Pointer[]>>();
        var prefabMeshes=new Dictionary<Entry,HashSet<Pointer>>();
        var hidden=new HashSet<Pointer>();
        foreach(var prefab in entries.Values.Where(e=>InScope(e.Id,0) && e.Nodes==1)) {
            var (raw,_)=Read(prefab);var objects=SerializedProbe.Objects(raw);var ext=Externals(raw,objects);
            var gameObjects=previewFaces?objects.Where(o=>o.ClassID==1).ToDictionary(o=>o.ID):null;
            foreach(var renderer in objects.Where(o=>o.ClassID==137 && o.Size>=160)) {
                int start=renderer.Offset,count=I(raw,start+80);
                if(count is <1 or >64 || 160+12*count>renderer.Size)continue;
                var mesh=Ref(raw,start+148+12*count,ext);if(mesh==null)continue;
                if(previewFaces && I(raw,start)==0 && gameObjects.TryGetValue(BitConverter.ToInt64(raw,start+4),out var go)){
                    int n=I(raw,go.Offset);
                    if(n>=0 && n<=(go.Size-12)/12){
                        int nameAt=go.Offset+8+12*n,length=I(raw,nameAt);
                        if(length>=0 && length<=go.Offset+go.Size-nameAt-7){
                            int activeAt=nameAt+4+((length+3)&~3)+2;
                            if(activeAt<go.Offset+go.Size && (raw[start+12]==0 || raw[activeAt]==0)){
                                hidden.Add(mesh);continue;
                            }
                        }
                    }
                }
                var refs=Enumerable.Range(0,count).Select(i=>Ref(raw,start+84+12*i,ext)).ToArray();
                if(transparency){
                    if(!prefabMeshes.TryGetValue(prefab,out var used))prefabMeshes[prefab]=used=[];
                    used.Add(mesh);
                }
                if(!renderers.TryGetValue(mesh,out var rows))renderers[mesh]=rows=[];rows.Add(refs);
            }
        }
        if(transparency){
            BuildTransparency(game,output,catalog,byName,entries,renderers,prefabMeshes,e=>Read(e));return;
        }
        var textures=new Dictionary<Pointer,Texture>();var materials=new Dictionary<Pointer,Material>();
        Texture ReadTexture(Pointer ptr) {
            if(ptr==null)return null;
            if(textures.TryGetValue(ptr,out var existing))return existing; textures[ptr]=null;
            var candidates=byCab[ptr.Cab].Where(e=>e.Nodes==2).ToArray();if(candidates.Length!=1)return null;
            var e=candidates[0];var (raw,sha)=Read(e,true);var objects=SerializedProbe.Objects(raw);
            var tex=objects.SingleOrDefault(o=>o.ID==ptr.Id && o.ClassID==28);
            if(tex==null || raw[17]!=0 || objects.Length!=2)return null;
            int f=tex.Offset+4+((I(raw,tex.Offset)+3)&~3);if(f+96>tex.Offset+tex.Size || I(raw,f+20)!=25 || I(raw,f+80)!=0 || I(raw,f+84)!=0)return null;
            return textures[ptr]=new(e,SerializedProbe.Name(raw,tex),sha);
        }
        Material ReadMaterial(Pointer ptr) {
            if(ptr==null)return null;
            if(materials.TryGetValue(ptr,out var existing))return existing;materials[ptr]=null;
            var candidates=byCab[ptr.Cab].Where(e=>e.Nodes==1).ToArray();if(candidates.Length!=1)return null;
            var e=candidates[0];var (raw,sha)=Read(e);var objects=SerializedProbe.Objects(raw);
            var mat=objects.SingleOrDefault(o=>o.ID==ptr.Id && o.ClassID==21);
            if(mat==null || objects.Length!=2 || raw[17]!=0)return null;
            var ext=Externals(raw,objects);var props=new Dictionary<string,Texture>();
            foreach(string prop in previewFaces?["_MainTex"]:new[]{"_MainTex","_LightMapTex","_NormalPackageMap","_BumpMap","_FaceMapTex","_FaceShadowMap","_FaceShadowTex"}) {
                byte[] key=Encoding.ASCII.GetBytes(prop);
                for(int pos=mat.Offset;pos+4+((key.Length+3)&~3)+12<=mat.Offset+mat.Size;pos+=4) {
                    if(I(raw,pos)!=key.Length || !raw.AsSpan(pos+4,key.Length).SequenceEqual(key))continue;
                    var t=ReadTexture(Ref(raw,pos+4+((key.Length+3)&~3),ext));
                    if(t!=null)props.Add(prop,t);
                }
            }
            return materials[ptr]=new(e,SerializedProbe.Name(raw,mat),sha,props);
        }
        if(previewFaces){
            var faces=new Dictionary<string,Dictionary<string,string[]>>();
            var extra=new Dictionary<string,TextureSource>();
            foreach(string slot in catalog.Costumes.SelectMany(c=>c.Components.Select(m=>m.MeshSlot))
                    .Concat(catalog.Bodies.Select(b=>b.Slot)).Where(s=>s!=null).Distinct().Order()){
                if(!entries.TryGetValue(byName[slot].Streaming[1],out var entry))continue;
                var (raw,_)=Read(entry);
                foreach(var obj in SerializedProbe.Objects(raw).Where(o=>o.ClassID==43)){
                    string name=SerializedProbe.Name(raw,obj);
                    if(!FacePreview.IsPart(name))continue;
                    var key=new Pointer(entry.Cab,obj.ID);
                    if(!renderers.TryGetValue(key,out var rows)){
                        if(hidden.Contains(key)){
                            if(!faces.TryGetValue(slot,out var inactive))faces[slot]=inactive=new();
                            inactive.Add(name,[]);
                        }
                        continue;
                    }
                    if(rows.Any(r=>!r.SequenceEqual(rows[0])))continue;
                    var names=rows[0].Select(ptr=>{
                        var mat=ReadMaterial(ptr);
                        if(mat==null || !mat.Properties.TryGetValue("_MainTex",out var tex))return null;
                        var bound=Profile.Current.Targets.FirstOrDefault(s=>s.Binding?.Property=="_MainTex" &&
                            s.Binding.Material==mat.Name && s.Binding.Template==tex.Name && s.Streaming[1]==mat.Entry.Id);
                        if(bound!=null)return bound.Name;
                        if(!Profile.ByName.ContainsKey(tex.Name) && !Profile.Current.MaterialTemplates.ContainsKey(tex.Name)){
                            var source=new TextureSource(tex.Entry.File,tex.Entry.Streaming.Offset,tex.Entry.Length,tex.Sha);
                            if(extra.TryGetValue(tex.Name,out var other) && source!=other)throw new InvalidDataException(tex.Name);
                            extra[tex.Name]=source;
                        }
                        return tex.Name;
                    }).ToArray();
                    if(names.All(s=>s==null))continue;
                    if(!faces.TryGetValue(slot,out var parts))faces[slot]=parts=new();
                    parts.Add(name,names);
                }
            }
            Files.Save(output,new FacePreview(faces,extra));
            Console.WriteLine($"Found facial materials for {faces.Count} mesh bundles, {extra.Count} additional textures.");
            return;
        }
        // Some outfits have an owned stock body but no external exporter reference.
        // Reconstruct the draw identifiers from validated streams in that same bundle.
        var derived=new List<Costume>();
        var recovered=new Dictionary<Component,Component>();
        foreach(var outfit in catalog.Costumes){
            var missing=outfit.Components.Where(c=>c.Layout==null && c.Position.Length>0 && c.Ib.Length>0).ToArray();
            if(missing.Length==0)continue;
            var hits=missing.ToDictionary(c=>c,c=>new List<Component>());
            foreach(var owner in outfit.Components.Select(c=>c.MeshSlot).OfType<string>().Distinct()){
                var slot=byName[owner];
                if(!entries.TryGetValue(slot.Streaming[1],out var entry))continue;
                var (raw,sha)=Read(entry);
                if(sha!=slot.Sha)continue;
                foreach(var obj in SerializedProbe.Objects(raw).Where(o=>o.ClassID==43)){
                    var name=SerializedProbe.Name(raw,obj);
                    if(name.Contains("LOD",StringComparison.OrdinalIgnoreCase))continue;
                    var bytes=raw.AsSpan(obj.Offset,obj.Size).ToArray();
                    if(NativeScan.Layout(bytes,obj.ID,name) is not {} parsed)continue;
                    int groups=(I(bytes,0)+7)&~3;
                    if(bytes.AsSpan(groups+4+48*parsed.counts.Length,16).IndexOfAnyExcept((byte)0)>=0)continue;
                    int ib=parsed.mesh.IndexField,len=I(bytes,ib),weight=(ib+len+7)&~3,n=I(bytes,weight);
                    int pos=weight+4+n*32+48,uv=pos+((n*40+15)&~15);
                    bool Matches(string hash,int at,int length,uint flags)=>uint.TryParse(hash,System.Globalization.NumberStyles.HexNumber,null,out uint value) &&
                        AuxiliaryMeshes.Fingerprint(bytes.AsSpan(at,length),flags)==value;
                    foreach(var c in missing.Where(c=>c.First.SequenceEqual(parsed.counts.Select((_,i)=>parsed.counts.Take(i).Sum())) &&
                        Matches(c.Ib,ib+4,len,0x8a) && Matches(c.Position,pos,n*40,1) && Matches(c.Blend,weight+4,n*32,1) && Matches(c.Texcoord,uv,n*parsed.mesh.UvStride,1)))
                        hits[c].Add(c with {Layout=parsed.mesh,MeshSlot=slot.Name});
                }
            }
            foreach(var (originalPart,parts) in hits.Where(p=>p.Value.Count==1))recovered[originalPart]=parts[0];
        }
        if(recovered.Count>0)catalog=catalog with {Costumes=catalog.Costumes.Select(c=>c with {
            Components=c.Components.Select(p=>recovered.GetValueOrDefault(p,p)).ToArray()}).ToArray()};
        foreach(var body in catalog.Bodies??[]){
            if(catalog.Costumes.Any(c=>c.Id==body.Prefix))continue;
            var slot=byName[body.Slot];
            if(!entries.TryGetValue(slot.Streaming[1],out var entry))continue;
            var (raw,sha)=Read(entry);
            if(sha!=slot.Sha)continue;
            var components=new List<Component>();
            foreach(var obj in SerializedProbe.Objects(raw).Where(o=>o.ClassID==43)){
                var pointer=new Pointer(entry.Cab,obj.ID);
                if(!renderers.TryGetValue(pointer,out var rows) || rows.Any(r=>!r.SequenceEqual(rows[0])))continue;
                string name=SerializedProbe.Name(raw,obj);
                if(name.Contains("LOD",StringComparison.OrdinalIgnoreCase))continue;
                var bytes=raw.AsSpan(obj.Offset,obj.Size).ToArray();
                var parsed=NativeScan.Layout(bytes,obj.ID,name);
                int groupAt=(I(bytes,0)+7)&~3,count=I(bytes,groupAt);
                if(count<1 || count>26 || count!=rows[0].Length)continue;
                string[] groups=Enumerable.Range(0,count).Select(i=>((char)('A'+i)).ToString()).ToArray();
                var maps=new List<MaterialMap>();
                for(int i=0;i<count;i++){
                    var material=ReadMaterial(rows[0][i]);if(material==null)continue;
                    foreach(var (kind,props) in new (string,string[])[]{("Diffuse",["_MainTex"]),("LightMap",["_LightMapTex"]),("NormalMap",["_NormalPackageMap","_BumpMap"])}){
                        var available=props.Where(material.Properties.ContainsKey).ToArray();
                        if(available.Length!=1)continue;
                        var tex=material.Properties[available[0]];
                        var stock=original.FirstOrDefault(s=>s.Character==slot.Character && s.Streaming[1]==tex.Entry.Id && s.Binding==null);
                        maps.Add(new(groups[i],kind,"",body.Prefix+name+groups[i]+kind,stock?.Name));
                    }
                }
                if(parsed==null || bytes.AsSpan(groupAt+4+48*count,16).IndexOfAnyExcept((byte)0)>=0){
                    if(name=="Face" && maps.Count>0)components.Add(new(name,"","","","",groups,
                        Enumerable.Range(0,count).Select(i=>I(bytes,groupAt+4+48*i)/2).ToArray(),maps.ToArray()));
                    continue;
                }
                var (layout,_,_,counts)=parsed.Value;
                int ib=layout.IndexField,length=I(bytes,ib),weights=(ib+length+7)&~3,n=I(bytes,weights);
                int pos=weights+4+n*32+48,uv=pos+((n*40+15)&~15);
                string Hash(int at,int size,uint bind)=>AuxiliaryMeshes.Fingerprint(bytes.AsSpan(at,size),bind).ToString("x8");
                components.Add(new(name,Hash(pos,n*40,1),Hash(weights+4,n*32,1),Hash(uv,n*layout.UvStride,1),Hash(ib+4,length,0x8a),
                    groups,counts.Select((_,i)=>counts.Take(i).Sum()).ToArray(),maps.ToArray(),body.Slot,layout));
            }
            if(components.Any(c=>c.Layout?.ObjectId==body.Layout.ObjectId) &&
                components.Select(c=>c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==components.Count)
                derived.Add(new(body.Prefix,slot.Character,components.ToArray()));
        }
        catalog=catalog with {Costumes=[..catalog.Costumes,..derived]};
        var matches=new List<Match>();
        // Texture-only facial components may have blend shapes and no replaceable
        // geometry. Locate their material through an owned, named renderer as well.
        var meshNames=new Dictionary<Pointer,string>();
        foreach(var costume in catalog.Costumes)foreach(var c in costume.Components) {
            var rows=new List<Pointer[]>();
            void Collect(int id,long obj){
                if(entries.TryGetValue(id,out var mesh) && renderers.TryGetValue(new(mesh.Cab,obj),out var found))rows.AddRange(found);
            }
            if(c.Layout!=null)Collect(byName[c.MeshSlot].Streaming[1],c.Layout.ObjectId);
            else if(c.Name.Length>0){
                foreach(var (ptr,refs) in renderers){
                    var matchesCab=byCab[ptr.Cab].Where(e=>e.Nodes==1 && depths[e.Id].ContainsKey(costume.Id) &&
                        depths[e.Id].Keys.All(k=>k.Split('#')[0]==costume.Id)).ToArray();
                    if(matchesCab.Length!=1)continue;
                    if(!meshNames.TryGetValue(ptr,out string label)){
                        var (raw,_)=Read(matchesCab[0]);var obj=SerializedProbe.Objects(raw).SingleOrDefault(o=>o.ID==ptr.Id && o.ClassID==43);
                        meshNames[ptr]=label=obj==null?"":SerializedProbe.Name(raw,obj);
                    }
                    if(label.Equals(c.Name,StringComparison.OrdinalIgnoreCase))rows.AddRange(refs);
                }
            }
            var layouts=rows.Where(r=>r.Length==c.Groups.Length).ToArray();if(layouts.Length==0 || rows.Any(r=>!r.SequenceEqual(layouts[0])))continue;
            for(int i=0;i<c.Groups.Length;i++) {
                var mat=ReadMaterial(layouts[0][i]);if(mat==null)continue;
                var groupMaps=c.Materials.Where(m=>m.Group==c.Groups[i]).ToList();
                if(c.Name.Equals("Face",StringComparison.OrdinalIgnoreCase) && !groupMaps.Any(m=>m.Kind=="LightMap") &&
                    groupMaps.SingleOrDefault(m=>m.Kind=="Diffuse") is {} diffuse && diffuse.Stem.EndsWith("Diffuse",StringComparison.OrdinalIgnoreCase)){
                    // A texture override anchored on the diffuse hash can bind a
                    // second named channel even when the export contains no hash for it.
                    groupMaps.Add(new(diffuse.Group,"LightMap","",diffuse.Stem[..^7]+"LightMap"));
                }
                foreach(var m in groupMaps) {
                    string[] properties=m.Kind.ToLowerInvariant() switch {"diffuse"=>["_MainTex"],"lightmap"=>["_LightMapTex"],"normalmap"=>["_NormalPackageMap","_BumpMap"],
                        "shadow"=>["_FaceMapTex","_FaceShadowMap","_FaceShadowTex"],_=>[]};
                    if(c.Name.Equals("Face",StringComparison.OrdinalIgnoreCase) && m.Kind.ToLowerInvariant() is "lightmap" or "shadow"){
                        // Face shaders can put a common shadow atlas in _LightMapTex
                        // and the per-character light map in _FaceMapTex.
                        string[] faceProps=["_LightMapTex","_FaceMapTex","_FaceShadowMap","_FaceShadowTex"];
                        properties=faceProps.Where(p=>mat.Properties.TryGetValue(p,out var t) &&
                            (t.Name.EndsWith("_"+m.Kind,StringComparison.OrdinalIgnoreCase) ||
                             t.Name.EndsWith("Face"+m.Kind,StringComparison.OrdinalIgnoreCase))).ToArray();
                    }
                    var props=properties.Where(mat.Properties.ContainsKey).ToArray();
                    if(m.Slot!=null)props=props.Where(p=>mat.Properties[p].Entry.Id==byName[m.Slot].Streaming[1]).ToArray();
                    if(props.Length!=1)continue;
                    string property=props[0];matches.Add(new(costume,m,mat,property,mat.Properties[property]));
                }
            }
        }
        var routes=new Dictionary<string,string>();var slots=new Dictionary<(int,string),Slot>();
        var textureHashes=new Dictionary<(string Costume,string Stem),string>();
        var templates=new Dictionary<string,TextureSource>();var files=new Dictionary<string,string>();
        var allFiles=legacy.Files.Concat(catalog.Files).ToLookup(p=>p.Key,p=>p.Value);
        void Archive(string rel){if(!allFiles.Contains(rel) && !files.ContainsKey(rel))files[rel]=Files.Hash(NativeScan.Stock(game,rel));}
        foreach(var group in matches.GroupBy(m=>m.Texture.Entry.Id)) {
            // Standalone texture overrides identify the original texture independently
            // of the replacement DDS and the author's resource labels.
            if(group.Any(m=>string.IsNullOrEmpty(m.Map.Hash))){
                var t=group.First().Texture;
                var (raw,sha)=Read(t.Entry);
                var bundle=BlbProbe.Inspect(packed);
                var obj=SerializedProbe.Objects(raw).Single(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==t.Name);
                var hash=sha==t.Sha?TextureHash(raw,obj,bundle):null;
                if(hash!=null && group.Where(m=>!string.IsNullOrEmpty(m.Map.Hash)).All(m=>StringComparer.OrdinalIgnoreCase.Equals(m.Map.Hash,hash)))
                    foreach(var m in group.Where(m=>string.IsNullOrEmpty(m.Map.Hash)))textureHashes[(m.Costume.Id,m.Map.Stem)]=hash;
            }
            bool shared=group.Select(m=>(m.Material.Entry.Id,m.Property)).Distinct().Count()>1;
            foreach(var m in group) {
                string key=m.Costume.Id+"/"+m.Map.Stem;
                var e=m.Material.Entry;var t=m.Texture;var binding=new MaterialBinding(m.Material.Name,t.Name,m.Property);
                var stock=original.FirstOrDefault(s=>s.Streaming[1]==t.Entry.Id && s.Binding==null && s.Character==m.Costume.Character);
                var prior=original.FirstOrDefault(s=>s.Streaming[1]==e.Id && s.Binding==binding && s.Character==m.Costume.Character);
                if(!shared && prior==null && stock!=null){routes[key]=stock.Name;continue;}
                if(prior!=null){routes[key]=prior.Name;continue;}
                if(slots.TryGetValue((e.Id,m.Property),out var slot) && slot.Character!=m.Costume.Character)continue;
                if(slot==null) {
                    string name=m.Material.Name+"_Tex_"+m.Map.Kind+"_"+e.Id;
                    slot=new(name,m.Costume.Character,[],e.File,e.Streaming.Offset,e.Length,e.Streaming.Extent,m.Material.Sha,
                        [e.Streaming.Field,e.Id],[e.Persistent.Field,e.Id],binding);
                }
                if(!slot.Aliases.Contains(m.Map.Stem))slot=slot with {Aliases=[..slot.Aliases,m.Map.Stem]};
                slots[(e.Id,m.Property)]=slot;routes[key]=slot.Name;Archive(e.File);Archive(t.Entry.File);
                if(!legacy.MaterialTemplates.ContainsKey(t.Name) && !byName.ContainsKey(t.Name)) {
                    var source=new TextureSource(t.Entry.File,t.Entry.Streaming.Offset,t.Entry.Length,t.Sha);
                    if(templates.TryGetValue(t.Name,out var other) && other!=source)throw new InvalidDataException("Ambiguous template: "+t.Name);
                    templates[t.Name]=source;
                }
            }
        }
        Files.Save(output,new MaterialCatalog(routes,slots.Values.ToArray(),templates,files));
        if(textureHashes.Count>0)catalog=catalog with {Costumes=catalog.Costumes.Select(c=>c with {
            Components=c.Components.Select(part=>part with {Materials=part.Materials.Select(m=>
                textureHashes.TryGetValue((c.Id,m.Stem),out var h)?m with {Hash=h}:m).ToArray()}).ToArray()
        }).ToArray()};
        if(derived.Count>0 || recovered.Count>0 || textureHashes.Count>0)Files.Save(catalogPath,catalog);
        Console.WriteLine($"{renderers.Count} renderer/mesh links; {matches.Count} verified material properties, {routes.Count} routes across {routes.Keys.Select(k=>k.Split('/')[0]).Distinct().Count()} outfits; {slots.Count} new private texture slots.");
    }

    // Stock streamed 2D BC7, default D3D11 usage and shader-resource binding.
    // The game hashes the top mip followed by the native texture descriptor.
    static string TextureHash(byte[] raw,ProbeObject obj,ProbeBundle bundle){
        if(bundle.Nodes.Length!=2 || bundle.Nodes[1].Path!=bundle.Nodes[0].Path+".resS")return null;
        var pixels=bundle.Nodes[1];
        int f=obj.Offset+4+((I(raw,obj.Offset)+3)&~3);
        int Field(int n)=>I(raw,f+n);
        if(f+92>obj.Offset+obj.Size || Field(20)!=25 || Field(36)!=1 || Field(40)!=2 ||
            Field(72) is not (0 or 1) || Field(80)!=0 || Field(84)!=0 || Field(88)!=pixels.Size || Field(16)!=pixels.Size)return null;
        int w=Field(8),h=Field(12),mips=Field(24);
        if(w is <4 or >8192 || h is <4 or >8192 || w%4!=0 || h%4!=0 ||
            mips<1 || mips>1+System.Numerics.BitOperations.Log2((uint)Math.Max(w,h)) ||
            TextureMipChain.Bc7Size(w,h,mips)!=pixels.Size)return null;
        uint format=Field(72)==1?99u:98u;
        return AuxiliaryMeshes.ResourceFingerprint(raw.AsSpan(pixels.Offset,w*h),
            [(uint)w,(uint)h,(uint)mips,1,format,1,0,0,8,0,0]).ToString("x8");
    }
}
