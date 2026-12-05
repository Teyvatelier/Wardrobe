// Research helper. Format interpretation follows AnimeStudio (MIT); see source LICENSE.
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AnimeStudio;

public sealed class ProbeNode {
    public uint Flags {get;set;} public string Path {get;set;}
    public int Offset {get;set;}
    public int Size {get;set;}
}
public sealed class ProbeBundle {
    public string File {get;set;}
    public int Compression {get;set;}
    public int[] CompressedSizes {get;set;}
    public int[] RawSizes {get;set;}
    public ProbeNode[] Nodes {get;set;}
    public long PayloadOffset {get;set;}
    public byte[] KeyHeader {get;set;}
}
public static class BlbProbe {
    static string outputRoot=Path.GetFullPath(Path.GetTempPath());
    static bool nativeConfigured;
    public static void Configure(string nativePath,string outputDirectory) {
        outputRoot=Path.GetFullPath(outputDirectory).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!nativeConfigured){NativeLibrary.SetDllImportResolver(typeof(BlbProbe).Assembly,(name,assembly,paths)=>name=="AnimeStudio.Ooz.dll"?NativeLibrary.Load(nativePath):IntPtr.Zero);nativeConfigured=true;}
    }
    // A narrow experiment: change LZ4 literal bytes beyond the encoded 128-byte prefix.
    // Back-reference effects are checked against the entire extracted payload before saving.
    public static int[] PatchLiteralCopy(ProbeBundle b,int rawOffset,byte[] replacement,string outputPath) {
        if(b.CompressedSizes.Length!=1 || (b.Compression!=2 && b.Compression!=3))throw new NotSupportedException("Single LZ4 block required");
        string destination=System.IO.Path.GetFullPath(outputPath);
        if(!destination.StartsWith(outputRoot,StringComparison.OrdinalIgnoreCase) || System.IO.File.Exists(destination))throw new IOException("Destination must be a new file inside the tool directory");
        byte[] original=Extract(b), expected=(byte[])original.Clone();
        replacement.CopyTo(expected,rawOffset);
        var container=System.IO.File.ReadAllBytes(b.File);
        byte[] compressed=container.AsSpan((int)b.PayloadOffset,b.CompressedSizes[0]).ToArray();
        BlbUtils.Decrypt(b.KeyHeader,compressed);
        int p=0,o=0;var source=new int[original.Length];
        while(p<compressed.Length) {
            byte token=compressed[p++];int literal=token>>4,match=token&15;
            if(literal==15){byte extra;do{extra=compressed[p++];literal=checked(literal+extra);}while(extra==255);}
            for(int k=0;k<literal;k++){if(o>=source.Length)throw new InvalidDataException("Literal overflow");source[o++]=p++;}
            if(p==compressed.Length)break;
            int back=compressed[p]|compressed[p+1]<<8;p+=2;
            if(match==15){byte extra;do{extra=compressed[p++];match=checked(match+extra);}while(extra==255);}
            match+=4;if(back<=0 || back>o)throw new InvalidDataException("Invalid back reference");
            for(int k=0;k<match;k++){if(o>=source.Length)throw new InvalidDataException("Match overflow");source[o]=source[o-back];o++;}
        }
        if(o!=original.Length)throw new InvalidDataException("Decoded size mismatch");
        var changed=new List<int>();
        for(int i=0;i<replacement.Length;i++) {
            int position=source[rawOffset+i];if(position<128)throw new NotSupportedException("Literal lies in encoded prefix");
            compressed[position]=replacement[i];int filePosition=checked((int)b.PayloadOffset+position);
            container[filePosition]=replacement[i];changed.Add(filePosition);
        }
        var verification=new byte[original.Length];int written=LZ4.Instance.Decompress(compressed,verification);
        if(written!=expected.Length || !verification.AsSpan().SequenceEqual(expected))throw new InvalidDataException("Change also affects other bytes; refusing output");
        using(var f=new FileStream(destination,FileMode.CreateNew,FileAccess.Write)){f.Write(container);}
        return changed.ToArray();
    }
    public static void Init() {
        BlbUtils.InitKeys(CryptoHelper.Blb3RC4Key,CryptoHelper.Blb3SBox,CryptoHelper.Blb3ShiftRow,CryptoHelper.Blb3Key,CryptoHelper.Blb3Mul);
    }
    static byte[] ReadExact(BinaryReader r,int count) {
        if(count < 0 || count > 512*1024*1024) throw new InvalidDataException("Invalid size");
        var b=r.ReadBytes(count); if(b.Length!=count) throw new EndOfStreamException(); return b;
    }
    static string ReadZ(BinaryReader r) {
        var b=new List<byte>(); byte v; while((v=r.ReadByte())!=0) { if(b.Count>65536) throw new InvalidDataException("Path too long"); b.Add(v); }
        return Encoding.UTF8.GetString(b.ToArray());
    }
    public static ProbeBundle Inspect(string path) {
        using var r=new BinaryReader(System.IO.File.OpenRead(path));
        if(r.ReadUInt32()!=0x03626c42) throw new InvalidDataException("Not Blb3");
        int headerSize=r.ReadInt32(); r.ReadUInt32(); var key=ReadExact(r,16); var h=ReadExact(r,headerSize);
        BlbUtils.Decrypt(key,h);
        using var m=new MemoryStream(h); using var q=new BinaryReader(m);
        uint statedSize=q.ReadUInt32(); if(statedSize!=r.BaseStream.Length)throw new InvalidDataException("Container size does not match header"); int last=q.ReadInt32(); q.ReadUInt32(); q.ReadInt32(); q.ReadUInt32();
        int compression=q.ReadByte(); int shift=q.ReadByte(); if(shift>28) throw new InvalidDataException("Invalid block shift");
        int rawSize=1<<shift; if(last<0 || last>rawSize)throw new InvalidDataException("Final block exceeds declared block capacity"); m.Position=(m.Position+3)&~3L;
        int blocks=q.ReadInt32(), nodes=q.ReadInt32();
        if(blocks<0 || blocks>100000 || nodes<0 || nodes>100000) throw new InvalidDataException("Invalid directory counts");
        long bo=m.Position+q.ReadInt64(), no=m.Position+q.ReadInt64(), fo=m.Position+q.ReadInt64();
        m.Position=bo; var sizes=new int[blocks]; var raws=new int[blocks]; int previous=0;
        long total=0;
        for(int i=0;i<blocks;i++) { int end=q.ReadInt32(); sizes[i]=checked(end-previous); previous=end; raws[i]=i==blocks-1?last:rawSize; if(sizes[i]<0 || raws[i]<0) throw new InvalidDataException("Negative block size"); total+=raws[i]; }
        m.Position=no; var list=new List<ProbeNode>();
        for(int i=0;i<nodes;i++) { int offset=q.ReadInt32(),size=q.ReadInt32(); long po=m.Position+q.ReadInt64(), saved=m.Position; m.Position=po; string name=ReadZ(q); m.Position=saved; if(offset<0 || size<0 || (long)offset+size>total) throw new InvalidDataException("Node outside payload"); m.Position=fo+(i/32)*4;uint flags=((q.ReadUInt32()>>(i%32))&1)*4;m.Position=saved;list.Add(new ProbeNode{Path=name,Offset=offset,Size=size,Flags=flags}); }
        if(r.BaseStream.Position+previous!=r.BaseStream.Length) throw new InvalidDataException("Payload length mismatch");
        return new ProbeBundle{File=path,Compression=compression,CompressedSizes=sizes,RawSizes=raws,Nodes=list.ToArray(),PayloadOffset=r.BaseStream.Position,KeyHeader=key};
    }
    [DllImport("AnimeStudio.Ooz.dll",CallingConvention=CallingConvention.StdCall)]
    static extern int Ooz_Decompress(ref byte input,int inputSize,ref byte output,int outputSize,int fuzz,int crc,int verbose,IntPtr raw,int rawSize,IntPtr callback,IntPtr user,IntPtr memory,IntPtr memorySize,int phase);
    public static byte[] Extract(ProbeBundle b) {
        using var r=new BinaryReader(System.IO.File.OpenRead(b.File)); r.BaseStream.Position=b.PayloadOffset;
        using var output=new MemoryStream();
        for(int i=0;i<b.CompressedSizes.Length;i++) {
            int cs=b.CompressedSizes[i], rs=b.RawSizes[i]; var input=ReadExact(r,cs);
            int compression=cs==rs?0:b.Compression;
            if(compression!=9 || cs>6) BlbUtils.Decrypt(b.KeyHeader,input);
            if(compression==0) {output.Write(input);continue;}
            var raw=new byte[rs]; int written;
            if(compression==9) written=Ooz_Decompress(ref input[0],cs,ref raw[0],rs,1,0,0,IntPtr.Zero,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,3);
            else if(compression==2 || compression==3) written=LZ4.Instance.Decompress(input,raw);
            else throw new NotSupportedException("Compression "+compression);
            if(written!=rs) throw new InvalidDataException("Decompressed length mismatch"); output.Write(raw);
        }
        return output.ToArray();
    }
}



