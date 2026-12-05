using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Buffers.Binary;
public sealed class ProbeObject {
    public int OffsetField {get;set;}
    public int SizeField {get;set;}
    public long ID {get;set;}
    public int ClassID {get;set;}
    public int Offset {get;set;}
    public int Size {get;set;}
}
public static class SerializedProbe {
    public static byte[] ReplaceBinData(byte[] raw,ProbeObject target,byte[] data) {
        if(target.ClassID!=1208)throw new NotSupportedException("Expected a binary object");
        int oldLength=BitConverter.ToInt32(raw,target.Offset),padding=target.Size-4-oldLength;
        if(oldLength<0 || padding<0 || padding>3)throw new NotSupportedException("Unexpected binary object padding");
        for(int i=0;i<padding;i++)if(raw[target.Offset+4+oldLength+i]!=0)throw new NotSupportedException("Nonzero binary object padding");
        var objects=Objects(raw);ProbeObject verified=null;foreach(var obj in objects)if(obj.ID==target.ID)verified=obj;
        if(verified==null || verified.Offset!=target.Offset || verified.Size!=target.Size)throw new InvalidDataException("Object mismatch");
        int newSize=checked(data.Length+7)&~3,delta=checked(newSize-target.Size);
        int shift=checked(delta+7)&~7;
        int oldEnd=checked(target.Offset+target.Size);
        foreach(var obj in objects)if(obj.ID!=target.ID && obj.Offset<oldEnd && obj.Offset+obj.Size>target.Offset)throw new InvalidDataException("Overlapping objects");
        var result=new byte[checked(raw.Length+shift)];
        Array.Copy(raw,0,result,0,target.Offset);
        BitConverter.GetBytes(data.Length).CopyTo(result,target.Offset);data.CopyTo(result,target.Offset+4);
        Array.Copy(raw,oldEnd,result,oldEnd+shift,raw.Length-oldEnd);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4),checked((uint)result.Length));
        int dataOffset=BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(12));
        foreach(var obj in objects){int offset=obj.Offset>=oldEnd?checked(obj.Offset+shift):obj.Offset;BitConverter.GetBytes(checked(offset-dataOffset)).CopyTo(result,obj.OffsetField);BitConverter.GetBytes(obj.ID==target.ID?newSize:obj.Size).CopyTo(result,obj.SizeField);}
        foreach(var obj in Objects(result))if(obj.ClassID==1210){
            using var r=new BinaryReader(new MemoryStream(result));r.BaseStream.Position=obj.Offset;S(r);int count=r.ReadInt32();
            for(int i=0;i<count;i++){S(r);int file=r.ReadInt32();long id=r.ReadInt64();long sizePosition=r.BaseStream.Position;r.ReadUInt64();if(file==0&&id==target.ID)BitConverter.GetBytes((ulong)data.Length).CopyTo(result,(int)sizePosition);}
        }
        return result;
    }
    public static string Name(byte[] raw,ProbeObject obj) { using var r=new BinaryReader(new MemoryStream(raw));r.BaseStream.Position=obj.Offset;return S(r); }
    public static Dictionary<string,long> Index(byte[] raw,ProbeObject obj) {
        if(obj.ClassID!=1210)throw new ArgumentException("Not IndexObject");
        using var r=new BinaryReader(new MemoryStream(raw));r.BaseStream.Position=obj.Offset;S(r);
        int count=r.ReadInt32();if(count<0 || count>1000000)throw new InvalidDataException("Index count");
        var map=new Dictionary<string,long>();for(int i=0;i<count;i++){string key=S(r);int file=r.ReadInt32();long id=r.ReadInt64();r.ReadUInt64();if(file==0)map[key]=id;}
        if(r.BaseStream.Position>obj.Offset+obj.Size)throw new InvalidDataException("Index bounds");return map;
    }
    static string Z(BinaryReader r) {var b=new List<byte>(); byte v; while((v=r.ReadByte())!=0) b.Add(v); return Encoding.UTF8.GetString(b.ToArray());}
    static void Align(BinaryReader r) {r.BaseStream.Position=(r.BaseStream.Position+3)&~3L;}
    static string S(BinaryReader r) {int n=r.ReadInt32(); if(n<0 || n>r.BaseStream.Length-r.BaseStream.Position) throw new InvalidDataException("String length"); string s=Encoding.UTF8.GetString(r.ReadBytes(n)); Align(r);return s;}
    public static ProbeObject[] Objects(byte[] raw) {
        int version=BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(8));
        if(version!=17) throw new NotSupportedException("Serialized version "+version);
        int dataOffset=BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(12));
        if(raw[16]!=0) throw new NotSupportedException("Big endian metadata");
        bool encoded=raw[17]!=0;
        using var r=new BinaryReader(new MemoryStream(raw)); r.BaseStream.Position=20;
        Z(r); r.ReadInt32(); bool tree=r.ReadBoolean(); int nt=r.ReadInt32();
        if(nt<0 || nt>10000) throw new InvalidDataException("Type count");
        var types=new int[nt];
        for(int i=0;i<nt;i++) {
            int c=r.ReadInt32(); if(encoded)c=(BinaryPrimitives.ReverseEndianness(c)^0x23746FBE)-3;
            types[i]=c; r.ReadBoolean(); r.ReadInt16(); if(c==114)r.ReadBytes(16); r.ReadBytes(16);
            if(tree) {int nn=r.ReadInt32(), ns=r.ReadInt32(); r.BaseStream.Position+=checked((long)nn*24+ns);}
        }
        int count=r.ReadInt32(); if(count<0 || count>1000000) throw new InvalidDataException("Object count");
        var list=new List<ProbeObject>();
        for(int i=0;i<count;i++) {Align(r);long id=r.ReadInt64();int field=(int)r.BaseStream.Position;int offset=checked((int)r.ReadUInt32()+dataOffset);int size=checked((int)r.ReadUInt32());int t=r.ReadInt32(); if(t<0 || t>=types.Length || offset<0 || size<0 || (long)offset+size>raw.Length)throw new InvalidDataException("Object bounds");list.Add(new ProbeObject{ID=id,ClassID=types[t],Offset=offset,Size=size,OffsetField=field,SizeField=field+4});}
        return list.ToArray();
    }
    public static Dictionary<string,long> Containers(byte[] raw,ProbeObject obj) {
        if(obj.ClassID!=142)throw new ArgumentException("Not AssetBundle");
        using var r=new BinaryReader(new MemoryStream(raw));r.BaseStream.Position=obj.Offset;
        S(r);int preload=r.ReadInt32();if(preload<0 || preload>1000000)throw new InvalidDataException("Preload count");r.BaseStream.Position+=preload*12L;
        int count=r.ReadInt32();if(count<0 || count>1000000)throw new InvalidDataException("Container count");
        var map=new Dictionary<string,long>();
        for(int i=0;i<count;i++){string s=S(r);r.ReadInt32();r.ReadInt32();int file=r.ReadInt32();long id=r.ReadInt64();if(file==0)map[s]=id;}
        if(r.BaseStream.Position>obj.Offset+obj.Size)throw new InvalidDataException("Container bounds");return map;
    }
    public static byte[] BinData(byte[] raw,ProbeObject obj) {
        if(obj.ClassID!=1208)throw new ArgumentException("Not MiHoYoBinData");
        int length=BitConverter.ToInt32(raw,obj.Offset);if(length<0 || length>obj.Size-4)throw new InvalidDataException("Bin data length");
        return raw.AsSpan(obj.Offset+4,length).ToArray();
    }
}
