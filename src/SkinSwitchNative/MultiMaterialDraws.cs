namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    sealed record MaterialDraw(ImportFile Buffer,int Width,int Count,int First,int Base,DrawMaterial Material);
    sealed record AtlasGeometry(byte[] Positions,byte[] Weights,byte[] Uvs,byte[][] Indices);

    // An explicit, globally replaced group may draw different surfaces into the
    // same native material. Keep the bindings in force at each individual draw.
    bool MultiMaterialDraws(Costume costume,Component c,Dictionary<string,string>[] sections,ImportFile pos,ImportFile weights,ImportFile uv,
        Action<MaterialMap,ImportFile,bool> texture,Action<Slot,PartFiles> mesh){
        var draws=c.Groups.Select(_=>new List<MaterialDraw>()).ToArray();
        var atlases=new DrawAtlas[c.Groups.Length];
        var mapped=new List<(MaterialMap Map,ImportFile File)>();
        var opacity=new List<(int Group,MaterialMap Map,ImportFile Mask)>();
        var ranges=new Dictionary<(ImportFile,int),List<(int Start,long End,int Group,DrawMaterial Material)>>();
        for(int group=0;group<c.Groups.Length;group++){
            var hits=sections.Where(s=>s.GetValueOrDefault("match_first_index")==c.First[group].ToString()).ToArray();
            if(hits.Length==0)continue;
            if(hits.Length!=1)return false;
            var row=hits[0];
            var maps=c.Materials.Where(m=>m.Group==c.Groups[group]).ToArray();
            bool diffuseOnly=maps.Length==1 && maps[0].Kind=="Diffuse";
            bool acceptsNormal=maps.Any(m=>m.Kind=="NormalMap" && (m.Slot!=null || Profile.Materials.Routes.ContainsKey(costume.Id+"/"+m.Stem)));
            bool semanticDiffuse=Commands(row).Any(l=>Ci.Equals(l.Split('=',2)[0].Trim(),@"Resource\GIMI\Diffuse"));
            ImportFile color=null,light=null,normal=null;
            bool t0IsLight=false,t1IsColor=false;
            ImportFile boundMask=null,componentMask=null;
            bool emptyDraw=false;
            (ImportFile File,int Width) ib=default;
            foreach(string line in Commands(row)){
                var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair.Length!=2)return false;
                string key=pair[0].ToLowerInvariant(),value=pair[1];
                switch(key){
                    case "hash":case "match_first_index":case "match_priority":break;
                    case "handling" when Ci.Equals(value,"skip"):break;
                    case "ib":ib=resources.GetValueOrDefault(StripRef(value));break;
                    case "ps-t0" when !semanticDiffuse:case @"resource\gimi\diffuse":
                        color=resources.GetValueOrDefault(StripRef(value)).File;
                        t0IsLight=key=="ps-t0" && NamedTextureChannel(maps,value,color)?.Kind=="LightMap";
                        break;
                    case "ps-t1" when !diffuseOnly:case @"resource\gimi\lightmap":
                        light=resources.GetValueOrDefault(StripRef(value)).File;
                        t1IsColor=key=="ps-t1" && NamedTextureChannel(maps,value,light)?.Kind=="Diffuse";
                        break;
                    case @"resource\gimi\normalmap":
                        normal=resources.GetValueOrDefault(StripRef(value)).File;
                        if(!acceptsNormal && normal!=null){
                            DrawIssues.Add(Locale.Text("multiMaterialDraws.TheGameMaterialHasNoSeparateNormalMap", c.Groups[group]));
                            normal=null;
                        }
                        break;
                    case "ps-t69":boundMask=resources.GetValueOrDefault(StripRef(value)).File;break;
                    case "run" when projectedComponentRanges && TexFxComponent.IsMatch(value):
                        // A projected component call precedes exactly one literal indexed draw.
                        if(boundMask==null || componentMask!=null)return false;
                        componentMask=boundMask;break;
                    case "run" when Ci.Equals(value,@"CommandList\GIMI\SetTextures") || Ci.Equals(value,@"CommandList\global\ORFix\NNFix") || Ci.Equals(value,@"CommandList\global\ORFix\ORFix"):break;
                    case "run" when IsTextureEffect(key,value):
                        DrawIssues.Add(TextureEffectNotice);break;
                    case "drawindexed" when StaticMeshDraws.EmptyIndexedDraw(value):emptyDraw=true;break;
                    case "drawindexed":{
                        var fields=value.Split(',',StringSplitOptions.TrimEntries);
                        if(fields.Length!=3 || !int.TryParse(fields[0],out int count) || count<=0 || count%3!=0 ||
                            !int.TryParse(fields[1],out int first) || first<0 || !int.TryParse(fields[2],out int origin) ||
                            ib.File==null || ib.Width is not (2 or 4) || color==null || !diffuseOnly && light==null)return false;
                        var keyRange=(ib.File,origin);
                        if(!ranges.TryGetValue(keyRange,out var used))ranges[keyRange]=used=[];
                        long end=(long)first+count;
                        var material=t0IsLight && t1IsColor?new DrawMaterial(light,color,normal,componentMask):new DrawMaterial(color,light,normal,componentMask);
                        if(componentMask==null && used.Contains((first,end,group,material)))break;
                        if(used.Any(r=>first<r.End && r.Start<end))return false;
                        used.Add((first,end,group,material));
                        draws[group].Add(new(ib.File,ib.Width,count,first,origin,material));
                        componentMask=null;
                        break;
                    }
                    default:
                        if(IsEffectSlot(key))break;
                        if(diffuseOnly && semanticDiffuse && key.StartsWith("ps-t") && int.TryParse(key.AsSpan(4),out _)){
                            DrawIssues.Add(Locale.Text("multiMaterialDraws.TheExplicitlyAssignedDiffuseMapWasUsedFor"));
                            break;
                        }
                        return false;
                }
            }
            if(componentMask!=null)return false;
            var sets=draws[group].Select(d=>d.Material).Distinct().ToArray();
            if(sets.Length==0){
                if(Commands(row).All(l=>l.Split('=',2)[0].Trim().ToLowerInvariant() is "hash" or "match_first_index" or "ib" ||
                    l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && Ci.Equals(k,"handling") && Ci.Equals(v,"skip")))continue;
                if(!emptyDraw && (row.Count!=3 || !Ci.Equals(row.GetValueOrDefault("handling"),"skip")))return false;
                continue;
            }
            if(maps.Count(m=>m.Kind=="Diffuse")!=1 || !diffuseOnly && maps.Count(m=>m.Kind=="LightMap")!=1 ||
                maps.Any(m=>m.Kind is not ("Diffuse" or "LightMap" or "NormalMap")) ||
                sets.Any(s=>s.NormalMap!=null) && maps.Count(m=>m.Kind=="NormalMap")!=1 ||
                maps.Any(m=>sets.Any(s=>s.Channel(m.Kind)!=null) && m.Slot==null && !Profile.Materials.Routes.ContainsKey(costume.Id+"/"+m.Stem)))return false;
            if(sets.Length>1 && sets.Any(s=>s.NormalMap==null) && maps.SingleOrDefault(m=>m.Kind=="NormalMap") is {} normalMap &&
                gameRoot!=null && Profile.Materials.Routes.TryGetValue(costume.Id+"/"+normalMap.Stem,out string normalRoute) &&
                slots[normalRoute].Binding is {} normalBinding && !overrides.Any(o=>Ci.Equals(o["hash"],normalMap.Hash))){
                var inherited=OriginalChannel(normalBinding.Template);
                for(int i=0;i<draws[group].Count;i++){
                    var draw=draws[group][i];
                    if(draw.Material.NormalMap==null)draws[group][i]=draw with {Material=draw.Material with {NormalMap=inherited}};
                }
                sets=draws[group].Select(d=>d.Material).Distinct().ToArray();
            }
            if(sets.Length>1)atlases[group]=new(sets);
            var atlas=atlases[group];
            if(atlas?.Reduced==true)DrawIssues.Add(DrawAtlas.ResizeNotice);
            var masks=sets.Select(s=>s.Mask).Where(f=>f!=null).Distinct().ToArray();
            if(masks.Length>0){
                var maskFile=atlas==null?masks[0]:new ImportFile(Path.Combine(folder,"__mask_"+c.Ib+"_"+c.Groups[group]+".dds"),
                    atlas.OpenMasks,Sources:masks.Select(f=>f.Name).ToArray());
                opacity.Add((group,maps.Single(m=>m.Kind=="Diffuse"),maskFile));
            }
            foreach(var m in maps){
                var inputs=sets.Select(s=>s.Channel(m.Kind)).Distinct().ToArray();
                if(inputs.Any(f=>f==null)){
                    if(atlas==null && inputs.Length==1)continue;
                    return false;
                }
                ImportFile file=atlas==null?inputs[0]:new(Path.Combine(folder,"__atlas_"+c.Ib+"_"+m.Stem+".dds"),()=>atlas.OpenChannel(m.Kind),
                    Sources:inputs.SelectMany(f=>f.Sources??[f.Name]).Distinct(Ci).ToArray(),IsAtlas:true);
                mapped.Add((m,file));
            }
        }
        if(draws.All(d=>d.Count==0))return false;
        string Destination(MaterialMap map)=>Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+map.Stem)??map.Slot;
        if(mapped.GroupBy(m=>Destination(m.Map),Ci).Any(g=>g.Select(m=>m.File.Name).Distinct(Ci).Count()>1))
            throw new InvalidDataException(Locale.Text("multiMaterialDraws.MultipleVisibleGroupsAssignDifferentTexturesToThe"));
        // Keep the game's original material and its ordinary streamed texture references
        // when every visible consumer uses this atlas. A shared slot also used by another
        // costume or a different visible surface still requires a private material texture.
        bool UseStockTexture(MaterialMap map,ImportFile file){
            if(file.Sources==null || map.Slot==null || !slots.TryGetValue(map.Slot,out var stock) || stock.Binding!=null ||
                slots[Destination(map)].Binding?.Template!=stock.Name)return false;
            var knownRoutes=new HashSet<string>(Ci);
            foreach(var owner in CharacterCatalog.Current.Costumes)
                foreach(var part in owner.Components)
                    foreach(var other in part.Materials){
                        string route=Profile.Materials.Routes.GetValueOrDefault(owner.Id+"/"+other.Stem);
                        if(other.Slot!=stock.Name && (route==null || slots[route].Binding?.Template!=stock.Name))continue;
                        if(owner!=costume || part!=c || overrides.Any(s=>Ci.Equals(s["hash"],other.Hash)))return false;
                        if(route!=null)knownRoutes.Add(route);
                        if(!c.Groups.Contains(other.Group) || mapped.Any(p=>p.Map==other && p.File!=file))return false;
                    }
            return slots.Values.Where(s=>s.Binding?.Template==stock.Name).All(s=>knownRoutes.Contains(s.Name));
        }
        var geometry=new Lazy<AtlasGeometry>(()=>ComposeGeometry(c.Layout.UvStride,pos,weights,uv,draws,atlases));
        ImportFile Derived(ImportFile source,Func<AtlasGeometry,byte[]> read)=>source with {Open=()=>new MemoryStream(read(geometry.Value),false)};
        var indices=Enumerable.Range(0,draws.Length).Select(i=>(
            new ImportFile(Path.Combine(folder,c.Groups[i]+".ib"),()=>new MemoryStream(geometry.Value.Indices[i],false)),4)).ToArray();
        var surfaces=opacity.Select(p=>{
            var file=mapped.Single(m=>m.Map==p.Map).File;
            return new SurfaceMask(p.Group,p.Mask,UseStockTexture(p.Map,file)?p.Map.Slot:Destination(p.Map));
        }).ToArray();
        mesh(slots[c.MeshSlot],new(c.Layout,Derived(pos,g=>g.Positions),Derived(weights,g=>g.Weights),Derived(uv,g=>g.Uvs),indices,
            ManifestFolder:folder,UsesVerticalOffset:UsesVerticalOffset(sections),Masks:surfaces.Length==0?null:surfaces));
        foreach(var (map,file) in mapped){
            bool useStock=UseStockTexture(map,file);
            if(useStock)BoundMaterials.Add((Path.GetDirectoryName(file.Name)??"",slots[Destination(map)]));
            texture(map,file,!useStock);
        }
        return true;
    }

    static AtlasGeometry ComposeGeometry(int stride,ImportFile posFile,ImportFile weightFile,ImportFile uvFile,List<MaterialDraw>[] groups,DrawAtlas[] atlases){
        const int maxVertices=1024*1024,maxIndices=16*1024*1024;
        var pos=posFile.Bytes(maxVertices*40);var weights=weightFile.Bytes(maxVertices*32);var uv=uvFile.Bytes(maxVertices*stride);
        int count=pos.Length/40;
        if(stride<12 || count*40!=pos.Length || weights.Length!=count*32 || uv.Length!=count*stride)
            throw new InvalidDataException(Locale.Text("multiMaterialDraws.TheOutfitPartsHaveIncompatibleVertexBuffers"));
        var vertices=new Dictionary<(int Original,DrawAtlas Atlas,DrawMaterial Material),int>();
        var indices=new byte[groups.Length][];
        for(int group=0;group<groups.Length;group++){
            long total=groups[group].Sum(d=>(long)d.Count);
            if(total>maxIndices/4)throw new InvalidDataException(Locale.Text("multiMaterialDraws.TheModelGroupContainsTooManyIndices"));
            var output=indices[group]=new byte[4*(int)total];int cursor=0;
            var atlas=atlases[group];
            foreach(var draw in groups[group]){
                var bytes=draw.Buffer.Bytes(maxIndices);
                if(bytes.Length%draw.Width!=0 || ((long)draw.First+draw.Count)*draw.Width>bytes.Length)
                    throw new InvalidDataException(Locale.Text("multiMaterialDraws.DrawRangeExceedsTheBoundsOf", draw.Buffer.Name));
                for(int i=0;i<draw.Count;i++){
                    int at=(draw.First+i)*draw.Width;
                    long original=(draw.Width==2?BitConverter.ToUInt16(bytes,at):BitConverter.ToUInt32(bytes,at))+(long)draw.Base;
                    if(original<0 || original>=count)throw new InvalidDataException(Locale.Text("multiMaterialDraws.VertexIndexOutsideTheModelIn", draw.Buffer.Name));
                    var key=((int)original,atlas,atlas==null?null:draw.Material);
                    if(!vertices.TryGetValue(key,out int id)){
                        if(vertices.Count>=maxVertices)throw new InvalidDataException(Locale.Text("multiMaterialDraws.SplittingTheModelByMaterialExceedsTheVertex"));
                        vertices[key]=id=vertices.Count;
                    }
                    BitConverter.TryWriteBytes(output.AsSpan(cursor,4),id);cursor+=4;
                }
            }
        }
        var dst=new AtlasGeometry(new byte[vertices.Count*40],new byte[vertices.Count*32],new byte[vertices.Count*stride],indices);
        foreach(var (key,id) in vertices){
            pos.AsSpan(key.Original*40,40).CopyTo(dst.Positions.AsSpan(id*40));
            weights.AsSpan(key.Original*32,32).CopyTo(dst.Weights.AsSpan(id*32));
            var target=dst.Uvs.AsSpan(id*stride,stride);uv.AsSpan(key.Original*stride,stride).CopyTo(target);
            key.Atlas?.Remap(target,key.Material);
        }
        return dst;
    }
}
