using SkinSwitchNative;
using System.Drawing.Imaging;
using System.Numerics;

internal static class TransparencyCheck {
    static void Require(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    internal static void Installed(string game,WardrobeLibrary library,string character){
        var installation=new Installation(game,library);
        Require(!installation.Pending,"Installation has an unfinished transaction");
        var skin=library.Get(installation.Current().Enabled[character]);
        var scratch=Directory.CreateTempSubdirectory("wardrobe-active-surfaces-");
        try{
            NativeTextures.Init(scratch.FullName);
            WardrobeCheck.VerifyInstance(game,library,skin);
            string data=Path.Combine(game,"GenshinImpact_Data");
            var layers=skin.TransparentSurfaces??[];
            var hosts=skin.Textures.SelectMany(t=>TransparencyCatalog.Current.Routes.GetValueOrDefault(t.Slot)??[]).Concat(layers.Select(l=>l.Prefab)).Distinct();
            foreach(bool persistent in new[]{false,true}){
                string directory=persistent?"Persistent":"StreamingAssets";
                var index=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(data,directory,Profile.Index)));
                foreach(string host in hosts){
                    var slot=Profile.ByName[host];var record=skin.Textures.SingleOrDefault(t=>t.Slot==host);
                    int field=(persistent?slot.Persistent:slot.Streaming)[0];
                    int offset=BitConverter.ToInt32(index,field+4),extent=BitConverter.ToInt32(index,field+8);
                    Require(extent==(record?.Extent??slot.Extent),"Unexpected renderer extent in "+directory);
                    byte[] bytes=new byte[record==null?slot.Length:new FileInfo(Path.Combine(library.Folder(skin.Id),host+".blk")).Length];
                    using(var input=File.OpenRead(Path.Combine(data,slot.File))){input.Position=offset;input.ReadExactly(bytes);}
                    Require(Files.Hash(bytes)==(record?.Sha??slot.Sha),"Unexpected renderer bytes in "+directory);
                    Console.WriteLine($"{directory}: {host} {(record==null?"stock":"replaced")} at offset {offset}");
                    foreach(var layer in layers.Where(l=>l.Prefab==host)){
                        string file=Path.Combine(scratch.FullName,"renderer.blk");File.WriteAllBytes(file,bytes);
                        var bundle=BlbProbe.Inspect(file);var materialFile=new MaterialObjects(BlbProbe.Extract(bundle));
                        var tex=materialFile.Objects.Single(t=>t.ID==layer.TextureId&&t.ClassID==28);
                        var image=TransparentPrefab.Preview(materialFile.Raw,tex,bundle,default);
                        int translucent=image.Pixels.Count(p=>(uint)p>>24 is >0 and <255);
                        Console.WriteLine($"  group {layer.Group} -> {layer.Extra}, {translucent}/{image.Pixels.Length} semitransparent pixels in the decoded texture");
                    }
                }
            }
            Console.WriteLine($"Active {character}: {skin.Id}, {layers.Length} transparent layer(s)");
        }finally{scratch.Delete(true);}
    }
    static void CheckMaskEdges(){
        var pixels=new int[19*17];
        pixels[7*19+7]=pixels[16*19+18]=0xff0000;
        var hit=SurfaceMasks.Coverage(new(19,17,pixels));
        Vector2 UV(float x,float y)=>new(x/19,y/17);
        bool Spot(float x,float y){var p=UV(x,y);return hit(p,p,p);}
        Require(!Spot(3.5f,3.5f),"An opaque triangle inherited a nearby tile's transparent texel");
        Require(Spot(7.5f,7.5f) && Spot(6.5f,7.5f),"A transparent texel or its sampling margin was omitted");
        Require(Spot(0,0) && Spot(19,17),"Lost opacity where the atlas wraps");
        Require(hit(UV(2,2),UV(17,3),UV(4,15)),"A triangle crossing the interior of the mask was skipped");
    }
    internal static void Run(string game,string archive,string mode,string output){
        CheckMaskEdges();
        var scratch=Directory.CreateTempSubdirectory("wardrobe-transparency-test-");
        try{
            using var source=new ImportSource(archive,gameRoot:game);
            var looks=new ImportLooks(source.Title,source.Choices);
            var spec=mode.Split(':');
            byte? uniform=spec.Length>=2 && spec[0]=="uniform"?byte.Parse(spec[1]):null;
            bool selected=spec.Length==(uniform.HasValue?3:2);
            var look=selected?looks.All().ElementAt(int.Parse(spec[^1])):looks.Current();
            var library=new WardrobeLibrary(scratch.FullName);
            var (skin,notes)=library.Import(game,look.Title,look.Items,true,source.Report(look.Items));
            var layers=skin.TransparentSurfaces??[];
            var scene=PreviewScene.Load(library,skin,game,default);
            Require((layers.Length>0)==(spec[0]=="masked" || uniform.HasValue),"Unexpected transparent geometry: "+string.Join(", ",notes));
            if(layers.Length==0){
                Require(scene.Parts.All(p=>!p.Transparent)&&!skin.Textures.Any(t=>TransparencyCatalog.Current.Prefabs.Any(s=>s.Name==t.Slot)),"Opaque outfit acquired a transparent pass");
                Console.WriteLine("PASS opaque control "+skin.Title);return;
            }
            foreach(var layer in layers){
                var part=look.Items.Single(c=>c.Slot.Name==layer.Mesh).Parts.Single(p=>p.Layout.ObjectId==layer.ObjectId);
                Require(layer.ExistingGroup && layer.Extra<part.Indices.Length,"Fabric moved beyond the game's native draws");
                var routed=SurfaceMasks.Split(layer.Mesh,part,[],[],default);
                var original=Triangles(part.Indices[layer.Group]);
                var restored=Triangles(routed.Indices[layer.Group]);
                if(layer.Extra!=layer.Group){
                    Require(part.Indices[layer.Extra].File.IsEmpty(),"An occupied material was overwritten");
                    restored=restored.Concat(Triangles(routed.Indices[layer.Extra]));
                }
                Require(original.Order().SequenceEqual(restored.Order()),"A source triangle was lost, duplicated or rewound");
                foreach(var hostName in TransparencyCatalog.Current.Routes[layer.Mesh]){
                    var host=Profile.ByName[hostName];Require(!skin.Textures.Any(t=>t.Slot==hostName),"Stock renderer was replaced");
                    string input=Path.Combine(game,".skinswitch-native","original",host.File);
                    using var stock=File.OpenRead(File.Exists(input)?input:Path.Combine(game,"GenshinImpact_Data",host.File));
                    byte[] content=new byte[host.Length];stock.Position=host.Offset;stock.ReadExactly(content);
                    string tmp=Path.Combine(scratch.FullName,"stock-renderer.blk");File.WriteAllBytes(tmp,content);
                    var model=new MaterialObjects(BlbProbe.Extract(BlbProbe.Inspect(tmp)));int matches=0;
                    foreach(var renderer in model.Objects.Where(o=>o.ClassID==137)){
                        var row=model.Bytes(renderer);int count=MaterialObjects.I(row,80);
                        if(count<=layer.Extra || row.Length<160+12*count || MaterialObjects.L(row,152+12*count)!=layer.ObjectId)continue;
                        Require(count==part.Indices.Length,"Renderer draw count changed");int p=84+12*layer.Extra;
                        var target=TransparencyCatalog.Current.MaterialTargets[model.Cab(MaterialObjects.I(row,p))];
                        Require(layers.Any(l=>l.Mesh==layer.Mesh && l.Extra==layer.Extra && l.NativeMaterialId==MaterialObjects.L(row,p+4) &&
                            Profile.ByName[l.Prefab].File==target.File && Profile.ByName[l.Prefab].Offset==target.Offset),"Stock renderer refers to a different material");
                        matches++;
                    }
                    Require(matches>0,"Missing renderer binding in "+hostName);
                }
                var bundle=BlbProbe.Inspect(Path.Combine(library.Folder(skin.Id),layer.Prefab+".blk"));
                var data=new MaterialObjects(BlbProbe.Extract(bundle));var objects=data.Objects.ToDictionary(o=>o.ID);
                var rule=part.Masks.Single(m=>m.Group==layer.Group);
                Require(!source.Omitted(look.Items).Intersect(rule.Inputs).Any(),"Used opacity mask was reported as omitted");
                var mat=objects[layer.NativeMaterialId];Require(mat.ClassID==21,"Native material identity lost");
                var material=data.Bytes(mat);int sp=MaterialObjects.AfterString(material,0);
                Require(MaterialObjects.I(material,sp)==0&&objects[MaterialObjects.L(material,sp+4)].ClassID==48&&MaterialObjects.L(material,sp+4)==TransparencyCatalog.Current.ShaderId,"Shader not locally resolvable");
                byte[] prop=System.Text.Encoding.ASCII.GetBytes("_MainTex");int at=material.AsSpan().IndexOf(prop);
                Require(at>=4&&MaterialObjects.I(material,at-4)==prop.Length,"No diffuse texture");
                at+=MaterialObjects.Align(prop.Length);Require(MaterialObjects.I(material,at)==0&&MaterialObjects.L(material,at+4)==layer.TextureId,"No private masked texture");
                var tex=objects[layer.TextureId];var raw=data.Raw;int f=MaterialObjects.AfterString(raw,tex.Offset);
                Require(bundle.Nodes.Length==2 && MaterialObjects.I(raw,f+80)==0,"Expected a native streamed color texture");
                var native=TransparentPrefab.Preview(raw,tex,bundle,default,8192);
                if(uniform is byte alphaValue){
                    Require(rule.UniformOpacity==alphaValue && native.Pixels.All(p=>Math.Abs((int)((uint)p>>24)-alphaValue)<=2),
                        "Encoded material does not preserve the constant blend factor");
                    var slot=Profile.ByName[rule.DiffuseSlot];
                    var color=look.Items.FirstOrDefault(c=>c.Slot.Name==slot.Name)??look.Items.FirstOrDefault(c=>c.Slot.Name==slot.Binding?.Template);
                    if(color!=null){
                        using var input=color.Open();var authored=SurfaceMasks.Decode(input,default);
                        Require((authored.Width,authored.Height)==(native.Width,native.Height),"Diffuse size changed for uniform transparency");
                        long deviation=0,samples=0;
                        for(int i=0;i<native.Pixels.Length;i+=43){
                            for(int shift=0;shift<=16;shift+=8)deviation+=Math.Abs(((native.Pixels[i]>>shift)&255)-((authored.Pixels[i]>>shift)&255));
                            samples+=3;
                        }
                        Require(deviation<8*samples,"Uniform transparency changed the fabric color");
                    }
                    continue;
                }
                using var stream=rule.File.Open();var mask=SurfaceMasks.Decode(stream,default);
                int intermediate=0,mismatch=0;
                for(int y=0;y<native.Height;y+=3)for(int x=0;x<native.Width;x+=3){
                    int red=(mask.Pixels[(int)((y+0.5)*mask.Height/native.Height)*mask.Width+(int)((x+0.5)*mask.Width/native.Width)]>>16)&255;
                    int alpha=(int)((uint)native.Pixels[y*native.Width+x]>>24);
                    if(red>0&&red<255)intermediate++;
                    if(Math.Abs(alpha-(255-red))>12)mismatch++;
                }
                Require(intermediate>0 && mismatch<1+native.Pixels.Length/900,"Encoded opacity differs from the author mask");
            }
            using var actual=OutfitRenderer.Render(scene,640,760,0,false,default);
            Require(scene.Parts.Any(p=>p.Transparent&&p.Indices.Length>0),"Empty cloth preview");
            if(output!="-")actual.Save(output,ImageFormat.Png);
            for(int i=0;i<scene.Parts.Count;i++)scene.Parts[i]=scene.Parts[i] with {Transparent=false};
            using var opaque=OutfitRenderer.Render(scene,640,760,0,false,default);
            int changed=0;for(int y=0;y<actual.Height;y++)for(int x=0;x<actual.Width;x++)if(opaque.GetPixel(x,y)!=actual.GetPixel(x,y))changed++;
            Require(changed>10,"Rendered images show no visible difference");
            Console.WriteLine($"PASS {skin.Title}: {layers.Length} local masked material(s), {changed} changed preview pixels");
        }finally{scratch.Delete(true);}
    }
    static IEnumerable<(int,int,int)> Triangles((ImportFile File,int Width) group){
        byte[] bytes=group.File.Bytes(16*1024*1024);
        int Vertex(int i)=>group.Width==2?BitConverter.ToUInt16(bytes,i):BitConverter.ToInt32(bytes,i);
        for(int p=0;p<bytes.Length;p+=3*group.Width)
            yield return (Vertex(p),Vertex(p+group.Width),Vertex(p+2*group.Width));
    }
}
