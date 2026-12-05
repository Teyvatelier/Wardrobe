using System.Text;
using static SkinSwitchNative.MaterialObjects;
namespace SkinSwitchNative;

internal static class TransparentPrefab {
    sealed record Entry(ProbeBundle Bundle,MaterialObjects Data,byte[] Stream);
    static Entry Read(TextureSource source,string game,string tmp,string name){
        string backup=Files.Beneath(game,".skinswitch-native/original/"+source.File);
        var bytes=new byte[source.Length];
        using(var f=File.OpenRead(File.Exists(backup)?backup:Files.Beneath(game,"GenshinImpact_Data/"+source.File))){
            f.Position=source.Offset;f.ReadExactly(bytes);
        }
        Check(Files.Hash(bytes)==source.Sha);
        var file=Path.Combine(tmp,name+".blk");File.WriteAllBytes(file,bytes);return Open(file);
    }
    static Entry Open(string file){
        var bundle=BlbProbe.Inspect(file);var raw=BlbProbe.Extract(bundle);
        if(bundle.Nodes.Length==1)return new(bundle,new(raw),[]);
        Check(bundle.Nodes.Length==2 && bundle.Nodes[1].Offset==bundle.Nodes[0].Size);
        return new(bundle,new(raw[..bundle.Nodes[0].Size]),raw[bundle.Nodes[1].Offset..]);
    }

