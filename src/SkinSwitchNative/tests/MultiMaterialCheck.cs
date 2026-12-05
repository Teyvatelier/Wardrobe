using System.IO.Compression;
using SkinSwitchNative;

internal static class MultiMaterialCheck {
    // Open a copy of a previously compiled card through the same builder used by
    // the editor, then upgrade an already active installation in a disposable game.
    internal static void Upgrade(string stock,string existing,string cardId,bool transparency=false,bool streamedAtlas=false){
        var temp=Directory.CreateTempSubdirectory("wardrobe-material-upgrade-");
        try{
            var previous=new WardrobeLibrary(existing);var previousShelf=new OutfitShelf(previous);
            var card=previousShelf.Read(cardId);var old=previous.Get(card.Current);
            var shelfLibrary=new WardrobeLibrary(Path.Combine(temp.FullName,"library"));var shelf=new OutfitShelf(shelfLibrary);
            void CopyFiles(string source,string target){
                Directory.CreateDirectory(target);
                foreach(string file in Directory.GetFiles(source))File.Copy(file,Path.Combine(target,Path.GetFileName(file)));
            }
            CopyFiles(Path.GetDirectoryName(previousShelf.Source(card)),Path.GetDirectoryName(shelf.Source(card)));
            CopyFiles(previous.Folder(old.Id),shelfLibrary.Folder(old.Id));
            var work=new WardrobeLibrary(Path.Combine(shelfLibrary.Root,"review"));var package=shelf.Open(card);
            using var builder=new BuilderSession(package,card.Character,card.Preferred,null,card,old.Recipe,stock,work);
            var (preview,_,_)=builder.Prepare(old.Recipe,default);using var image=preview;
            if(image==null || WardrobeLibrary.SameResources(old,builder.Prepared))throw new Exception("Expected recompilation of the old material layout");
            var game=temp.CreateSubdirectory("game").FullName;
            File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var files=old.Textures.Concat(builder.Prepared.Textures).Select(t=>Profile.ByName[t.Slot].File)
                .Concat(Profile.Current.Files.Keys.Where(f=>f.EndsWith(Profile.Index))).Distinct().ToArray();
            foreach(string rel in files){
                string target=Path.Combine(game,"GenshinImpact_Data",rel);Directory.CreateDirectory(Path.GetDirectoryName(target));
                string backup=Path.Combine(stock,".skinswitch-native","original",rel);
                File.Copy(File.Exists(backup)?backup:Path.Combine(stock,"GenshinImpact_Data",rel),target);
                File.SetAttributes(target,FileAttributes.Normal);
            }
            var install=new Installation(game,shelfLibrary,()=>false);install.Apply("enable",old.Id);
            var updated=shelf.Save(card,card.Id,package,card.Preferred,card.Manual,card.Title,card.Saved,old.Recipe,work,builder.Prepared,
                install,id=>install.Apply("enable",id));
            var member=shelfLibrary.Get(updated.Current);
            if(member.Id==old.Id || !old.Recipe.Same(member.Recipe) || install.Current().Enabled[card.Character]!=member.Id)
                throw new Exception("Active outfit did not switch to the rebuilt recipe");
            if(transparency){
                if(member.TransparentSurfaces is not {Length:>0})
                    throw new Exception("Rebuilt card has no transparent renderer");
                TransparencyCheck.Installed(game,shelfLibrary,member.Character);
            }else if(streamedAtlas)CheckStreamedAtlases(game,old,member,previous,shelfLibrary);
            else CheckNativeTextures(game,temp.FullName,old,member,previous,shelfLibrary);
            WardrobeCheck.VerifyInstance(game,shelfLibrary,member);install.Apply("disable",member.Id);
            if(files.Any(rel=>Files.Hash(Path.Combine(game,"GenshinImpact_Data",rel))!=Profile.Current.Files[rel]))throw new Exception("Restore failed");
            Console.WriteLine("PASS active card rebuilt from its saved archive, recipe preserved, game indices verified, originals restored.");

        }finally{temp.Delete(true);}
    }
    static void CheckStreamedAtlases(string game,Skin old,Skin member,WardrobeLibrary previous,WardrobeLibrary current){
        int checkedMaps=0;
        foreach(var map in member.Textures){
            var slot=Profile.ByName[map.Slot];
            if(slot.Binding!=null || slot.Aliases.Length==0 || !old.Textures.Any(t=>t.Slot==map.Slot && t.Sha!=map.Sha))continue;
            using var original=new MemoryStream(NativeTextures.OriginalDds(game,slot.Name));
            var expected=NativeTextures.DdsHeader(original);
            var before=Read(previous,old);var after=Read(current,member);
            (byte[] Raw,int Offset,int W,int H,int Levels,int Format) Read(WardrobeLibrary library,Skin skin){
                var bundle=BlbProbe.Inspect(Path.Combine(library.Folder(skin.Id),slot.Name+".blk"));
                var raw=BlbProbe.Extract(bundle);
                var tex=SerializedProbe.Objects(raw).Single(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==slot.Name);
                int f=tex.Offset+4+((BitConverter.ToInt32(raw,tex.Offset)+3)&~3);
                int Field(int i)=>BitConverter.ToInt32(raw,f+i);
                if(Field(88)!=bundle.Nodes[1].Size)throw new Exception("Invalid stream size: "+slot.Name);
                return(raw,bundle.Nodes[1].Offset,Field(8),Field(12),Field(24),Field(20));
            }
            if((after.W,after.H,after.Levels,after.Format)!=(expected.Width,expected.Height,expected.Levels,expected.Format) ||
                after.Raw.Length-after.Offset!=TextureMipChain.Bc7Size(after.W,after.H,after.Levels))
                throw new Exception("Atlas does not fit its streamed resource: "+slot.Name);
            // Compare matching UVs on the original rectangular atlas and its installed square image.
            var src=PreviewTexture.Decode(before.Raw,before.Offset,before.Raw.Length-before.Offset,before.W,before.H,before.Levels,default,before.Format,512);
            var dst=PreviewTexture.Decode(after.Raw,after.Offset,after.Raw.Length-after.Offset,after.W,after.H,after.Levels,default,after.Format,512);
            long error=0;int count=0;
            for(int y=0;y<64;y++)for(int x=0;x<64;x++){
                int Pixel(PreviewTexture img)=>img.Pixels[((2*y+1)*img.Height/128)*img.Width+(2*x+1)*img.Width/128];
                int a=Pixel(src),b=Pixel(dst);
                for(int c=0;c<32;c+=8){error+=Math.Abs((byte)(a>>c)-(byte)(b>>c));count++;}
            }
            if(error>count*10L)throw new Exception("Atlas lost color or material data at matching UVs: "+slot.Name);
            Console.WriteLine($"{slot.Name}: {before.W}x{before.H} -> {after.W}x{after.H}, {after.Levels} mips, mean channel difference {(double)error/count:F2}");
            checkedMaps++;
        }
        if(checkedMaps==0)throw new Exception("No converted streamed atlas exercised");
    }
    static void CheckNativeTextures(string game,string temp,Skin old,Skin member,WardrobeLibrary previous,WardrobeLibrary shelfLibrary){
        if(member.Textures.Any(t=>Profile.ByName[t.Slot].Binding!=null))throw new Exception("Saved outfit did not switch to native texture slots");
        foreach(var tex in member.Textures.Where(t=>old.Textures.Any(v=>v.Slot==t.Slot) && Profile.ByName[t.Slot].Aliases.Length>0)){
            var slot=Profile.ByName[tex.Slot];string file=Path.Combine(temp,"stock.blk");
            using(var stream=File.OpenRead(Path.Combine(game,".skinswitch-native","original",slot.File))){
                stream.Position=slot.Offset;var entry=new byte[slot.Length];stream.ReadExactly(entry);File.WriteAllBytes(file,entry);
            }
            var template=BlbProbe.Inspect(file);var stockBytes=BlbProbe.Extract(template);
            var oldBundle=BlbProbe.Inspect(Path.Combine(previous.Folder(old.Id),tex.Slot+".blk"));
            var before=BlbProbe.Extract(oldBundle);var obj=SerializedProbe.Objects(before).Single(o=>o.ClassID==28);
            int f=obj.Offset+4+((BitConverter.ToInt32(before,obj.Offset)+3)&~3);
            int Field(byte[] bytes,int i)=>BitConverter.ToInt32(bytes,f+i);
            int sw=Field(before,8),sh=Field(before,12),w=Field(stockBytes,8),h=Field(stockBytes,12);
            if(Field(before,20)!=4 || sw<=w && sh<=h)continue;
            var converted=BlbProbe.Inspect(Path.Combine(shelfLibrary.Folder(member.Id),tex.Slot+".blk"));
            var after=BlbProbe.Extract(converted);
            if(!after.AsSpan(0,template.Nodes[0].Size).SequenceEqual(stockBytes.AsSpan(0,template.Nodes[0].Size)) ||
                !converted.RawSizes.SequenceEqual(template.RawSizes))throw new Exception("Changed original streamed Texture2D layout");
            int levels=Field(after,24),src=oldBundle.Nodes[1].Offset,dst=converted.Nodes[1].Offset,remain=Field(before,24);
            for(int mip=0;mip<levels;mip++,w=Math.Max(1,w/2),h=Math.Max(1,h/2)){
                while(remain>1 && (sw>w || sh>h)){src+=sw*sh*4;sw=Math.Max(1,sw/2);sh=Math.Max(1,sh/2);remain--;}
                var decoded=PreviewTexture.Decode(after,dst,TextureMipChain.Bc7Size(w,h,1),w,h,1,default,25,8192);
                if(sw==w && sh==h){
                    long error=0;var expected=PreviewTexture.Decode(before,src,w*h*4,w,h,1,default,4,8192);
                    for(int p=0;p<w*h;p++)for(int c=0;c<4;c++)
                        error+=Math.Abs((int)(byte)(decoded.Pixels[p]>>(8*c))-(byte)(expected.Pixels[p]>>(8*c)));
                    // At distance a 4x4 block covers several materials. Retain a
                    // stricter bound on the full-resolution color and mask.
                    int tolerance=mip==0?1:4;
                    if(error>4L*w*h*tolerance)throw new Exception($"Decoded {tex.Slot} mip {mip} differs from the source");
                }
                dst+=TextureMipChain.Bc7Size(w,h,1);
            }
            if(dst!=after.Length)throw new Exception("Incomplete BC7 mip chain");
        }
    }
    internal static void SharedSurfaces(string path,string game=null){
        using var source=new ImportSource(path);
        using var zip=ZipFile.OpenRead(path);
        // Exercise both streamed and mixed catalog routes using unrelated file names.
        // A third consumer without a mesh must prevent a partial atlas replacement.
        foreach(var (character,front,back,complete) in new[]{("Skirk","FrontHair","BackHair",true),
            ("Flins","Bangs","Body",true),("Aino","Bangs","Body",false)}){
            var costume=CharacterCatalog.Current.Costumes.Single(c=>c.Id==character);
            var lines=new List<string>();var resources=new List<string>();var files=new List<ImportFile>();
            var frontBindings=new HashSet<string>();
            string FileResource(string extension,Func<Stream> open,string properties=""){
                string id="Resource"+files.Count,name=files.Count+extension;
                files.Add(new(name,open));resources.Add($"[{id}]\nfilename={name}\n"+properties);return id;
            }
            foreach(var name in new[]{front,back}){
                var component=costume.Components.Single(c=>c.Name==name);
                foreach(var (hash,key,stride) in new[]{(component.Position,"vb0",40),(component.Blend,"vb1",32),(component.Texcoord,"vb1",component.Layout.UvStride)}){
                    var vb=FileResource(".buf",()=>new MemoryStream(new byte[3*stride]),"stride="+stride);
                    lines.Add($"[TextureOverride{hash}]\nhash={hash}\n{key}={vb}");
                }
                var ib=FileResource(".ib",()=>new MemoryStream(new byte[]{0,0,1,0,2,0}),"format=R16_UINT");
                lines.Add($"[TextureOverride{component.Ib}]\nhash={component.Ib}\nhandling=skip");
                lines.Add($"[TextureOverride{component.Ib}A]\nhash={component.Ib}\nmatch_first_index=0\nib={ib}");
                foreach(var map in component.Materials.Where(m=>m.Group==component.Groups[0])){
                    string original=(name==front?"LaumaBangsA":"LaumaBodyA")+map.Kind+".dds";
                    var entry=zip.Entries.Single(e=>e.Name==original);
                    var resource=FileResource(".dds",entry.Open);
                    lines.Add(@"Resource\GIMI\"+map.Kind+"=ref "+resource);
                    if(name==front)frontBindings.Add(lines[^1]);
                }
                lines.Add("drawindexed=3,0,0");
            }
            var ini=System.Text.Encoding.UTF8.GetBytes(string.Join("\n",lines.Concat(resources)));
            var manifest=new ModManifest(new("entry.ini",()=>new MemoryStream(ini)),files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase));
            var atlases=new List<ImportFile>();var parts=new List<PartFiles>();int conflicts=0;
            manifest.Bind(costume,(file,_)=>{if(file.Sources!=null && file.Name.StartsWith("__atlas_"))atlases.Add(file);},
                (_,part)=>parts.Add(part),_=>{},(_,_)=>conflicts++);
            if(complete){
                if(conflicts!=0 || atlases.Count!=3 || atlases.Any(a=>a.Sources.Length!=2) || parts.Count!=2)
                    throw new Exception("Shared material was not resolved for "+character);
            }else if(conflicts==0 || atlases.Count!=0)throw new Exception("An unbound material consumer was missed.");
            if(game!=null){
                // One draw inherits every stock channel. The other still binds
                // the authored DDS files to the same native material.
                var inherited=System.Text.Encoding.UTF8.GetBytes(string.Join("\n",lines.Where(l=>!frontBindings.Contains(l)).Concat(resources)));
                var stock=new ModManifest(new("inherited.ini",()=>new MemoryStream(inherited)),files.ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase),gameRoot:game);
                atlases.Clear();parts.Clear();
                stock.Bind(costume,(file,_)=>{if(file.IsAtlas)atlases.Add(file);},(_,part)=>parts.Add(part),_=>{},(_,_)=>{});
                if(complete){
                    if(atlases.Count!=3 || atlases.Any(f=>f.Sources.Length!=1))throw new Exception("Lost inherited material for "+character);
                    if(parts.Select(p=>Convert.ToHexString(p.Uvs.Bytes(4096).AsSpan(4,8))).Distinct().Count()!=2)
                        throw new Exception("Both draws use the same atlas UVs for "+character);
                }else if(atlases.Count!=0)throw new Exception("Repacked a shared slot with an unaccounted renderer.");
            }
        }
        byte[] Read(string name){
            using var input=zip.Entries.Single(e=>e.Name==name).Open();using var copy=new MemoryStream();
            input.CopyTo(copy);return copy.ToArray();
        }
        var looks=new ImportLooks(source.Title,source.Choices);
        var axes=looks.Current().Options;
        if(!axes.Select(a=>a.Labels.Length).SequenceEqual(new[]{4,4,2}) || source.Other.Count!=0 || source.MaterialConflictCharacters.Count!=0)
            throw new Exception("Missing independent outfit settings or unresolved maps.");
        var top=new[]{(415449,10152),(425601,13710),(439311,20772),(460083,24588)};
        var bottom=new[]{(0,0),(353634,4488),(358122,43266),(401388,14061)};
        var sourceIndices=Read("LaumaBodyB.ib");var sourcePositions=Read("LaumaBodyPosition.buf");
        foreach(var look in looks.All().Where(l=>l.Options[2].Index==0)){
            var body=look.Items.Single(c=>c.Parts!=null).Parts.Single(p=>p.Layout.Name=="Body");
            var packed=body.Positions.Bytes(40<<20);var indices=body.Indices[1].File.Bytes(16<<20);
            int at=0;
            foreach(var (first,count) in new[]{(0,353634),bottom[look.Options[1].Index],top[look.Options[0].Index]}){
                for(int i=0;i<count;i++,at+=4){
                    int old=BitConverter.ToInt32(sourceIndices,4*(first+i)),next=BitConverter.ToInt32(indices,at);
                    if(!sourcePositions.AsSpan(old*40,40).SequenceEqual(packed.AsSpan(next*40,40)))throw new Exception("Wrong body triangle in "+look.Title);
                }
            }
            if(at!=indices.Length || body.Indices[0].File.Bytes(16<<20).Length!=16680*4 || !body.Indices[2].File.IsEmpty())
                throw new Exception("Wrong visible groups in "+look.Title);
        }
        for(int color=0;color<2;color++){
            looks.Select(axes[2].Key,color);
            var items=looks.Current().Items;
            var parts=items.Single(c=>c.Parts!=null).Parts;
            foreach(var (mesh,prefix,group,letter) in new[]{("Body","LaumaBody",0,"A"),("Body","LaumaBody",1,"B"),
                ("Bang","LaumaBangs",0,"A"),("Eff_Hair","LaumaHorns",0,"A")}){
                var part=parts.Single(p=>p.Layout.Name==mesh);
                var original=Read(prefix+letter+".ib");var remapped=part.Indices[group].File.Bytes(16<<20);
                var oldUv=Read(prefix+"Texcoord.buf");var newUv=part.Uvs.Bytes(24<<20);
                foreach(string kind in letter=="A" && mesh!="Eff_Hair"?new[]{"Diffuse","LightMap","NormalMap"}:new[]{"Diffuse","LightMap"}){
                    string name=prefix+letter+kind+(letter=="B" && kind=="Diffuse" && color==1?"1":"")+".dds";
                    var atlas=items.Single(c=>c.Sources?.Any(s=>Path.GetFileName(s)==name)==true);
                    using var originalMap=new MemoryStream(Read(name));using var atlasMap=atlas.Open();
                    var before=NativeTextures.ReadDds(originalMap,out int w,out int h,out _,out int originalFormat);
                    var after=NativeTextures.ReadDds(atlasMap,out int aw,out int ah,out _,out int format);
                    if(format!=25 || originalFormat!=25)throw new Exception("Lost BC7 blocks for "+name);
                    int Block(byte[] uvs,int vertex,int width,int height){
                        int at=part.Layout.UvStride*vertex+4;
                        int x=Math.Clamp((int)(BitConverter.ToSingle(uvs,at)*width),0,width-1);
                        int y=Math.Clamp((int)(BitConverter.ToSingle(uvs,at+4)*height),0,height-1);
                        return 16*((y/4)*(width/4)+x/4);
                    }
                    for(int i=0;i<Math.Min(6000,original.Length/4);i+=13){
                        int v=BitConverter.ToInt32(original,i*4),mapped=BitConverter.ToInt32(remapped,i*4);
                        if(!before.AsSpan(Block(oldUv,v,w,h),16).SequenceEqual(after.AsSpan(Block(newUv,mapped,aw,ah),16)))
                            throw new Exception("Triangle samples the wrong BC7 block in "+name);
                    }
                }
            }
        }
        Console.WriteLine("PASS all 16 geometry combinations, both colors and source BC7 blocks across four submeshes and their material channels.");
    }

    // Regression fixture with independent index buffers, a disabled group, and a
    // switch that replaces both an index range and the material used to draw it.
    internal static void Run(string path){
        static void Check(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
        using var input=new ImportSource(path);
        using var zip=ZipFile.OpenRead(path);
        byte[] Source(string name){
            using var src=zip.Entries.Single(e=>e.Name==name).Open();using var dst=new MemoryStream();
            src.CopyTo(dst);return dst.ToArray();
        }
        var looks=new ImportLooks(input.Title,input.Choices).All().ToArray();
        Check(looks.Length==2 && input.IncompletePresetCharacters.Count==0,"Expected both stockings states");
        Check(input.Other.Count==1 && Path.GetFileName(input.Other[0])=="OutfitOutlineMap.dds","Wrong omitted maps");
        var pos=Source("Position.buf");var uv=Source("Texcoord.buf");
        for(int state=0;state<2;state++){
            var items=looks[state].Items;
            var part=items.Single(c=>c.Parts!=null).Parts.Single();
            var packedPos=part.Positions.Bytes(40<<20);var packedUv=part.Uvs.Bytes(32<<20);
            var counts=new[]{154014,1608,6714,state==0?6975:2136};
            var names=new[]{"Body","Neck","Skin",state==0?"Legs":"Stockings"};
            var maps=new[]{"Outfit","BarbaraBody","Skin",state==0?"Skin":"Stockings"};
            var indices=part.Indices[1].File.Bytes(16<<20);int first=0;
            Check(part.Indices.Length==3 && part.Indices[0].File.Bytes(16<<20).Length==4*10251 &&
                part.Indices[2].File.Bytes(16<<20).Length==0 && indices.Length==4*counts.Sum(),"Incorrect draw ranges");
            var samples=new List<(int Original,int Packed,string Map)>();
            for(int d=0;d<names.Length;d++){
                var original=Source(names[d]+".ib");
                for(int i=0;i<counts[d];i++){
                    int v=BitConverter.ToInt32(original,4*i),mapped=BitConverter.ToInt32(indices,4*(first+i));
                    Check(packedPos.AsSpan(40*mapped,40).SequenceEqual(pos.AsSpan(40*v,40)),"Lost or reordered triangle in "+names[d]);
                    if(i%241==0)samples.Add((v,mapped,maps[d]));
                }
                first+=counts[d];
            }
            foreach(string kind in new[]{"Diffuse","LightMap"}){
                var map=items.Single(c=>c.Sources!=null && c.Sources[0].EndsWith(kind+".dds"));
                Check(map.Slot.Binding==null && map.Slot.Aliases.Contains("BarbaraBody"+kind),
                    "The only visible body surface should use the original streamed "+kind+" texture.");
                using var file=map.Open();var atlas=NativeTextures.ReadDds(file,out int w,out int h,out _,out int format);
                Check(format==4,"Expected RGBA atlas");
                foreach(var group in samples.GroupBy(s=>s.Map)){
                    using var stream=new MemoryStream(Source(group.Key+kind+".dds"));
                    var src=NativeTextures.ReadDds(stream,out int sw,out int sh,out _,out int fmt);
                    var surface=PreviewTexture.Decode(src,0,src.Length,sw,sh,1,default,fmt,8192);
                    int Pixel(byte[] coords,int id,int axis,int extent)=>Math.Clamp((int)(BitConverter.ToSingle(coords,id*20+4+axis*4)*extent),0,extent-1);
                    foreach(var (v,m,_) in group){
                        int u=Pixel(uv,v,0,sw),t=Pixel(uv,v,1,sh),x=Pixel(packedUv,m,0,w),y=Pixel(packedUv,m,1,h);
                        int a=4*(y*w+x),actual=atlas[a+3]<<24|atlas[a]<<16|atlas[a+1]<<8|atlas[a+2];
                        Check(actual==surface.Pixels[t*sw+u],"Wrong material pixel on "+group.Key+kind);
                    }
                }
            }
        }
        var legacy=Source("BarbaraHeadLightMap.dds");
        using(var stream=new MemoryStream(legacy)){
            var rgba=NativeTextures.ReadDds(stream,out _,out _,out _,out int fmt);
            Check(fmt==4 && rgba.Length==legacy.Length-128,"Legacy BGRA size");
            for(int i=0;i<rgba.Length;i+=4)Check(rgba[i]==legacy[130+i] && rgba[i+1]==legacy[129+i] &&
                rgba[i+2]==legacy[128+i] && rgba[i+3]==legacy[131+i],"Legacy BGRA channel order");
        }
        // Reuse the final head triangle in the formerly hidden dress group with its
        // own material. Direct replacement must no longer overwrite the shared slot.
        var description=zip.Entries.Single(e=>e.Name.EndsWith(".ini"));
        using var reader=new StreamReader(description.Open());
        string originalIni=reader.ReadToEnd();
        string ini=originalIni.Replace("drawindexed = 10251,","run = CommandList\\TexFx\\T\ndrawindexed = 0, 1080, -3\ndrawindexed = 10248, 0, 0\ndrawindexed = 10248,")
            .Replace("match_first_index = 46248","match_first_index = 46248\nib = ResourceHeadIB\nps-t0 = ResourceStockingsDiffuse\nps-t1 = ResourceStockingsLightMap\ndrawindexed = 3, 10248, 0");
        var resources=zip.Entries.Where(e=>e.Name.Length>0).Select(e=>new ImportFile(e.FullName.Replace('/','\\'),e.Open)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
        var metadata=new ImportFile(description.FullName.Replace('/','\\'),()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini)));
        var manifest=new ModManifest(metadata,resources);
        var plan=manifest.Presets(manifest.Detect().Single(),metadata.Name);
        Check(plan!=null && !plan.Incomplete && plan.Choices.Count(c=>c.Sources!=null)==4 &&
            plan.Choices.Where(c=>c.Sources!=null).All(c=>c.Slot.Binding!=null),"Distinct visible materials sharing a texture must stay isolated.");
        Check(plan.Choices.Where(c=>c.Parts!=null).SelectMany(c=>c.Parts).All(p=>p.Indices[0].File.Bytes(1<<20).Length==4*10248),
            "An identical draw must not double the native triangle count.");
        // A spare file can name the private material even when the draw supplies its
        // atlas through the original streamed texture. Exercise the filename fallback too.
        var originalManifest=new ModManifest(metadata with {Open=()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(originalIni))},resources);
        var costume=originalManifest.Detect().Single();
        originalManifest.Presets(costume,metadata.Name);
        var streams=looks[0].Items.Where(c=>c.Sources!=null && c.Slot.Binding==null).Select(c=>c.Slot.Name).ToHashSet();
        var property=originalManifest.BoundMaterials.Select(p=>p.Slot).First(s=>s.Binding!=null && streams.Contains(s.Binding.Template));
        string stem=property.Aliases.First(a=>Profile.NamedSlots(a,costume.Character) is [var slot] && slot.Name==property.Name);
        string spare=Path.Combine(Path.GetDirectoryName(metadata.Name)??"",stem+".dds").Replace('\\','/');
        var temp=Directory.CreateTempSubdirectory("wardrobe-unused-material-");
        try{
            string copy=Path.Combine(temp.FullName,"fixture.zip");File.Copy(path,copy);
            using(var changed=ZipFile.Open(copy,ZipArchiveMode.Update)){
                Check(changed.GetEntry(spare)==null,"Expected a loose fallback alongside the manifest.");
                using var data=changed.CreateEntry(spare).Open();data.Write(legacy);
            }
            using var imported=new ImportSource(copy);
            var variants=new ImportLooks(imported.Title,imported.Choices).All().ToArray();
            Check(variants.Length==looks.Length && variants.All(l=>l.Error==null &&
                l.Items.Any(c=>c.Slot.Name==property.Binding.Template && c.Sources!=null) &&
                !l.Items.Any(c=>c.Slot.Name==property.Name)),"An unused named texture replaced the authored atlas.");
        }finally{temp.Delete(true);}
        Console.WriteLine("PASS both authored states, triangle and pixel correspondence, native body texture slots, isolated competing material, BGRA channels and omitted outline.");
    }
}
