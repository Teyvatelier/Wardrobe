namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    ImportFile OriginalChannel(string template){
        if(!stockChannels.TryGetValue(template,out var file)){
            var bytes=new Lazy<byte[]>(()=>NativeTextures.OriginalDds(gameRoot,template));
            stockChannels[template]=file=new(template,()=>new MemoryStream(bytes.Value,false),Sources:[]);
        }
        return file;
    }
    sealed record SurfaceMap(ImportFile File,Slot Slot,MaterialMap Map);
    static bool KeepsMaterial(string line){
        var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
        if(pair.Length!=2)return false;
        string key=pair[0].ToLowerInvariant();
        return key is "hash" or "match_first_index" or "match_priority" or "ib" or "drawindexed" ||
            key=="handling" && Ci.Equals(pair[1],"skip") ||
            key.StartsWith("ps-t") && int.TryParse(key.AsSpan(4),out int register) && register is >=64 and <128;
    }
    sealed record SurfaceTile(DrawAtlas Atlas,DrawMaterial Material);
    readonly Dictionary<ImportFile,string> digests=[];
    readonly Dictionary<ImportFile,string> generatedDigests=[];
    string Digest(ImportFile file){
        // Generated atlases close over one selection's resources. Keep them in
        // its projection only, even after the builder visits hundreds of looks.
        var cache=file.Sources==null?digests:generatedDigests;
        if(cache.TryGetValue(file,out var hash))return hash;
        var bytes=file.Bytes(90*1024*1024);
        using var stream=new MemoryStream(bytes,false);
        try{
            // DDS writers can wrap identical pixels in different headers.
            var header=NativeTextures.DdsHeader(stream);
            hash=header.ToString()+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.AsSpan((int)stream.Position)));
        }catch(IOException){hash=Files.Hash(bytes);}
        catch(InvalidDataException){hash=Files.Hash(bytes);}
        return cache[file]=hash;
    }

    // A Unity material can be attached to several renderers. Pack the maps and
    // remap those renderers together only when all known consumers are accounted for.
    void ResolveSharedMaterials(Costume costume,List<SurfaceMap> assignments,List<(Slot Slot,PartFiles Part)> meshes,HashSet<(Component,int)> inheritedGroups){
        if(assignments.Count==0)return;
        var routes=Profile.Materials.Routes;
        var destinationNames=assignments.Select(a=>a.Slot.Name).ToHashSet(Ci);
        var inherited=new List<SurfaceMap>();
        // An indexed draw with no surface bindings inherits the game's material.
        // It is a consumer even when its only explicit texture is an effect input.
        if(gameRoot!=null)foreach(var (component,index) in inheritedGroups){
            var maps=component.Materials.Where(m=>m.Group==component.Groups[index]).ToArray();
            if(!maps.Any(m=>destinationNames.Contains(routes.GetValueOrDefault(costume.Id+"/"+m.Stem))) ||
                maps.Any(m=>!routes.ContainsKey(costume.Id+"/"+m.Stem) || overrides.Any(o=>Ci.Equals(o["hash"],m.Hash))))continue;
            var visible=meshes.Where(m=>m.Part.Layout==component.Layout).Select(m=>m.Part).ToArray();
            if(visible is not [var part] || part.Hidden || part.Style!=null || part.Menu!=null ||
                part.Indices.Length!=component.Groups.Length || part.Indices[index].File.IsEmpty())continue;
            foreach(var map in maps){
                var slot=slots[routes[costume.Id+"/"+map.Stem]];
                inherited.Add(new(OriginalChannel(slot.Binding?.Template??slot.Name),slot,map));
            }
        }
        var active=assignments.Concat(inherited).ToArray();
        var collisions=active.GroupBy(a=>a.Slot.Name).Where(g=>g.Select(a=>a.Map.Stem).Distinct(Ci).Skip(1).Any() &&
            g.Select(a=>a.File).Distinct().Select(Digest).Distinct().Skip(1).Any()).Select(g=>g.Key).ToHashSet(Ci);
        if(collisions.Count==0)return;
        var remaps=new Dictionary<(Component,int),SurfaceTile>();
        var hiddenOwners=new HashSet<string>(Ci);
        foreach(var c in costume.Components.Where(c=>c.Layout!=null)){
            var parts=meshes.Where(m=>m.Part.Layout==c.Layout).Select(m=>m.Part).ToArray();
            if(parts.Length!=1 || parts[0].Menu!=null || parts[0].Style!=null || parts[0].Indices.Length!=c.Groups.Length)continue;
            for(int i=0;i<c.Groups.Length;i++)if(parts[0].Hidden || parts[0].Indices[i].File.IsEmpty())
                foreach(var m in c.Materials.Where(m=>m.Group==c.Groups[i]))hiddenOwners.Add(costume.Id+"/"+m.Stem);
        }
        var byMap=active.Distinct().ToLookup(a=>a.Map);
        var candidates=new List<(Component Part,int Group,SurfaceMap[] Maps)>();
        foreach(var c in costume.Components){
            for(int group=0;group<c.Groups.Length;group++){
                var maps=c.Materials.Where(m=>m.Group==c.Groups[group]).ToArray();
                var bound=maps.SelectMany(m=>byMap[m]).ToArray();
                if(!bound.Any(a=>collisions.Contains(a.Slot.Name)))continue;
                var normal=maps.SingleOrDefault(m=>m.Kind=="NormalMap");
                if(gameRoot!=null && bound.Length+1==maps.Length && normal!=null && !byMap[normal].Any() &&
                    routes.TryGetValue(costume.Id+"/"+normal.Stem,out string route) && slots[route].Binding is {} binding &&
                    !assignments.Any(a=>a.File!=null && a.Slot.Name==binding.Template) &&
                    !overrides.Any(o=>Ci.Equals(o["hash"],normal.Hash))){
                    // This pass inherits the game's normal map. Pack that exact
                    // surface beside the custom normals before changing UVs.
                    bound=[..bound,new(OriginalChannel(binding.Template),slots[route],normal)];
                }
                if(bound.Length!=maps.Length ||
                    bound.Select(a=>a.Map.Kind).Distinct().Count()!=maps.Length ||
                    !bound.Any(a=>a.Map.Kind=="Diffuse") || !bound.Any(a=>a.Map.Kind=="LightMap") ||
                    maps.Any(m=>m.Kind is not ("Diffuse" or "LightMap" or "NormalMap")) ||
                    bound.Any(a=>routes.GetValueOrDefault(costume.Id+"/"+a.Map.Stem)!=a.Slot.Name))continue;
                candidates.Add((c,group,bound));
            }
        }
        // The catalog can route each property to a streamed texture, to a private
        // material property, or a mixture. UVs must agree across the entire set.
        foreach(var family in candidates.GroupBy(s=>(
            Diffuse:s.Maps.First(a=>a.Map.Kind=="Diffuse").Slot.Name,
            Light:s.Maps.First(a=>a.Map.Kind=="LightMap").Slot.Name,
            Normal:s.Maps.FirstOrDefault(a=>a.Map.Kind=="NormalMap")?.Slot.Name)).Where(g=>g.Count()>1)){
            var host=family.SelectMany(s=>s.Maps).ToArray();
            var channels=host.Select(a=>a.Slot.Name).ToHashSet(Ci);
            var owners=host.Select(a=>costume.Id+"/"+a.Map.Stem).ToHashSet(Ci);
            owners.UnionWith(hiddenOwners);
            if(routes.Any(r=>channels.Contains(r.Value) && !owners.Contains(r.Key)))continue;
            var direct=host.Where(a=>a.Slot.Binding==null).Select(a=>a.Slot.Name).ToHashSet(Ci);
            if(direct.Count>0 && (slots.Values.Any(s=>s.Binding!=null && direct.Contains(s.Binding.Template)) ||
                CharacterCatalog.Current.Costumes.Any(owner=>owner.Components.SelectMany(c=>c.Materials).Any(m=>
                    direct.Contains(m.Slot) && (!owners.Contains(owner.Id+"/"+m.Stem) || overrides.Any(o=>Ci.Equals(o["hash"],m.Hash)))))))continue;
            var surfaces=new List<(Component Part,int Group,DrawMaterial Material)>();
            var canonical=new Dictionary<(string,string,string),DrawMaterial>();
            var repeat=new Dictionary<DrawMaterial,(bool X,bool Y)>();
            foreach(var (part,group,bound) in family){
                var meshesForPart=meshes.Where(p=>p.Slot.Name==part.MeshSlot && p.Part.Layout==part.Layout).Select(p=>p.Part).ToArray();
                if(meshesForPart.Length!=1 || meshesForPart[0].Hidden || meshesForPart[0].Style!=null || meshesForPart[0].Menu!=null ||
                    meshesForPart[0].Indices.Length!=part.Groups.Length)break;
                var streams=bound.ToDictionary(a=>a.Map.Kind,a=>a.File);
                var normal=streams.GetValueOrDefault("NormalMap");
                var signature=(Digest(streams["Diffuse"]),Digest(streams["LightMap"]),normal==null?null:Digest(normal));
                if(!canonical.TryGetValue(signature,out var material))
                    canonical[signature]=material=new(streams["Diffuse"],streams["LightMap"],normal);
                surfaces.Add((part,group,material));
                var mesh=meshesForPart[0];var (ib,width)=mesh.Indices[group];
                var uv=mesh.Uvs.Bytes(40*1024*1024);var indices=ib.Bytes(16*1024*1024);
                if(width is not (2 or 4) || indices.Length%(3*width)!=0)throw new InvalidDataException(Locale.Text("sharedMaterials.IncompleteIndexBuffer", ib.Name));
                var axes=repeat.GetValueOrDefault(material);
                for(int at=0;at<indices.Length;at+=width){
                    uint vertex=width==2?BitConverter.ToUInt16(indices,at):BitConverter.ToUInt32(indices,at);
                    if(vertex>=uv.Length/part.Layout.UvStride)throw new InvalidDataException(Locale.Text("multiMaterialDraws.VertexIndexOutsideTheModelIn", ib.Name));
                    int start=(int)vertex*part.Layout.UvStride;
                    axes.X|=BitConverter.ToSingle(uv,start+4) is <0 or >1;
                    axes.Y|=BitConverter.ToSingle(uv,start+8) is <0 or >1;
                }
                repeat[material]=axes;
            }
            if(surfaces.Count!=family.Count())continue;
            DrawAtlas atlas;
            try{atlas=new(surfaces.Select(s=>s.Material).Distinct().ToArray(),repeat);}
            catch(InvalidDataException ex){DrawIssues.Add(ex.Message);continue;}
            if(atlas.Reduced)DrawIssues.Add(DrawAtlas.ResizeNotice);
            foreach(var surface in surfaces)remaps.Add((surface.Part,surface.Group),new(atlas,surface.Material));
            foreach(var channel in host.GroupBy(a=>a.Slot.Name)){
                var first=channel.First();
                var sources=channel.SelectMany(a=>a.File.Sources??[a.File.Name]).Distinct(Ci).ToArray();
                var file=new ImportFile(Path.Combine(folder,"__atlas_"+first.Slot.Name+".dds"),
                    ()=>atlas.OpenChannel(first.Map.Kind),Sources:sources,IsAtlas:true);
                var replaced=channel.ToHashSet();
                assignments.RemoveAll(replaced.Contains);
                assignments.Add(first with {File=file});
            }
        }
        foreach(var (c,i) in inheritedGroups){
            if(!remaps.ContainsKey((c,i)) && inherited.Any(s=>c.Materials.Contains(s.Map) && s.Map.Group==c.Groups[i] && collisions.Contains(s.Slot.Name)))
                DrawIssues.Add(Locale.Text("sharedMaterials.CouldNotSeparateTheOriginalTexturesForFrom", c.Name, c.Groups[i]));
        }
        foreach(var c in remaps.Keys.Select(k=>k.Item1).Distinct()){
            int index=meshes.FindIndex(m=>m.Slot.Name==c.MeshSlot && m.Part.Layout==c.Layout);
            var (slot,part)=meshes[index];
            var tiles=Enumerable.Range(0,c.Groups.Length).Select(i=>remaps.GetValueOrDefault((c,i))).ToArray();
            var data=new Lazy<AtlasGeometry>(()=>{
                var groups=new List<MaterialDraw>[tiles.Length];
                for(int i=0;i<groups.Length;i++){
                    var (file,width)=part.Indices[i];var bytes=file.Bytes(16*1024*1024);
                    if(width is not (2 or 4) || bytes.Length%(3*width)!=0)throw new InvalidDataException(Locale.Text("sharedMaterials.IncompleteIndexBuffer", file.Name));
                    groups[i]=[new(file with {Open=()=>new MemoryStream(bytes,false)},width,bytes.Length/width,0,0,tiles[i]?.Material)];
                }
                return ComposeGeometry(c.Layout.UvStride,part.Positions,part.Weights,part.Uvs,groups,tiles.Select(t=>t?.Atlas).ToArray());
            });
            ImportFile Derived(ImportFile file,Func<AtlasGeometry,byte[]> bytes)=>file with {Open=()=>new MemoryStream(bytes(data.Value),false)};
            meshes[index]=(slot,part with {Positions=Derived(part.Positions,g=>g.Positions),Weights=Derived(part.Weights,g=>g.Weights),
                Masks=part.Masks?.Select(m=>m.File!=null && tiles[m.Group] is {} tile?m with {File=m.File with {Open=()=>tile.Atlas.MaskTile(tile.Material,m.File)}}:m).ToArray(),
                Uvs=Derived(part.Uvs,g=>g.Uvs),Indices=part.Indices.Select((p,i)=>(Derived(p.File,g=>g.Indices[i]),4)).ToArray()});
        }
    }
}