    sealed record ColorMap(int Width,int Height,int Levels,byte[] Pixels);
    // Convert the mask to straight alpha on a private copy of the authored color texture.
    // TexFx red zero leaves an opaque pixel. Red one discards it.
    static ColorMap Color(TransparentLayer layer,Slot diffuse,List<Choice> choices,string game,Entry template,ProbeObject tex,CancellationToken stop){
        string original=diffuse.Binding?.Template??diffuse.Name;
        var selected=choices.FirstOrDefault(c=>c.Slot.Name==diffuse.Name)??choices.FirstOrDefault(c=>c.Slot.Name==original);
        using var src=selected?.Open()??new MemoryStream(NativeTextures.OriginalDds(game,original));
        var color=SurfaceMasks.Decode(src,stop);var mask=layer.Mask;
        int w=Math.Max(mask.Width,color.Width),h=Math.Max(mask.Height,color.Height);
        if((long)w*h>8192L*4096)throw new InvalidDataException(Locale.Text("transparentPrefab.TheTransparentFabricTextureExceedsTheSupportedSize"));
        var rgba=new byte[checked(w*h*4)];
        for(int y=0;y<h;y++){
            if((y&63)==0)stop.ThrowIfCancellationRequested();
            int cy=(int)((y+0.5)*color.Height/h)*color.Width,my=(int)((y+0.5)*mask.Height/h)*mask.Width;
            for(int x=0;x<w;x++){
                int pixel=color.Pixels[cy+(int)((x+0.5)*color.Width/w)],r=(mask.Pixels[my+(int)((x+0.5)*mask.Width/w)]>>16)&255,at=4*(y*w+x);
                rgba[at]=(byte)(pixel>>16);rgba[at+1]=(byte)(pixel>>8);rgba[at+2]=(byte)pixel;rgba[at+3]=(byte)(255-r);
            }
        }
        byte[] stock=template.Data.Bytes(tex);int field=AfterString(stock,0);
        Check(I(stock,field+20)==25&&I(stock,field+80)==0&&I(stock,field+84)==0&&I(stock,field+88)==template.Bundle.Nodes[1].Size);
        int levels=1+System.Numerics.BitOperations.Log2((uint)Math.Max(w,h));
        var payload=TextureMipChain.Fit(rgba,w,h,1,w,h,levels,I(stock,field+72)==1,4);
        return new(w,h,levels,payload);
    }
    internal static PreviewTexture Preview(byte[] raw,ProbeObject tex,ProbeBundle bundle,CancellationToken stop,int limit=1024){
        int f=AfterString(raw,tex.Offset),size=I(raw,f+16),offset;
        if(I(raw,f+80)==0){
            int position=I(raw,f+84);string path="archive:/"+bundle.Nodes[0].Path+"/"+bundle.Nodes[0].Path+".resS";
            Check(bundle.Nodes.Length==2 && bundle.Nodes[1].Path==bundle.Nodes[0].Path+".resS" &&
                I(raw,f+88)==size && position>=0 && size>0 && position<=bundle.Nodes[1].Size-size &&
                I(raw,f+92)==path.Length && Encoding.ASCII.GetString(raw,f+96,path.Length)==path);
            offset=checked(bundle.Nodes[1].Offset+position);
        }else{
            Check(I(raw,f+80)==size && size<=tex.Offset+tex.Size-f-96);
            offset=f+84;
        }
        Check(tex.ClassID==28);
        return PreviewTexture.Decode(raw,offset,size,I(raw,f+8),I(raw,f+12),I(raw,f+24),stop,I(raw,f+20),limit);
    }
    static int TextureTable(byte[] bytes){
        int p=AfterString(bytes,AfterString(bytes,0)+12)+12;
        int tags=I(bytes,p);p+=4;Check(tags is >=0 and <256);
        for(int i=0;i<tags;i++){p=AfterString(bytes,p);p=AfterString(bytes,p);}
        int disabled=I(bytes,p);p+=4;Check(disabled is >=0 and <256);
        for(int i=0;i<disabled;i++)p=AfterString(bytes,p);
        return p;
    }
    static byte[] Material(MaterialObjects prefab,MaterialObjects source,ProbeObject mat,string nativeName,byte[] preset,int sourceFile,long shader,long texture,HashSet<(int,long)> preload){
        var original=source.Bytes(mat);
        byte[] name=Encoding.UTF8.GetBytes(nativeName);
        int sp=4+Align(name.Length),presetShader=AfterString(preset,0),stateSize=TextureTable(preset)-presetShader;
        int p=sp+stateSize,sourceProps=TextureTable(original);
        var bytes=new byte[p+original.Length-sourceProps];
        Put(bytes,0,name.Length);name.CopyTo(bytes,4);
        // Use the stock transparent pass, keywords and queue together. Keep authored character properties.
        preset.AsSpan(presetShader,stateSize).CopyTo(bytes.AsSpan(sp));Ref(bytes,sp,0,shader);
        original.AsSpan(sourceProps).CopyTo(bytes.AsSpan(p));
        int count=I(bytes,p);p+=4;Check(count is >0 and <1024);
        bool main=false;
        for(int i=0;i<count;i++){
            string key=Encoding.UTF8.GetString(bytes,p+4,I(bytes,p));p=AfterString(bytes,p);
            int file=I(bytes,p);long id=L(bytes,p+4);
            if(key=="_MainTex"){file=0;id=texture;main=true;}
            else if(id!=0){file=file==0?sourceFile:prefab.ImportFile(source,file);}
            Ref(bytes,p,file,id);if(id!=0)preload.Add((file,id));p+=32;
        }
        Check(main);
        bool Float(string key,float value){
            var name=Encoding.ASCII.GetBytes(key);
            for(int i=p;i+8+Align(name.Length)<=bytes.Length;i+=4)
                if(I(bytes,i)==name.Length&&bytes.AsSpan(i+4,name.Length).SequenceEqual(name)){
                    BitConverter.TryWriteBytes(bytes.AsSpan(i+4+Align(name.Length)),value);return true;
                }
            return false;
        }
        Float("_SrcBlendMode",5);Float("_DstBlendMode",10);Float("_BlendOP",0);
        Float("_CullMode",0);Float("_Zwrite",1);Float("_ZWrite",1);Float("_TransparentAlpha",1);Float("_MainTexAlphaUse",0);
        return bytes;
    }
    static byte[] Preload(MaterialObjects host,ProbeObject bundle,HashSet<(int,long)> extra){
        var ab=host.Bytes(bundle);int table=AfterString(ab,0),count=I(ab,table),p=table+4+count*12;
        Check(count>=0 && p<=ab.Length-4);
        var seen=Enumerable.Range(0,count).Select(i=>(I(ab,table+4+12*i),L(ab,table+8+12*i))).ToHashSet();
        var add=extra.Except(seen).ToArray();
        int containers=I(ab,p);p+=4;
        Check(containers>0&&containers<=128);
        bool extended=false;
        void Range(int at){
            int start=I(ab,at),size=I(ab,at+4);
            Check(start>=0&&size>=0&&start+size<=count);
            if(size>0&&start+size==count){Put(ab,at+4,size+add.Length);extended=true;}
        }
        for(int i=0;i<containers;i++){p=AfterString(ab,p);Range(p);p+=20;}
        Range(p);Check(extended);
        return FormMaterials.AddReferences(ab,table,add);
    }
    internal static int MetadataExtent(ProbeBundle bundle){
        Check(bundle.Nodes.Length==2 && bundle.Nodes[1].Offset==bundle.Nodes[0].Size && bundle.Nodes[1].Path==bundle.Nodes[0].Path+".resS");
        int plain=0,extent=checked((int)bundle.PayloadOffset);
        for(int i=0;i<bundle.RawSizes.Length;i++){
            plain=checked(plain+bundle.RawSizes[i]);extent=checked(extent+bundle.CompressedSizes[i]);
            if(plain>=bundle.Nodes[0].Size)return extent;
        }
        throw new InvalidDataException(Locale.Text("transparentPrefab.TheMaterialStreamIsIncomplete"));
    }
    sealed record Binding(TransparentLayer Layer,string SourceCab,long SourceId,string TargetCab,long TargetId,MaterialObjects Renderer,int SourceFile);

