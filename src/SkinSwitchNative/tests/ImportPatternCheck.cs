using SkinSwitchNative;

internal static class ImportPatternCheck {
    internal static void Run(){
        // Straight RGBA, including colour under zero alpha. Shader maps use these channels independently.
        var bytes=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAGklEQVR4nGPgltVnEFM+XssQU/jnJMN/hv8AKVcGZdfpXHwAAAAASUVORK5CYII=");
        using var dds=PngTexture.Open(new("maps/dye.png",()=>new MemoryStream(bytes)));
        var pixels=NativeTextures.ReadDds(dds,out int width,out int height,out int levels,out int format);
        byte[] expected=[11,29,47,0,22,35,199,125,92,113,252,201,0,255,0,255];
        if((width,height,levels,format)!=(2,2,1,4) || !pixels.SequenceEqual(expected))throw new InvalidDataException("PNG lost RGBA or row orientation");

        byte[] indices=[1,0,2,0,0,0,0,0,2,0,1,0];
        var buffer=new ImportFile("detail.ib",()=>new MemoryStream(indices));
        var draw=new StaticMeshDraws();
        if(!draw.Add(["draw = from_caller"],buffer,2,6) || !draw.Add(["drawindexed = 0, 0, 0","drawindexed = 3, 3, 0"],buffer,2) ||
            new StaticMeshDraws().Add(["draw = from_caller"],buffer,2,9))throw new InvalidDataException("Invalid replay or empty draw handling");
        var output=draw.Build(new(null,null,null,null,[]),new(),new(),[],new(),new()).Single().Indices;
        if(!output[0].File.Bytes(32).SequenceEqual(indices) || !output[1].File.Bytes(32).SequenceEqual(indices[6..]))
            throw new InvalidDataException("Different triangle range after replay");
        CheckComputedMenu();
        CheckNestedVisibility();
        CheckLinkedManifests();
        CheckPackageSettings();
        CheckComponentDraw();
        CheckBlendFactors();
        CheckGroupedConditions();
        CheckOffsetEyeLayer();
        CheckLooseTextureReference();
        CheckDelegatedIndexGroup();
        CheckAuxiliaryTexture();
        CheckVariantTextureChannels();
        CheckFolderMeshParts();
        CheckPositionOwnership();
        CheckNativeDrawProfiles();
        Console.WriteLine("PASS PNG, indexed draws, computed outfit states, TexFx components and legacy index groups in merged presets");
    }

    static void CheckBlendFactors(){
        string[] pass=["blend[0] = add   inv_blend_factor BLEND_FACTOR","blend_factor[0]=.25","blend_factor[1]=0.25",
            "blend_factor[2]=2.5e-1","handling=skip","drawindexed=auto"];
        if(ModManifest.ConstantBlend(pass)!=191 ||
            ModManifest.ConstantBlend(pass.Append("ps=some-shader.hlsl"))!=null ||
            ModManifest.ConstantBlend(pass.Append("drawindexed=auto"))!=null ||
            ModManifest.ConstantBlend(pass.Where(l=>!l.StartsWith("blend_factor[0]")))!=null ||
            ModManifest.ConstantBlend(pass.Select(l=>l.Replace("0.25","0.75")))!=null ||
            ModManifest.ConstantBlend(pass.Select(l=>l.Replace("inv_blend_factor","one")))!=null)
            throw new InvalidDataException("Incorrect recognition of a fixed-function opacity draw");
    }

    static void CheckGroupedConditions(){
        var grouped=DrawCondition.Parse("a && ((b || c) && d)");
        var ungrouped=DrawCondition.Parse("a && b || c && d");
        for(int bits=0;bits<16;bits++){
            bool IsSet(string name)=>(bits & (1<<(name[0]-'a')))!=0;
            bool expected=IsSet("a") && (IsSet("b")||IsSet("c")) && IsSet("d");
            if(grouped.Evaluate(IsSet)!=expected || grouped.Clauses().Any(c=>c.All(IsSet))!=expected ||
                ungrouped.Evaluate(IsSet)!=(IsSet("a") && IsSet("b") || IsSet("c") && IsSet("d")))
                throw new InvalidDataException("Grouping or precedence changed a draw.");
        }
        foreach(var invalid in new[]{"a && ()","a (b)","(a || b","a &&","a)"}){
            try{DrawCondition.Parse(invalid);}catch(InvalidDataException){continue;}
            throw new InvalidDataException("Accepted malformed condition "+invalid);
        }
    }

    static void CheckOffsetEyeLayer(){
        System.Numerics.Vector2[] uv=[new(.2f,.2f),new(.8f,.2f),new(.5f,.8f)];
        var vertices=Enumerable.Range(0,6).Select(i=>new PreviewVertex(new(uv[i%3],0),default,uv[i%3])).ToArray();
        byte[] data=new byte[6*28];
        for(int i=0;i<6;i++){
            var tag=i<3?new System.Numerics.Vector2(.0001f):uv[i%3];
            BitConverter.TryWriteBytes(data.AsSpan(i*28+20),tag.X);
            BitConverter.TryWriteBytes(data.AsSpan(i*28+24),tag.Y);
        }
        var shell=FacePreview.ShellVertices(vertices,data,28);
        if(shell==null || !FacePreview.VisibleTriangles([0,1,2,3,4,5],shell).SequenceEqual(new[]{0,1,2}))
            throw new InvalidDataException("Undisplaced eye surface occluded the pupils.");
        for(int i=3;i<6;i++)vertices[i]=vertices[i] with {Position=vertices[i].Position+System.Numerics.Vector3.UnitZ};
        if(FacePreview.ShellVertices(vertices,data,28)!=null)throw new InvalidDataException("Unrelated eye geometry was removed.");
    }

