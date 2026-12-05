using System.Buffers.Binary;
using System.Text;

namespace SkinSwitchNative;

internal static class NativeMaterialTexture {
    internal const long FormMaterialId=long.MaxValue;
    static int I(byte[] b,int at)=>BitConverter.ToInt32(b,at);
    static void Put(byte[] b,int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(at,4),value);
    static int Align4(int n)=>(n+3)&~3;
    static int Big(byte[] b,int at)=>BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at,4));
    static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}

    static byte[] ReadEntry(string file,int offset,int length,string sha) {
        var bytes=new byte[length];using var stream=File.OpenRead(file);stream.Position=offset;stream.ReadExactly(bytes);
        Require(Files.Hash(bytes)==sha,Locale.Text("nativeMaterialTexture.TheOriginalMaterialOrTextureResourceHasChanged"));
        return bytes;
    }
    internal static Converted Convert(Choice[] choices,string game,string stage,string output) {
        var slot=choices[0].Slot;
        var original=ReadEntry(Files.Stock(game,slot.File),slot.Offset,slot.Length,slot.Sha);
        string hostFile=Path.Combine(stage,"input.blk"),sourceFile=Path.Combine(stage,"texture-template.blk");
        File.WriteAllBytes(hostFile,original);
        try {
            var host=BlbProbe.Inspect(hostFile);var stock=BlbProbe.Extract(host);
            var objects=SerializedProbe.Objects(stock);
            var mat=objects.Single(o=>o.ClassID==21 && SerializedProbe.Name(stock,o)==slot.Binding.Material);
            if(slot.Binding.FormCopy){
                var formSource=FormVariant.All.SelectMany(v=>v.Donors).Single(d=>d.Host.File==slot.File && d.Host.Offset==slot.Offset);
                Require(mat.ID==formSource.ObjectId && host.Nodes[0].Path.Equals(formSource.Cab,StringComparison.OrdinalIgnoreCase),
                    Locale.Text("nativeMaterialTexture.TheSourceForTheFormMaterialHasChanged"));
            }
            var bundle=objects.Single(o=>o.ClassID==142);
            var originalMaterial=stock.AsSpan(mat.Offset,mat.Size).ToArray();
            var originalBundle=stock.AsSpan(bundle.Offset,bundle.Size).ToArray();
            var textures=new Dictionary<long,byte[]>();using var pixels=new MemoryStream();
            ProbeBundle donor=null;byte[] template=null,type=null;
            foreach(var choice in choices) {
                var binding=choice.Slot.Binding;var source=Profile.Current.Template(binding.Template);
                Require(choice.Slot.Sha==slot.Sha && binding.Material==slot.Binding.Material,Locale.Text("nativeMaterialTexture.IncompatibleMaterialsInTheSameContainer"));
                template=ReadEntry(Files.Stock(game,source.File),source.Offset,source.Length,source.Sha);
                File.WriteAllBytes(sourceFile,template);donor=BlbProbe.Inspect(sourceFile);
                Require(host.Nodes.Length==1 && donor.Nodes.Length==2 && donor.Nodes[1].Path==donor.Nodes[0].Path+".resS",Locale.Text("nativeMaterialTexture.UnknownMaterialLayout"));
                var sample=BlbProbe.Extract(donor);var tex=SerializedProbe.Objects(sample).Single(o=>o.ClassID==28);
                Require(SerializedProbe.Name(sample,tex)==binding.Template,Locale.Text("nativeMaterialTexture.TheMaterialUsesADifferentBaseTexture"));
                using var input=choice.Open();
                int templateFields=tex.Offset+4+Align4(I(sample,tex.Offset));
                var bytes=NativeTextures.ReadForSlot(input,sample,templateFields,out int w,out int h,out int mips,out int format);
                var texture=TextureObject(sample,tex,choice.Slot.Name,donor,host.Nodes[0].Path,w,h,mips,format,bytes.Length);
                Put(texture,4+Align4(I(texture,0))+84,checked((int)pixels.Length));
                Require(textures.TryAdd(tex.ID,texture),Locale.Text("nativeMaterialTexture.TwoMaterialPropertiesReferenceTheSameTextureObject"));
                pixels.Write(bytes);Retarget(stock,mat,bundle,tex.ID,donor.Nodes[0].Path,objects,binding.Property);
                int typeField=Types(sample).First+23*I(sample,tex.SizeField+4);
                var descriptor=sample.AsSpan(typeField,23);
                Require(I(sample,typeField)==28 && (type==null || descriptor.SequenceEqual(type)),Locale.Text("nativeMaterialTexture.IncompatibleTexture2DTypes"));
                type=descriptor.ToArray();
            }
            var meta=AppendTextures(stock,objects,Types(stock),type,textures);
            if(slot.Binding.FormCopy){
                var expanded=SerializedProbe.Objects(meta);
                var material=expanded.Single(o=>o.ID==mat.ID);
                var customized=meta.AsSpan(material.Offset,material.Size).ToArray();
                Require(expanded.All(o=>o.ID!=FormMaterialId),Locale.Text("nativeMaterialTexture.FormMaterialIdsConflict"));
                int preload=4+Align4(I(originalBundle,0)),count=I(originalBundle,preload);
                int containers=preload+4+12*count,range=containers+8+Align4(I(originalBundle,containers+4));
                Require(I(originalBundle,containers)==1 && I(originalBundle,range)==0 && I(originalBundle,range+4)==count &&
                    I(originalBundle,range+8)==0 && BitConverter.ToInt64(originalBundle,range+12)==mat.ID,Locale.Text("nativeMaterialTexture.TheFormMaterialDefinitionHasChanged"));
                var extra=textures.Keys.Append(FormMaterialId).Select(id=>(0,id)).ToArray();
                Put(originalBundle,range+4,count+extra.Length);
                var preserved=NativeGeometry.ReplaceObjects(meta,expanded,new(){
                    [mat.ID]=originalMaterial,[bundle.ID]=FormMaterials.AddReferences(originalBundle,preload,extra)});
                meta=FormMaterials.AppendCopies(preserved,[(FormMaterialId,material,customized)]);
            }
            var raw=new byte[checked(meta.Length+(int)pixels.Length)];meta.CopyTo(raw,0);
            pixels.GetBuffer().AsSpan(0,(int)pixels.Length).CopyTo(raw.AsSpan(meta.Length));
            var packed=Program.Pack(donor,template,raw,(int)pixels.Length,host);
            File.WriteAllBytes(output,packed);
            var check=BlbProbe.Inspect(output);
            Require(check.Nodes.Length==2 && check.Nodes[0].Path==host.Nodes[0].Path && check.Nodes[0].Size==meta.Length &&
                check.Nodes[1].Path==host.Nodes[0].Path+".resS" && check.Nodes[1].Offset==meta.Length &&
                check.Nodes[1].Size==pixels.Length && BlbProbe.Extract(check).AsSpan().SequenceEqual(raw),
                Locale.Text("nativeMaterialTexture.ReadingTheMaterialAgainReturnedADifferentTexture"));
            Require(check.RawSizes[0]>=meta.Length,Locale.Text("nativeMaterialTexture.TheOriginalRangeIsTooSmallForThe"));
            return new(slot.Name,Files.Hash(packed),checked((int)check.PayloadOffset+check.CompressedSizes[0]),choices.Skip(1).Select(c=>c.Slot.Name).ToArray());
        }finally{File.Delete(sourceFile);}
    }

    internal static byte[] TextureObject(byte[] sample,ProbeObject o,string name,ProbeBundle donor,string node,int w,int h,int levels,int format,int length) {
        int fields=o.Offset+4+Align4(I(sample,o.Offset));
        const int pathField=92;
        byte[] oldPath=Encoding.ASCII.GetBytes("archive:/"+donor.Nodes[0].Path+"/"+donor.Nodes[1].Path);
        Require(I(sample,fields+20)==25 && I(sample,fields+16)==donor.Nodes[1].Size &&
            I(sample,fields+80)==0 && I(sample,fields+84)==0 && I(sample,fields+88)==donor.Nodes[1].Size &&
            I(sample,fields+pathField)==oldPath.Length && sample.AsSpan(fields+pathField+4,oldPath.Length).SequenceEqual(oldPath) &&
            fields+pathField+4+Align4(oldPath.Length)==o.Offset+o.Size,Locale.Text("nativeMaterialTexture.UnknownStreamedTextureLayout"));
        byte[] title=Encoding.UTF8.GetBytes(name),path=Encoding.ASCII.GetBytes("archive:/"+node+"/"+node+".resS");
        int f=4+Align4(title.Length);var result=new byte[f+pathField+4+Align4(path.Length)];
        Put(result,0,title.Length);title.CopyTo(result,4);sample.AsSpan(fields,pathField).CopyTo(result.AsSpan(f));
        Put(result,f+8,w);Put(result,f+12,h);Put(result,f+16,length);Put(result,f+20,format);Put(result,f+24,levels);
        Put(result,f+88,length);Put(result,f+pathField,path.Length);path.CopyTo(result,f+pathField+4);
        return result;
    }
    record TypeTable(int CountField,int First,int Count,int End);
    static TypeTable Types(byte[] cab) {
        Require(Big(cab,8)==17 && cab[16]==0 && cab[17]==0,Locale.Text("nativeMaterialTexture.UnsupportedMaterialTypeTableFormat"));
        int versionEnd=Array.IndexOf(cab,(byte)0,20);int tree=versionEnd+5;
        Require(versionEnd>20 && cab[tree]==0,Locale.Text("nativeMaterialTexture.UnexpectedMaterialTypeDefinition"));
        int field=tree+1,count=I(cab,field),first=field+4;
        Require(count==2,Locale.Text("nativeMaterialTexture.TheOriginalResourceContentsHaveChanged"));
        for(int i=0;i<count;i++)Require(I(cab,first+23*i) is 21 or 28 or 142,Locale.Text("nativeMaterialTexture.UnexpectedObjectType"));
        return new(field,first,count,first+count*23);
    }
    static void Retarget(byte[] raw,ProbeObject mat,ProbeObject ab,long texture,string templateCab,ProbeObject[] objects,string property) {
        byte[] key=Encoding.ASCII.GetBytes(property);int pointer=-1;
        for(int at=mat.Offset;at+4+Align4(key.Length)+12<=mat.Offset+mat.Size;at+=4) {
            if(I(raw,at)!=key.Length || !raw.AsSpan(at+4,key.Length).SequenceEqual(key))continue;
            Require(pointer==-1,Locale.Text("nativeMaterialTexture.AmbiguousTextureBindingInTheMaterial"));
            pointer=at+4+Align4(key.Length);
        }
        Require(pointer>=0 && BitConverter.ToInt64(raw,pointer+4)==texture,Locale.Text("nativeMaterialTexture.CouldNotVerifyTheMaterialBindingToThe"));
        int external=I(raw,pointer);
        using var reader=new BinaryReader(new MemoryStream(raw));reader.BaseStream.Position=objects.Max(o=>o.SizeField)+8;
        Require(reader.ReadInt32()==0,Locale.Text("nativeMaterialTexture.TheMaterialHasAdditionalScriptReferences"));
        int count=reader.ReadInt32();Require(external>=1 && external<=count,Locale.Text("nativeMaterialTexture.InvalidExternalTextureIndex"));
        for(int i=1;i<=external;i++) {
            Require(reader.ReadByte()==0,Locale.Text("nativeMaterialTexture.UnknownExternalReferenceLayout"));reader.BaseStream.Position+=20;
            int start=(int)reader.BaseStream.Position;while(reader.ReadByte()!=0){}
            if(i==external)Require(Encoding.ASCII.GetString(raw,start,(int)reader.BaseStream.Position-start-1)
                .Equals("archive:/"+templateCab+"/"+templateCab,StringComparison.OrdinalIgnoreCase),Locale.Text("nativeMaterialTexture.TheMaterialReferencesADifferentTextureArchive"));
        }
        // Unity resolves the preload entry and the material property independently.
        int table=ab.Offset+4+Align4(I(raw,ab.Offset)),preloads=I(raw,table),matches=0;
        Require(preloads>=0 && table+4+preloads*12L<=ab.Offset+ab.Size,Locale.Text("nativeMaterialTexture.InvalidMaterialDependencyTable"));
        for(int i=0;i<preloads;i++) {
            int at=table+4+i*12;
            if(I(raw,at)==external && BitConverter.ToInt64(raw,at+4)==texture){Put(raw,at,0);matches++;}
        }
        Require(matches==1,Locale.Text("nativeMaterialTexture.CouldNotVerifyTheTextureDependency"));Put(raw,pointer,0);
    }
    static byte[] AppendTextures(byte[] stock,ProbeObject[] objects,TypeTable types,byte[] type,Dictionary<long,byte[]> textures) {
        int data=Big(stock,12),endMetadata=20+Big(stock,0),offset=(stock.Length+7)&~7;
        Require(objects.All(o=>!textures.ContainsKey(o.ID)) && endMetadata<=data,Locale.Text("nativeMaterialTexture.TheNewTextureIdConflictsWithAnExisting"));
        var entries=objects.ToDictionary(o=>o.ID,o=>stock.AsSpan(o.OffsetField-8,20).ToArray());
        var positions=new Dictionary<long,int>();
        foreach(var (id,texture) in textures) {
            offset=(offset+7)&~7;positions[id]=offset;
            byte[] entry=new byte[20];BinaryPrimitives.WriteInt64LittleEndian(entry,id);
            Put(entry,8,offset-data);Put(entry,12,texture.Length);Put(entry,16,types.Count);entries.Add(id,entry);
            offset=checked(offset+texture.Length);
        }
        using var meta=new MemoryStream();using var writer=new BinaryWriter(meta);
        meta.Write(stock,0,types.End);meta.Write(type);writer.Write(entries.Count);
        while(meta.Position%4!=0)writer.Write((byte)0);
        foreach(var descriptor in entries.OrderBy(e=>e.Key))meta.Write(descriptor.Value);
        int tail=objects.Max(o=>o.SizeField)+8;meta.Write(stock,tail,endMetadata-tail);
        Require(meta.Length<=data,Locale.Text("nativeMaterialTexture.NotEnoughSpaceForTheNewTextureDefinition"));
        var result=new byte[offset];stock.AsSpan(data).CopyTo(result.AsSpan(data));
        foreach(var (id,texture) in textures)texture.CopyTo(result,positions[id]);
        meta.ToArray().CopyTo(result,0);Put(result,types.CountField,types.Count+1);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(0,4),(int)meta.Length-20);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4,4),result.Length);
        var check=SerializedProbe.Objects(result);
        Require(check.Length==objects.Length+textures.Count && textures.All(t=>check.Any(o=>o.ID==t.Key && o.ClassID==28 &&
                result.AsSpan(o.Offset,o.Size).SequenceEqual(t.Value))) &&
            objects.All(o=>check.Any(v=>v.ID==o.ID && v.Offset==o.Offset && v.Size==o.Size && v.ClassID==o.ClassID)),
            Locale.Text("nativeMaterialTexture.ObjectTableVerificationFailed"));
        return result;
    }
}
