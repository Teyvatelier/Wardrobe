using SkinSwitchNative;

static class CatalogAudit {
    static int CheckMaterialImports() {
        int count=0;
        foreach(var costume in CharacterCatalog.Current.Costumes) {
            var ini=new System.Text.StringBuilder();var resources=new Dictionary<string,ImportFile>();
            var expected=new HashSet<(string,string)>();int section=0;
            foreach(var c in costume.Components.Where(c=>c.Ib.Length!=0))
                for(int i=0;i<c.Groups.Length;i++) {
                    ini.AppendLine($"[TextureOverride{section++}]\nhash={c.Ib}\nmatch_first_index={c.First[i]}");
                    foreach(var m in c.Materials.Where(m=>m.Group==c.Groups[i])) {
                        if(!Profile.Materials.Routes.TryGetValue(costume.Id+"/"+m.Stem,out var slot))continue;
                        if(!resources.TryGetValue(slot,out var f)){f=new("file"+resources.Count+".dds",()=>new MemoryStream([42]));resources[slot]=f;}
                        ini.AppendLine($@"Resource\GIMI\{m.Kind} = ref Resource{Path.GetFileNameWithoutExtension(f.Name)}");
                        expected.Add((f.Name,slot));count++;
                    }
                }
            foreach(var f in resources.Values)ini.AppendLine($"[Resource{Path.GetFileNameWithoutExtension(f.Name)}]\nfilename={f.Name}");
            var bytes=System.Text.Encoding.UTF8.GetBytes(ini.ToString());
            var manifest=new ModManifest(new("audit.ini",()=>new MemoryStream(bytes)),resources.Values.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
            var found=new HashSet<(string,string)>();
            manifest.Bind(costume,(f,s)=>found.Add((f.Name,s.Name)),(_,_)=>{},_=>{},(_,_)=>{});
            if(!expected.IsSubsetOf(found))throw new InvalidDataException("Lost a material group in a renamed manifest: "+costume.Id);
        }
        return count;
    }
    internal static void Materials(string game) {
        var temp=Directory.CreateTempSubdirectory("wardrobe-material-audit-").FullName;
        try {
            NativeTextures.Init(temp);var profile=Profile.Current;int routed=CheckMaterialImports();
            var indexes=new[]{false,true}.ToDictionary(p=>p,p=>BlbProbe.Extract(BlbProbe.Inspect(NativeScan.Stock(game,(p?"Persistent/":"StreamingAssets/")+Profile.Index))));
            foreach(var (rel,sha) in profile.Files)if(Files.Hash(NativeScan.Stock(game,rel))!=sha)throw new InvalidDataException("Stock archive differs: "+rel);
            var hosts=profile.Targets.Where(s=>s.Binding!=null).GroupBy(s=>(s.File,s.Offset));int total=0,merged=0;
            var failures=new List<string>();
            foreach(var group in hosts)try {
                var slots=group.ToArray();var fixture=new byte[148+16];
                void Set(int f,int n)=>BitConverter.TryWriteBytes(fixture.AsSpan(f),n);
                "DDS "u8.CopyTo(fixture);"DX10"u8.CopyTo(fixture.AsSpan(84));Set(4,124);Set(12,4);Set(16,4);Set(28,1);Set(128,98);Set(132,3);Set(140,1);
                var choices=slots.Select((s,i)=>{var bytes=(byte[])fixture.Clone();bytes[148]=(byte)(i+1);return new Choice(s.Name,s,()=>new MemoryStream(bytes,false));}).ToArray();
                foreach(var s in slots)foreach(var (persistent,index) in indexes){
                    var field=persistent?s.Persistent:s.Streaming;
                    if(BitConverter.ToInt32(index,field[0])!=field[1] || BitConverter.ToInt32(index,field[0]+4)!=s.Offset || BitConverter.ToInt32(index,field[0]+8)!=s.Extent)
                        throw new InvalidDataException("Catalog entry differs: "+s.Name);
                }
                string output=Path.Combine(temp,"verified.blk");
                NativeMaterialTexture.Convert(choices,game,temp,output);
                var b=BlbProbe.Inspect(output);var raw=BlbProbe.Extract(b);var objects=SerializedProbe.Objects(raw);
                var mat=objects.Single(o=>o.ClassID==21 && (!slots[0].Binding.FormCopy || o.ID==NativeMaterialTexture.FormMaterialId));
                var preload=objects.Single(o=>o.ClassID==142);
                for(int i=0;i<slots.Length;i++) {
                    var s=slots[i];var t=objects.Single(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==s.Name);
                    int f=t.Offset+4+((BitConverter.ToInt32(raw,t.Offset)+3)&~3);
                    byte[] key=System.Text.Encoding.ASCII.GetBytes(s.Binding.Property);
                    int at=raw.AsSpan(mat.Offset,mat.Size).IndexOf(key)+mat.Offset+((key.Length+3)&~3);
                    int table=preload.Offset+4+((BitConverter.ToInt32(raw,preload.Offset)+3)&~3);
                    bool Local(int p)=>BitConverter.ToInt32(raw,p)==0 && BitConverter.ToInt64(raw,p+4)==t.ID;
                    if(!Local(at) || !Enumerable.Range(0,BitConverter.ToInt32(raw,table)).Any(n=>Local(table+4+12*n)) ||
                        BitConverter.ToInt32(raw,f+84)!=i*16 || raw[b.Nodes[1].Offset+i*16]!=i+1)throw new InvalidDataException("Incorrect packed material: "+s.Name);
                }
                total+=choices.Length;if(choices.Length>1)merged++;
            }catch(Exception ex){failures.Add(group.First().Binding.Material+" "+ex.Message);}
            Console.WriteLine($"Verified {routed} renamed manifest bindings and {total} private material properties, including {merged} multi-texture materials; {failures.Count} failures.");
            if(failures.Count>0)throw new InvalidDataException(string.Join("\n",failures));
        }finally{Directory.Delete(temp,true);}
    }
    internal static void Run(string game) {
        var temp=Directory.CreateTempSubdirectory("wardrobe-audit-").FullName;
        try {
            NativeTextures.Init(temp);
            var catalog=CharacterCatalog.Current;var profile=Profile.Current;
            int recognized=0,ambiguous=0;
            foreach(var c in catalog.Costumes){
                var hashes=c.Components.SelectMany(p=>new[]{p.Position,p.Blend,p.Texcoord,p.Ib}.Concat(p.Materials.Select(m=>m.Hash)))
                    .Where(h=>!string.IsNullOrEmpty(h)).Distinct().ToArray();
                var text=string.Join("\n",hashes.Select((h,i)=>$"[TextureOverride{i}]\nhash={h}"));
                var file=new ImportFile("fixture.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
                var matches=new ModManifest(file,Array.Empty<ImportFile>().ToLookup(f=>f.Name)).Detect();
                if(!matches.Any(v=>v.Id==c.Id))throw new InvalidDataException("Catalog recognition failed for "+c.Id);
                recognized++;if(matches.Length>1)ambiguous++;
            }
            Console.WriteLine($"Recognized {recognized} original manifests, {ambiguous} require choosing between matching profiles.");
            var models=catalog.Costumes.SelectMany(c=>c.Components.Where(p=>p.Layout!=null).Select(p=>(Slot:p.MeshSlot,Layout:p.Layout)))
                .Concat((catalog.Bodies??[]).Select(b=>(b.Slot,b.Layout))).Distinct().GroupBy(p=>p.Slot);
            var indices=new[]{false,true}.ToDictionary(p=>p,p=>BlbProbe.Extract(BlbProbe.Inspect(NativeScan.Stock(game,(p?"Persistent/":"StreamingAssets/")+Profile.Index))));
            foreach(var (rel,sha) in profile.Files)if(Files.Hash(NativeScan.Stock(game,rel))!=sha)throw new InvalidDataException("Stock archive differs: "+rel);
            foreach(var s in profile.Targets)foreach(bool p in indices.Keys) {
                var field=p?s.Persistent:s.Streaming;var index=indices[p];
                if(BitConverter.ToInt32(index,field[0])!=field[1] || BitConverter.ToInt32(index,field[0]+4)!=s.Offset ||
                    BitConverter.ToInt32(index,field[0]+8)!=s.Extent)throw new InvalidDataException("Stock locator differs: "+s.Name);
            }
            int count=0;var failures=new List<string>();
            foreach(var group in models) {
                var s=profile.Targets.Single(t=>t.Name==group.Key);
                string stock=NativeScan.Stock(game,s.File);
                try {
                    var bytes=new byte[s.Length];using(var file=File.OpenRead(stock)){file.Position=s.Offset;file.ReadExactly(bytes);}
                    var path=Path.Combine(temp,"source.blk");File.WriteAllBytes(path,bytes);var bundle=BlbProbe.Inspect(path);var raw=BlbProbe.Extract(bundle);
                    var objs=SerializedProbe.Objects(raw);
                    var parts=new List<PartFiles>();
                    foreach(var (_,layout) in group) {
                        var o=objs.Single(x=>x.ID==layout.ObjectId);var m=raw.AsSpan(o.Offset,o.Size).ToArray();
                        int ib=layout.IndexField,bones=(ib+7+BitConverter.ToInt32(m,ib))&~3,n=BitConverter.ToInt32(m,bones),pos=bones+4+n*32+48;
                        int groups=(BitConverter.ToInt32(m,0)+7)&~3,ng=BitConverter.ToInt32(m,groups);
                        var geometry=m.AsSpan(pos,n*40).ToArray();BitConverter.TryWriteBytes(geometry.AsSpan(),BitConverter.ToSingle(geometry)+0.001f);
                        ImportFile FileFrom(byte[] bytes)=>new("fixture",()=>new MemoryStream(bytes,false));
                        var triangles=new List<(ImportFile,int)>();
                        for(int i=0;i<ng;i++) {
                            int d=groups+4+i*48;triangles.Add((FileFrom(m.AsSpan(ib+4+BitConverter.ToInt32(m,d),BitConverter.ToInt32(m,d+4)*2).ToArray()),2));
                        }
                        parts.Add(new(layout,FileFrom(geometry),FileFrom(m.AsSpan(bones+4,n*32).ToArray()),
                            FileFrom(m.AsSpan(pos+((geometry.Length+15)&~15),n*layout.UvStride).ToArray()),triangles.ToArray()));
                    }
                    if(NativeGeometry.Convert(s,stock,parts,temp,Path.Combine(temp,"audit.blk"))==null)throw new Exception("Modified geometry did not convert.");
                    count+=parts.Count;
                } catch(Exception e){failures.Add(s.Name+" "+e.Message);}
            }
            Console.WriteLine($"Checked {profile.Files.Count} stock files and {profile.Targets.Length} locations in both catalogs. Converted and verified {count} meshes.");
            if(failures.Count>0)throw new Exception(string.Join("\n",failures));
        } finally {Directory.Delete(temp,true);}
    }
}