    static void CheckLooseTextureReference(){
        var map=CharacterCatalog.Current.Costumes.SelectMany(c=>c.Components).SelectMany(p=>p.Materials)
            .First(m=>m.Kind=="Diffuse" && m.Hash.Length==8);
        string resource="Resource"+map.Stem[..^1]+"x";
        string ini=$"[TextureOverrideSurface]\nhash={map.Hash}\nps-t0={resource}";
        var description=new ImportFile("look.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini)));
        var dds=new ImportFile(map.Stem+".dds",()=>Stream.Null);
        bool Recovered(params ImportFile[] files)=>new ModManifest(description,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase))
            .FileIssues.Any(note=>note.Contains(resource) && note.Contains(dds.Name));
        if(!Recovered(dds) || Recovered(dds,dds with {Name=map.Stem+".png"}) || Recovered(dds with {Name="unrelated.dds"}))
            throw new InvalidDataException("Loose texture recovery requires a single matching local file.");
    }

    static void CheckPackageSettings(){
        static ImportFile File(string name,string text)=>new(name,()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
        var owner=File(@"collection\jacket\look.ini","[Constants]\nglobal persist $trim = 0 ; cuff\nglobal $frame = 0\n[KeyTrim]\n$trim=0,1,2");
        var sibling=owner with {Name=@"collection\shirt\look.ini"};
        var settings=File("sample_d3dx_user.txt","[Constants]\n"+@"$\Mods\jacket\look.ini\trim = 2"+"\n"+@"$\Mods\jacket\look.ini\frame = 1");
        var notes=new HashSet<string>();
        var imported=PackageSettings.Apply([owner,sibling],[settings],"collection",notes);
        string expected=ModManifest.ReadIni(owner).Replace("$trim = 0 ; cuff","$trim = 2 ; cuff");
        if(ModManifest.ReadIni(imported[0])!=expected || imported[1]!=sibling || notes.Count!=1)
            throw new InvalidDataException("Saved values must apply only to their persistent declarations and owning INI.");
        notes.Clear();
        var conflicting=File("second_d3dx_user.txt",@"$\mods\jacket\look.ini\trim = 1");
        imported=PackageSettings.Apply([owner,sibling],[settings,conflicting],"collection",notes);
        if(ModManifest.ReadIni(imported[0])!=ModManifest.ReadIni(owner) || notes.Count!=1)
            throw new InvalidDataException("Conflicting saved defaults must retain their declaration and report the conflict.");
    }

    static void CheckPositionOwnership(){
        // Give an unrelated component's exact filename to a hash-bound mesh.
        // Equal record sizes make a false match possible even when it would load.
        var pair=(from c in CharacterCatalog.Current.Costumes
            from a in c.Components where a.Layout!=null && a.Groups.Length==1
            from b in c.Components where b.Layout!=null && b.Groups.Length==1 && b.Name.Length>0 &&
                a.Position!=b.Position && a.Ib!=b.Ib && a.Layout.UvStride==b.Layout.UvStride
            select (Costume:c,Owner:a,Named:b)).First();
        var dir=Directory.CreateTempSubdirectory("wardrobe-buffer-binding-");
        try{
            var resources=new System.Text.StringBuilder();
            string prefix=pair.Costume.Id+pair.Named.Name;
            void Resource(string name,string suffix,string layout,int size){
                string file=prefix+suffix;
                resources.AppendLine($"[Resource{name}]\n{layout}\nfilename={file}");
                File.WriteAllBytes(Path.Combine(dir.FullName,file),new byte[size]);
            }
            Resource("Position","Position.buf","stride=40",120);
            Resource("Blend","Blend.buf","stride=32",96);
            Resource("UV","Texcoord.buf","stride="+pair.Named.Layout.UvStride,3*pair.Named.Layout.UvStride);
            Resource("Triangles",pair.Named.Groups[0]+".ib","format=R16_UINT",6);
            void Verify(Component[] bound,params Component[] expected){
                var ini=new System.Text.StringBuilder();
                foreach(var part in bound){
                    foreach(var (hash,reg,name) in new[]{(part.Position,"vb0","Position"),(part.Blend,"vb1","Blend"),(part.Texcoord,"vb1","UV")})
                        ini.AppendLine($"[TextureOverride{part.Name}{name}]\nhash={hash}\n{reg}=Resource{name}");
                    ini.AppendLine($"[TextureOverride{part.Name}Draw]\nhash={part.Ib}\nmatch_first_index={part.First[0]}\nib=ResourceTriangles");
                }
                File.WriteAllText(Path.Combine(dir.FullName,"outfit.ini"),ini.Append(resources).ToString());
                using var source=new ImportSource(dir.FullName);
                source.Resolve(pair.Costume.Id);
                var actual=source.Choices.SelectMany(c=>c.Parts??[]).Select(p=>p.Layout).ToHashSet();
                if(!actual.SetEquals(expected.Select(p=>p.Layout)))throw new InvalidDataException("Filename inference disagrees with mesh bindings");
            }
            Verify([pair.Owner],pair.Owner);
            Verify([pair.Owner,pair.Named],pair.Owner,pair.Named);
            Verify([],pair.Named);
        }finally{dir.Delete(true);}
    }

    static void CheckNativeDrawProfiles(){
        var catalog=CharacterCatalog.Current;
        int checkedProfiles=0,checkedTextures=0;
        foreach(var body in catalog.Bodies){
            var costume=catalog.Costumes.SingleOrDefault(c=>c.Id==body.Prefix);
            if(costume==null || !costume.Components.Any(c=>c.MeshSlot==body.Slot))continue;
            var ini=new System.Text.StringBuilder();
            var files=new List<ImportFile>();int number=0;
            string Resource(string extension,int stride=0){
                number++;
                string label="ResourceR"+number,filename="f"+number+extension;
                ini.AppendLine($"[{label}]\nfilename={filename}");
                if(extension==".ib")ini.AppendLine("format=R16_UINT");
                if(stride!=0)ini.AppendLine("stride="+stride);
                files.Add(new(filename,()=>new MemoryStream(new byte[6])));return label;
            }
            var parts=costume.Components.Where(c=>c.Layout!=null).ToArray();
            var streams=new HashSet<(string Hash,string Register)>();
            foreach(var c in parts){
                foreach(var (hash,key,stride) in new[]{(c.Position,"vb0",40),(c.Blend,"vb1",32),(c.Texcoord,"vb1",c.Layout.UvStride)}){
                    if(!streams.Add((hash,key)))continue;
                    string buffer=Resource(".buf",stride);
                    ini.AppendLine($"[TextureOverrideS{number}]\nhash={hash}\n{key}={buffer}");
                }
                foreach(int first in c.First){
                    string buffer=Resource(".ib");
                    ini.AppendLine($"[TextureOverrideS{number}]\nhash={c.Ib}\nmatch_first_index={first}\nib={buffer}");
                }
            }
            var expected=new HashSet<(string File,string Slot)>();
            foreach(var group in costume.Components.SelectMany(c=>c.Materials).Where(m=>!string.IsNullOrEmpty(m.Hash)).GroupBy(m=>m.Hash)){
                string resource=Resource(".dds");
                ini.AppendLine($"[TextureOverrideS{number}]\nhash={group.Key}\nthis={resource}");
                foreach(var m in group){
                    string target=m.Slot??Profile.Materials.Routes.GetValueOrDefault(costume.Id+"/"+m.Stem);
                    if(target!=null)expected.Add((files[^1].Name,target));
                }
            }
            var bytes=System.Text.Encoding.UTF8.GetBytes(ini.ToString());
            var manifest=new ModManifest(new("pack.ini",()=>new MemoryStream(bytes)),files.ToLookup(f=>f.Name));
            var seen=new List<MeshLayout>();
            var found=new HashSet<(string File,string Slot)>();
            manifest.Bind(costume,(f,s)=>found.Add((f.Name,s.Name)),(_,p)=>seen.Add(p.Layout),_=>{},(_,_)=>{});
            if(!found.SetEquals(expected))throw new InvalidDataException("Standalone texture binding changed in "+costume.Id);
            checkedTextures+=found.Count;
            if(!manifest.Detect().Contains(costume) || !parts.Select(c=>c.Layout).ToHashSet().SetEquals(seen))
                throw new InvalidDataException("Opaque resource names lost a native component of "+costume.Id);
            checkedProfiles++;
        }
        if(checkedProfiles==0 || checkedTextures==0)throw new InvalidDataException("Missing native draw or texture profiles.");
        Console.WriteLine($"PASS {checkedProfiles} native costume profiles and {checkedTextures} texture bindings with opaque resource and file names.");
    }

    static void CheckFolderMeshParts(){
        var slot=new Slot("bundle","character",[],"",0,0,0,"",[],[]);
        PartFiles Part(long id,string name,bool hide=false)=>new(new(id,name,0,0,0),null,null,null,[],Hidden:hide);
        Choice Mesh(string file,params PartFiles[] parts)=>new(file,slot,null,parts.ToList());
        var body=Part(1,"base");
        var hat=Part(2,"hat");
        var hide=hat with {Hidden=true};
        var shoes=Part(3,"shoes");
        var root=Mesh(@"Outfit\model.buf",body,hat);
        var child=Mesh(@"Outfit\Detail\accessory.buf",hide,shoes);
        var looks=new ImportLooks("test",[root,child]);
        var variants=looks.All().ToArray();
        if(variants.Length!=2 || !variants[0].Items.Single().Parts.SequenceEqual(root.Parts))
            throw new InvalidDataException("A nested detail changed the base look");
        var recipe=LookRecipe.From(variants[1],variants[1].Items);
        var restored=recipe.Resolve(new ImportLooks("test",[child,root])).Items.Single().Parts;
        if(!restored.OrderBy(p=>p.Layout.ObjectId).SequenceEqual(new[]{body,hide,shoes}))
            throw new InvalidDataException("A saved detail dropped or replaced an unrelated mesh in its bundle");
        var siblings=new ImportLooks("test",[Mesh(@"One\a.buf",body),Mesh(@"Two\b.buf",hat)]).All().Single();
        if(siblings.Items.Single().Parts.Count!=2)throw new InvalidDataException("Independent sibling meshes became alternatives");
        var competing=new ImportLooks("test",[Mesh(@"A\a.buf",hat),Mesh(@"B\b.buf",hide)]).All().ToArray();
        if(competing.Length!=2 || competing.Any(s=>s.Items.Single().Parts.Count!=1))
            throw new InvalidDataException("Competing edits to one mesh were merged");
    }

    // Opaque filenames and a different register ensure that the effect follows its own hash.
    static void CheckAuxiliaryTexture(){
        var slots=Profile.Current.Targets.Where(s=>s.Binding==null).Take(3).ToArray();
        var paint=new MaterialMap("Cloth","Diffuse","a0000010","ClothDiffuse",slots[0].Name);
        var light=new MaterialMap("Cloth","LightMap","a0000020","ClothLightMap",slots[1].Name);
        var mask=new MaterialMap("Effect","Diffuse","a0000030","GlowDiffuse",slots[2].Name);
        var costume=new Costume("Sample","Sample",[
            new("Clothes","","","","b0000010",["Cloth"],[0],[paint,light]),
            new("Glow","","","","",[],[],[mask])]);
        string ini="""
            [TextureOverrideClothes]
            hash = b0000010
            match_first_index = 0
            ps-t5 = ResourceExtraDiffuse
            ps-t1 = ResourceBLightMap
            ps-t0 = ResourceA
            [TextureOverrideExtra]
            hash = a0000030
            ps-t0 = ResourceExtraDiffuse
            run = CommandList\global\ORFix\ORFix
            [ResourceA]
            filename = a.dds
            [ResourceBLightMap]
            filename = b.dds
            [ResourceExtraDiffuse]
            filename = c.dds
            """;
        var files=new[]{"a.dds","b.dds","c.dds"}.Select(n=>new ImportFile(n,()=>Stream.Null)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
        foreach(bool sparse in new[]{false,true}){
            string text=sparse?ini.Replace("ps-t0 = ResourceA",""):ini;
            var manifest=new ModManifest(new("test.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text))),files);
            var result=new List<(string Slot,string File)>();
            manifest.Bind(costume,(f,s)=>result.Add((s.Name,f.Name)),(_,_)=>{},_=>{},(_,_)=>throw new Exception("Unexpected conflict"));
            var expected=new List<(string,string)>{(mask.Slot,"c.dds"),(light.Slot,"b.dds")};
            if(!sparse)expected.Add((paint.Slot,"a.dds"));
            if(result.Count!=expected.Count || !result.ToHashSet().SetEquals(expected))
                throw new InvalidDataException("Auxiliary sampler displaced a material texture.");
        }
    }

    static void CheckVariantTextureChannels(){
        var slots=Profile.Current.Targets.Where(s=>s.Binding==null).Take(2).ToArray();
        var paint=new MaterialMap("Cloth","Diffuse","a0000010","ClothDiffuse",slots[0].Name);
        var light=new MaterialMap("Cloth","LightMap","a0000020","ClothLightMap",slots[1].Name);
        var costume=new Costume("Sample","Sample",[
            new("Clothes","","","","b0000010",["Cloth"],[0],[paint,light])]);
        foreach(bool confirmed in new[]{true,false}){
            const string first="fabricLightMap_winter.dds",second="fabricDiffuse_winter.dds";
            string ini=$"""
                [TextureOverrideCloth]
                hash = b0000010
                match_first_index = 0
                ps-t0 = ResourceClothLightMap-Winter
                ps-t1 = ResourceClothDiffuse-Winter
                [ResourceClothLightMap-Winter]
                filename = {(confirmed?first:second)}
                [ResourceClothDiffuse-Winter]
                filename = {(confirmed?second:first)}
                """;
            var files=new[]{first,second}.Select(name=>new ImportFile(name,()=>Stream.Null)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
            var manifest=new ModManifest(new("sample.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),files);
            var result=new Dictionary<string,string>();
            manifest.Bind(costume,(file,slot)=>result.Add(slot.Name,file.Name),(_,_)=>{},_=>{},(_,_)=>throw new Exception("Unexpected conflict"));
            if(result.GetValueOrDefault(paint.Slot)!=second || result.GetValueOrDefault(light.Slot)!=first)
                throw new InvalidDataException("Qualified maps must agree with their resource declarations before reversing registers.");
        }
    }

    static void CheckDelegatedIndexGroup(){
        var costume=CharacterCatalog.Current.Costumes.First(c=>c.Components.Any(p=>p.Layout!=null && p.Groups.Length>1));
        var part=costume.Components.First(p=>p.Layout!=null && p.Groups.Length>1);
        const string oldHash="0badcafe";
        var ini=new System.Text.StringBuilder($"""
            [Constants]
            global persist $iris = 4
            [KeyPattern]
            key = Z
            type = cycle
            $iris = 9,4
            [TextureOverrideVertices]
            hash = {part.Position}
            if $iris == 9
            vb0 = ResourceOne
            else
            vb0 = ResourceTwo
            endif
            [TextureOverrideWeights]
            hash = {part.Blend}
            vb1 = ResourceRig
            [TextureOverrideUV]
            hash = {part.Texcoord}
            vb1 = ResourceUv
            [TextureOverrideGroup]
            hash = {oldHash}
            run = CommandListOuter
            [CommandListOuter]
            run = CommandListPass
            [CommandListPass]
            if $iris == 9
            handling = skip
            drawindexed = auto
            else if $iris == 4
            run = CommandListOtherPass
            endif
            [CommandListOtherPass]
            handling = skip
            drawindexed = auto
            [CommandListSlice]
            run = CommandListBindSlice
            [CommandListBindSlice]
            ib = ResourceIndices

            """);
        foreach(int first in part.First)
            ini.AppendLine($"[TextureOverrideSlice{first}]\nhash = {oldHash}\nmatch_first_index = {first}\nrun = CommandListSlice");
        var names=new[]{"One","Two","Rig","Uv","Indices"};
        var files=names.Select(n=>new ImportFile(n+(n=="Indices"?".ib":".buf"),()=>new MemoryStream(new byte[24]))).ToArray();
        for(int i=0;i<names.Length;i++)ini.AppendLine($"[Resource{names[i]}]\nfilename = {files[i].Name}");
        ini.AppendLine("format = DXGI_FORMAT_R32_UINT");
        string original=ini.ToString();
        ModManifest Read(string text){
            var description=new ImportFile("pack.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
            var manifest=new ModManifest(description,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
            manifest.ResolveIndexGroups(costume);return manifest;
        }
        var plan=Read(original).Presets(costume,"pack.ini");
        if(plan is not {Incomplete:false} || !plan.Choices.SelectMany(c=>c.Parts).Select(p=>p.Positions.Name).SequenceEqual(["One.buf","Two.buf"]) ||
            !plan.Choices.Single(c=>c.Preset.Default).Parts.Any(p=>p.Positions.Name=="Two.buf"))
            throw new InvalidDataException("Delegated legacy draw lost the author's order or default");
        // Material setup after an unbind leaves only that group's triangles hidden.
        string slice=$"match_first_index = {part.First[0]}\n";
        string HideWith(string command)=>original.Replace(oldHash,part.Ib).Replace(slice+"run = CommandListSlice",
            slice+"ib = null\nrun = "+command);
        foreach(string helper in new[]{@"CommandList\global\ORFix\ORFix",@"CommandList\global\ORFix\NNFix"}){
            var hidden=Read(HideWith(helper)).Presets(costume,"pack.ini");
            if(hidden is not {Incomplete:false} || hidden.Choices.Count!=2 ||
                hidden.Choices.SelectMany(c=>c.Parts).Any(p=>!p.Indices[0].File.IsEmpty() || p.Indices.Skip(1).Any(i=>i.File.IsEmpty())))
                throw new InvalidDataException("Material setup discarded a mesh with an unbound index group");
        }
        if(Read(HideWith(@"CommandList\Other\Draw")).Presets(costume,"pack.ini")!=null)
            throw new InvalidDataException("An unknown draw was accepted as material setup");
        foreach(string altered in new[]{original.Replace("else if $iris == 4","else if $iris == 7"),
            original.Replace("run = CommandListOtherPass","run = CommandListPass"),
            original.Replace($"match_first_index = {part.First[1]}\n",$"match_first_index = {part.First[1]+1}\n")})
            if(!Read(altered).ObjectHashes.Contains(oldHash))
                throw new InvalidDataException("Mapped a partial, recursive or mismatched legacy index group");
    }

    static void CheckComponentDraw(){
        var costume=CharacterCatalog.Current.Costumes.First(c=>c.Components.Any(p=>p.Layout!=null && p.Groups.Length>1));
        var part=costume.Components.First(p=>p.Layout!=null && p.Groups.Length>1);
        var ini=new System.Text.StringBuilder($"""
            [Constants]
            global persist $detail = 0
            [KeyAccessory]
            key = K
            type = cycle
            $detail = 0,1,2,3
            [TextureOverridePosition]
            hash = {part.Position}
            vb0 = ResourcePos
            [TextureOverrideUV]
            hash = {part.Texcoord}
            vb1 = ResourceUV
            [TextureOverrideRig]
            hash = {part.Blend}
            vb1 = ResourceRig
            [TextureOverrideIndices]
            hash = {part.Ib}
            handling = skip
            [CommandListTrim]
            $\TexFx\_1 = 3
            $\TexFx\_2 = 3
            run = CommandList\TexFx\C.1
            if $detail == 2
            $\TexFx\_1 = 3
            run = CommandList\TexFx\Component.0
            endif
            if $detail == 3
            $\TexFx\_1 = 3
            $\TexFx\_2 = 12
            run = CommandList\TexFx\Component
            endif

            """);
        var bytes=Enumerable.Range(0,6).SelectMany(i=>BitConverter.GetBytes((ushort)i)).ToArray();
        var files=new List<ImportFile>();
        void Resource(string label,string file,string layout,byte[] contents){
            ini.AppendLine($"[Resource{label}]\n{layout}\nfilename = {file}");
            files.Add(new(file,()=>new MemoryStream(contents)));
        }
        Resource("Pos","p.buf","stride = 40",new byte[240]);
        Resource("UV","uv.buf","stride = "+part.Layout.UvStride,new byte[6*part.Layout.UvStride]);
        Resource("Rig","w.buf","stride = 32",new byte[192]);
        Resource("Index","trim.ib","format = DXGI_FORMAT_R16_UINT",bytes);
        foreach(int first in part.First){
            ini.AppendLine($"[TextureOverridePart{first}]\nhash = {part.Ib}\nmatch_first_index = {first}\nib = ResourceIndex");
            ini.AppendLine(first==part.First[0]?"if $detail != 1\nrun = CommandListTrim\nendif":"drawindexed = 3, 0, 0");
        }
        var description=new ImportFile("trim.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini.ToString())));
        var manifest=new ModManifest(description,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
        var plan=manifest.StaticLooks(costume,description.Name,new());
        if(plan?.Axes.Length!=1)throw new InvalidDataException("Missing component selector");
        string copied=ini.ToString().Replace("vb0 = ResourcePos","vb0 = ResourceWork")+
            "\n[Constants]\nResourceWork = copy ResourcePos\n[ResourceWork]\n[Present]\nrun = CommandListAnimate\n"+
            "[CommandListAnimate]\nResourceWork = copy cs-u5\n";
        var working=description with {Open=()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(copied))};
        var animated=new ModManifest(working,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase)).StaticLooks(costume,working.Name,new());
        if(animated?.Axes.Length!=1 || !animated.Files.Contains("p.buf") ||
            animated.Select([1]).Single(c=>c.Parts!=null).Parts.Single().Positions is not {InitialPosition:true,UpdatedDuringPlay:true,Name:"p.buf"})
            throw new InvalidDataException("A per-frame vertex update discarded the independent static outfit selector.");
        byte[] Selected(int value)=>plan.Select([value]).Single(c=>c.Parts!=null).Parts.Single().Indices[0].File.Bytes(64);
        if(!Selected(0).SequenceEqual(bytes[6..]) || Selected(1).Length!=0)
            throw new InvalidDataException("Wrong range for a visible or hidden component");
        foreach(int invalid in new[]{2,3}){
            try{Selected(invalid);}catch(InvalidDataException){continue;}
            throw new InvalidDataException("Accepted a stale or out-of-bounds component range");
        }
        string flags=ini.ToString().Replace("if $detail != 1\nrun = CommandListTrim\nendif",
            "if TrimVisible\ndrawindexed=3,0,0\nendif\nif $TrimVisible\ndrawindexed=3,3,0\nendif\nif $detail == 1\ndrawindexed=0\nendif");
        var toggled=description with {Open=()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(flags))};
        var inferred=new ModManifest(toggled,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase)).StaticLooks(costume,toggled.Name,new());
        var axis=Array.FindIndex(inferred?.Axes??[],a=>a.Caption=="$TrimVisible");
        if(axis<0)throw new InvalidDataException("Missing undeclared shared visibility switch");
        var selected=inferred.Axes.Select(a=>a.Initial).ToArray();
        int IndexBytes()=>inferred.Select(selected).Single(c=>c.Parts!=null).Parts.Single().Indices[0].File.Bytes(64).Length;
        if(IndexBytes()!=bytes.Length)throw new InvalidDataException("Missing visible triangles");
        selected[axis]=Array.FindIndex(inferred.Axes[axis].Rows,r=>r[0]==0);
        if(IndexBytes()!=0)throw new InvalidDataException("Hidden triangles remained in inferred option");
    }

    static void CheckNestedVisibility(){
        var costume=CharacterCatalog.Current.Costumes.First(c=>c.Components.Any(p=>p.Layout!=null && p.Groups.Length==1));
        var part=costume.Components.First(p=>p.Layout!=null && p.Groups.Length==1);
        var ini=new System.Text.StringBuilder($"""
            [Constants]
            global $mode=0
            global $seen=0
            global $trim=0
            [Present]
            $mode=$seen
            $seen=0
            [KeyLength]
            key=X
            type=cycle
            $trim=0,1
            [TextureOverridePosition]
            hash={part.Position}
            if $mode == 1
            if $trim == 1
            vb0=ResourceLong
            else
            vb0=ResourceShort
            endif
            else
            vb0=ResourceShort
            endif
            [TextureOverrideRig]
            hash={part.Blend}
            vb1=ResourceRig
            [TextureOverrideUv]
            hash={part.Texcoord}
            vb1=ResourceUV
            [TextureOverrideSkip]
            hash={part.Ib}
            handling=skip
            [TextureOverrideSurface]
            hash={part.Ib}
            match_first_index={part.First[0]}
            $seen=1
            ib=ResourceIndex
            drawindexed=9,0,0

            """);
        var files=new List<ImportFile>();
        foreach(var (name,layout) in new[]{("Long","stride=40"),("Short","stride=40"),("Rig","stride=32"),
            ("UV","stride="+part.Layout.UvStride),("Index","format=R16_UINT")}){
            string file=name+(name=="Index"?".ib":".buf");
            ini.AppendLine($"[Resource{name}]\n{layout}\nfilename={file}");
            files.Add(new(file,()=>new MemoryStream(new byte[name=="Index"?12:120])));
        }
        var source=new ImportFile("outfit.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini.ToString())));
        var mod=new ModManifest(source,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
        var notes=new HashSet<string>();var plan=mod.StaticLooks(costume,source.Name,notes);
        if(plan?.Axes.Length!=2 || plan.Axes[0].Caption!="$mode" || plan.Visible(plan.Axes[1],[0,0]) || !plan.Visible(plan.Axes[1],[1,0]))
            throw new InvalidDataException("Unreachable nested key in ordinary state");
        var off=plan.Select([0,0]).Single(c=>c.Parts!=null).Parts.Single();
        var on=plan.Select([1,1]).Single(c=>c.Parts!=null).Parts.Single();
        if(!off.HiddenInPreview || on.HiddenInPreview || off.Hidden || off.Indices[0].File.Bytes(64).Length!=12 ||
            on.Positions.Name!="Long.buf" || !notes.Any(n=>n.Contains("9 індексів") && n.Contains("6")))
            throw new InvalidDataException("Frame marker, bounded index draw or selected source was lost");
    }

    static void CheckLinkedManifests(){
        static ImportFile Ini(string path,string text)=>new(path,()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
        var costume=CharacterCatalog.Current.Costumes.First(c=>c.Components.Any(p=>p.Layout!=null && p.Groups.Length==1));
        var mesh=costume.Components.First(p=>p.Layout!=null && p.Groups.Length==1);
        var main=Ini(@"sample\one.ini",$$"""
            namespace=LocalA
            [Constants]
            global $shape=7
            [TextureOverrideDraw]
            hash={{mesh.Ib}}
            match_first_index={{mesh.First[0]}}
            ib=ResourceData
            if !$\second\shape
            drawindexed=3,0,0
            else
            drawindexed=3,3,0
            endif
            [ResourceData]
            format=R16_UINT
            filename=face.ib
            """);
        var other=Ini(@"sample\pieces\anything.ini",$$"""
            namespace=Second
            [Constants]
            global $shape=0
            global $marked=0
            [Present]
            post $shape=$marked
            post $marked=0
            [TextureOverrideIndex]
            hash={{mesh.Ib}}
            $marked=1
            handling=skip
            [TextureOverridePoint]
            hash={{mesh.Position}}
            vb0=ResourceData
            [TextureOverrideBlend]
            hash={{mesh.Blend}}
            vb1=ResourceRig
            [TextureOverrideUV]
            hash={{mesh.Texcoord}}
            vb1=ResourceUV
            [ResourceData]
            stride=40
            filename=points.buf
            [ResourceRig]
            stride=32
            filename=rig.buf
            [ResourceUV]
            stride={{mesh.Layout.UvStride}}
            filename=uv.buf
            """);
        var notes=new HashSet<string>();
        var linked=ManifestLinks.Resolve([other,main],notes).Single();
        byte[] triangles=[0,0,1,0,2,0,2,0,1,0,0,0];
        var files=new[]{new ImportFile(@"sample\face.ib",()=>new MemoryStream(triangles))}
            .Concat(new[]{"points.buf","rig.buf","uv.buf"}.Select(n=>new ImportFile(Path.Combine(@"sample\pieces",n),()=>new MemoryStream(new byte[120]))));
        var manifest=new ModManifest(linked.Ini,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
        var plan=manifest.StaticLooks(costume,linked.Ini.Name,notes,linked.Linked);
        if(plan?.Axes.Length!=1 || !string.Equals(plan.Axes[0].Caption,@"$\Second\shape",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Lost or aliased a namespaced form: "+string.Join(", ",plan?.Axes.Select(a=>a.Caption)??[])+" "+string.Join("; ",notes));
        for(int i=0;i<2;i++){
            var part=plan.Select([i]).Single(c=>c.Parts!=null).Parts.Single();
            if(part.HiddenInPreview!=(i==0) || part.Positions.Name!=@"sample\pieces\points.buf" ||
                !part.Indices[0].File.Bytes(16).SequenceEqual(triangles.Skip(i*6).Take(6)))
                throw new InvalidDataException("Cross-file draw range, sibling resource or frame visibility mismatch");
        }
        notes.Clear();
        if(ManifestLinks.Resolve([main],notes).Single().Linked || !notes.Any(n=>n.Contains(@"\second\shape")))
            throw new InvalidDataException("Missing provider was silently accepted");
        var dispatcher=Ini(@"shelf\entry.ini","""
            [TextureOverridePart]
            run=CommandList\wardrobe\sleeves\apply
            ps-t0=Resource\wardrobe\sleeves\color
            [ResourceColor]
            filename=own.dds
            """);
        var provider=Ini(@"shelf\pieces\kit.ini","""
            namespace=Wardrobe\Sleeves
            [CommandListApply]
            ps-t1=ResourceColor
            [ResourceColor]
            filename=authored.dds
            """);
        var merged=ManifestLinks.Resolve([dispatcher,provider],new()).Single();
        var content=ModManifest.ReadIni(merged.Ini).Split('\n').Select(l=>l.Trim()).ToArray();
        var resource=content.Single(l=>l.StartsWith("ps-t0=")).Split('=')[1];
        if(!merged.Linked || !content.Contains("ps-t1="+resource) || !content.Contains("run=CommandListApply",StringComparer.OrdinalIgnoreCase) ||
            content[Array.IndexOf(content,"["+resource+"]")+1]!=@"filename = pieces\authored.dds")
            throw new InvalidDataException("Qualified command or resource selected the dispatcher's local definition.");
        var duplicate=provider with {Name=@"shelf\alternative\kit.ini"};
        if(ManifestLinks.Resolve([dispatcher,provider,duplicate],new()).Any(d=>d.Linked))
            throw new InvalidDataException("Ambiguous sibling command providers were merged.");
    }

    static void CheckComputedMenu(){
        var costume=CharacterCatalog.Current.Costumes.First(c=>c.Components.Any(p=>p.Layout!=null && p.Groups.Length>1));
        var part=costume.Components.First(p=>p.Layout!=null && p.Groups.Length>1);
        var files=new List<ImportFile>();
        var ini=new System.Text.StringBuilder("""
            [Constants]
            global persist $palette = 0
            global persist $trim = 0
            global $resolved = 0
            [Present]
            if $palette == 0
            $resolved = $trim + 0
            else
            $resolved = 4 + $trim
            endif
            [KeySeason]
            key = a
            type = cycle
            $palette = 0,1
            [KeyLength]
            key = b
            type = cycle
            $trim = 0,1

            """);
        void Resource(string label,string name,string layout){
            ini.AppendLine($"[Resource{label}]\n{layout}\nfilename = {name}");
            files.Add(new(name,()=>new MemoryStream(new byte[120])));
        }
        int[] values=[0,1,4,5,7];
        ini.AppendLine($"[TextureOverrideShape]\nhash = {part.Position}\nrun = CommandListShape\n[CommandListShape]");
        foreach(int value in values)ini.AppendLine($"{(value==0?"if":"else if")} $resolved == {value}\nvb0 = ResourceShape{value}");
        ini.AppendLine("endif");
        foreach(int value in values)Resource("Shape"+value,"mesh"+value+".buf","stride = 40");
        files.RemoveAll(f=>f.Name=="mesh7.buf"); // Deliberately unshipped and unreachable.
        ini.AppendLine($"[TextureOverrideWeights]\nhash = {part.Blend}\nvb1 = ResourceWeights\n[TextureOverrideUV]\nhash = {part.Texcoord}\nvb1 = ResourceUV");
        Resource("Weights","rig.buf","stride = 32");Resource("UV","coords.buf","stride = "+part.Layout.UvStride);
        foreach(int index in part.First){
            ini.AppendLine($"[TextureOverridePart{index}]\nhash = {part.Ib}\nmatch_first_index = {index}\nib = ResourcePart{index}");
            Resource("Part"+index,"part"+index+".ib","format = DXGI_FORMAT_R32_UINT");
        }
        var description=new ImportFile("example.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini.ToString())));
        StaticLookPlan Read(out ModManifest manifest){
            manifest=new(description,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
            return manifest.StaticLooks(costume,description.Name,new());
        }
        var plan=Read(out var manifest);
        if(plan?.Axes.Length!=2 || manifest.FileIssues.Count!=0)throw new InvalidDataException("Unreachable state entered the menu");
        foreach(int a in new[]{0,1})foreach(int b in new[]{0,1}){
            var mesh=plan.Select([a,b]).Single(c=>c.Parts!=null).Parts.Single();
            if(mesh.Positions.Name!=$"mesh{4*a+b}.buf")throw new InvalidDataException("Incorrect derived mesh index");
        }
        CheckAssignmentBank(ini.ToString(),costume,part.First[0],files);
        files.RemoveAll(f=>f.Name=="mesh4.buf");
        plan=Read(out manifest);
        if(!manifest.FileIssues.Any(m=>m.Contains("mesh4.buf")))throw new InvalidDataException("Missing active resource was hidden");
        try{plan.Select([1,0]);}catch(InvalidDataException){return;}
        throw new InvalidDataException("Incomplete state was accepted");
    }

    static void CheckAssignmentBank(string shared,Costume costume,int first,List<ImportFile> files){
        shared=shared.ReplaceLineEndings("\n");
        var fixture="""
            [Constants]
            global $bank
            global $selected
            global $resolved
            global $stored = 0
            global $left = 0
            global $right = 1
            [Present]
            if $bank != 0
            $selected = $right
            $resolved = $stored
            else
            $selected = $left
            $resolved = $stored
            endif
            [KeyBank]
            key = b
            type = cycle
            $bank = 0,1
            [KeyLeft]
            key = l
            type = cycle
            $left = 0,1
            [KeyRight]
            key = r
            type = cycle
            $right = 0,1

            """+shared[shared.IndexOf("[TextureOverrideShape]",StringComparison.Ordinal)..].Replace($"ib = ResourcePart{first}\n",
                $"ib = ResourcePart{first}\nif $selected == 0\n$stored = 4\nelse\n$stored = 5\nendif\n");
        StaticLookPlan Read(string text){
            var src=new ImportFile("other.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
            return new ModManifest(src,files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase)).StaticLooks(costume,src.Name,new());
        }
        var plan=Read(fixture)??throw new InvalidDataException("Missing indirect outfit table");
        var rows=plan.Axes.Select(a=>a.Initial).ToArray();
        int Axis(string variable)=>Array.FindIndex(plan.Axes,a=>a.Variables.Contains(variable));
        foreach(int bank in new[]{0,1}){
            rows[Axis("$bank")]=bank;
            string active=bank==0?"$left":"$right",inactive=bank==0?"$right":"$left";
            if(!plan.Visible(plan.Axes[Axis(active)],rows) || plan.Visible(plan.Axes[Axis(inactive)],rows))
                throw new InvalidDataException("Preset bank exposed controls from a different row");
            foreach(int detail in new[]{0,1}){
                rows[Axis(active)]=detail;
                if(plan.Select(rows).Single(c=>c.Parts!=null).Parts.Single().Positions.Name!=$"mesh{4+detail}.buf")
                    throw new InvalidDataException("Detail feedback did not reach the rendered mesh");
            }
        }
        if(Read(fixture+"\n[CommandListExtra]\n$stored = time\n")!=null)
            throw new InvalidDataException("Accepted an unknown writer of a preset field");
    }
}