    static List<Binding> Bindings(string game,string stage,List<TransparentLayer> layers,CancellationToken stop){
        var catalog=TransparencyCatalog.Current;
        var meshCabs=new Dictionary<string,string>();
        foreach(string name in layers.Select(l=>l.Mesh).Distinct()){
            var mesh=Profile.ByName[name];meshCabs[name]=Read(new(mesh.File,mesh.Offset,mesh.Length,mesh.Sha),game,stage,"alpha-mesh").Bundle.Nodes[0].Path;
        }
        var result=new List<Binding>();
        foreach(var route in layers.SelectMany(l=>catalog.Routes[l.Mesh].Select(host=>(host,l))).GroupBy(r=>r.host)){
            stop.ThrowIfCancellationRequested();
            var slot=Profile.ByName[route.Key];var host=Read(new(slot.File,slot.Offset,slot.Length,slot.Sha),game,stage,"alpha-host").Data;
            var missing=route.Select(r=>r.l).ToHashSet();
            foreach(var obj in host.Objects.Where(o=>o.ClassID==137&&o.Size>=160)){
                var row=host.Bytes(obj);int n=I(row,80);
                if(n<1||n>64||160+12*n>row.Length)continue;
                int mesh=148+12*n,idx=I(row,mesh);if(idx<=0)continue;
                string cab=host.Cab(idx);
                foreach(var layer in route.Select(r=>r.l).Where(l=>l.ObjectId==L(row,mesh+4)&&meshCabs[l.Mesh].Equals(cab,StringComparison.OrdinalIgnoreCase))){
                    Check(layer.Group>=0&&layer.Group<n&&layer.Extra>=0&&layer.Extra<n);
                    int src=84+12*layer.Group,dst=84+12*layer.Extra;Check(I(row,src)>0&&I(row,dst)>0);
                    result.Add(new(layer,host.Cab(I(row,src)),L(row,src+4),host.Cab(I(row,dst)),L(row,dst+4),host,I(row,src)));
                    missing.Remove(layer);
                }
            }
            Check(missing.Count==0);
        }
        return result;
    }
    internal static List<SavedSurface> Write(string game,string stage,List<TransparentLayer> layers,List<Choice> choices,List<Converted> converted,CancellationToken stop){
        var saved=new List<SavedSurface>();if(layers.Count==0)return saved;
        var catalog=TransparencyCatalog.Current;
        var pending=new List<(Converted New,Converted Previous,string Path)>();
        Converted Previous(TextureSource s)=>converted.FirstOrDefault(v=>Profile.ByName[v.Slot].File==s.File&&Profile.ByName[v.Slot].Offset==s.Offset);
        try{
            var shader=Read(catalog.Shader,game,stage,"alpha-shader");Check(catalog.Preset!=null);
            var donor=Read(catalog.Preset.Source,game,stage,"alpha-preset");
            var preset=donor.Data.Bytes(donor.Data.Objects.Single(o=>o.ClassID==21&&o.ID==catalog.Preset.MaterialId));
            var shaderObjects=shader.Data.Objects.Where(o=>o.ClassID!=142).ToArray();
            Check(shaderObjects.Length==2&&shaderObjects.Any(o=>o.ID==catalog.ShaderId&&o.ClassID==48)&&shaderObjects.Any(o=>o.ClassID==200));
            var bindings=Bindings(game,stage,layers,stop);
            foreach(var group in bindings.GroupBy(b=>b.TargetCab)){
                stop.ThrowIfCancellationRequested();
                if(catalog.MaterialTargets?.GetValueOrDefault(group.Key) is not {} slot)
                    throw new InvalidDataException(Locale.Text("transparentPrefab.ThisPartSharesItsGameMaterialWithAnother"));
                Check(group.All(b=>Profile.ByName[b.Layer.Mesh].Character==slot.Character));
                var location=catalog.Materials[group.Key];var previous=Previous(location);
                var stock=Read(location,game,stage,"alpha-target");
                var basis=previous==null?stock:Open(Path.Combine(stage,previous.Slot+".blk"));
                var host=basis.Data;var updates=new Dictionary<long,byte[]>();var preload=new HashSet<(int,long)>();
                foreach(var sh in shaderObjects){host.Add(sh.ID,shader.Data,sh,shader.Data.Bytes(sh));preload.Add((0,sh.ID));}
                using var pixels=new MemoryStream();pixels.Write(basis.Stream);
                string targetName=previous?.Slot??slot.Name;
                Entry template=null;
                foreach(var material in group.GroupBy(b=>b.TargetId)){
                    var b=material.First();var layer=b.Layer;
                    if(material.Any(x=>x.Layer!=layer||x.SourceCab!=b.SourceCab||x.SourceId!=b.SourceId))
                        throw new InvalidDataException(Locale.Text("transparentPrefab.MultiplePartsRequireDifferentMasksForTheSame"));
                    var sourceLocation=catalog.Materials[b.SourceCab];var edited=Previous(sourceLocation);
                    var source=b.SourceCab==group.Key?basis:edited==null?Read(sourceLocation,game,stage,"alpha-source"):Open(Path.Combine(stage,edited.Slot+".blk"));
                    var src=source.Data.Objects.Single(o=>o.ClassID==21&&o.ID==b.SourceId);
                    var dest=host.Objects.Single(o=>o.ClassID==21&&o.ID==b.TargetId);
                    var diffuse=Profile.ByName[layer.Rule.DiffuseSlot];string name=diffuse.Binding?.Template??diffuse.Name;
                    template=Read(Profile.Current.Template(name),game,stage,"alpha-color");
                    var tex=template.Data.Objects.Single(o=>o.ClassID==28&&SerializedProbe.Name(template.Data.Raw,o)==name);
                    var color=Color(layer,diffuse,choices,game,template,tex,stop);long id=host.FreeId(long.MaxValue-1);
                    var descriptor=NativeMaterialTexture.TextureObject(template.Data.Raw,tex,"WardrobeFabric_"+id,template.Bundle,stock.Bundle.Nodes[0].Path,
                        color.Width,color.Height,color.Levels,25,color.Pixels.Length);
                    Put(descriptor,AfterString(descriptor,0)+84,checked((int)pixels.Length));
                    host.Add(id,template.Data,tex,descriptor);pixels.Write(color.Pixels);preload.Add((0,id));
                    int sourceFile=b.SourceCab==group.Key?0:host.ImportFile(b.Renderer,b.SourceFile);
                    updates.Add(dest.ID,Material(host,source.Data,src,SerializedProbe.Name(host.Raw,dest),preset,sourceFile,catalog.ShaderId,id,preload));
                    saved.Add(new(layer.Mesh,layer.ObjectId,layer.Group,layer.Extra,targetName,id,true,dest.ID));
                }
                var ab=host.Objects.Single(o=>o.ClassID==142);updates.Add(ab.ID,Preload(host,ab,preload));
                var metadata=host.Finish(updates);var raw=new byte[checked(metadata.Length+(int)pixels.Length)];
                metadata.CopyTo(raw,0);pixels.GetBuffer().AsSpan(0,(int)pixels.Length).CopyTo(raw.AsSpan(metadata.Length));
                var output=Program.Pack(template.Bundle,File.ReadAllBytes(template.Bundle.File),raw,(int)pixels.Length,stock.Bundle);
                string path=Path.Combine(stage,"alpha-result-"+pending.Count+".blk");File.WriteAllBytes(path,output);
                var check=BlbProbe.Inspect(path);Check(check.Nodes[0].Size==metadata.Length&&BlbProbe.Extract(check).AsSpan().SequenceEqual(raw));
                pending.Add((new(targetName,Files.Hash(output),MetadataExtent(check),previous?.AdditionalSlots),previous,path));
            }
            // Keep existing converted material streams intact until all destinations have been checked.
            foreach(var p in pending){
                File.Move(p.Path,Path.Combine(stage,p.New.Slot+".blk"),true);
                if(p.Previous!=null)converted.Remove(p.Previous);converted.Add(p.New);
            }
            return saved;
        }finally{
            foreach(var p in pending)File.Delete(p.Path);
            foreach(string name in new[]{"shader","preset","host","mesh","source","target","color"})File.Delete(Path.Combine(stage,"alpha-"+name+".blk"));
        }
    }
}
