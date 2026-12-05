using System.Buffers.Binary;
using System.Text;

namespace SkinSwitchNative;

// A native prefab uses Unity serialized file v17. Preserve existing type records, script references,
// external references and path IDs when adding local objects to the same serialized file.
internal sealed class MaterialObjects {
    internal readonly byte[] Raw;
    internal readonly ProbeObject[] Objects;
    readonly List<byte[]> types=[],external=[];
    readonly int typeCount,objectsEnd,extCount,extEnd,metadataEnd,data;
    readonly Dictionary<long,(byte[] Bytes,int Type)> added=[];
    internal static int I(byte[] b,int p)=>BitConverter.ToInt32(b,p);
    internal static long L(byte[] b,int p)=>BitConverter.ToInt64(b,p);
    internal static void Put(byte[] b,int p,int n)=>BitConverter.TryWriteBytes(b.AsSpan(p,4),n);
    internal static void Ref(byte[] b,int p,int file,long id){Put(b,p,file);BitConverter.TryWriteBytes(b.AsSpan(p+4,8),id);}
    internal static int Align(int n)=>(n+3)&~3;
    internal static void Check(bool ok){if(!ok)throw new InvalidDataException(Locale.Text("materialObjects.UnsupportedGameMaterialLayoutOrModelBinding"));}
    internal static int AfterString(byte[] b,int at){int size=I(b,at);Check(size>=0&&size<=b.Length-at-4);return at+4+Align(size);}
    static int Big(byte[] b,int p)=>BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p));
    public MaterialObjects(byte[] raw){
        Raw=raw;Objects=SerializedProbe.Objects(raw);
        data=Big(raw,12);metadataEnd=20+Big(raw,0);
        int version=Array.IndexOf(raw,(byte)0,20);
        Check(Big(raw,8)==17&&raw[16]==0&&raw[17]==0&&version>=20&&raw[version+5]==0&&metadataEnd<=data);
        typeCount=version+6;int n=I(raw,typeCount),p=typeCount+4;Check(n is >0 and <10000);
        for(int i=0;i<n;i++){int end=p+(I(raw,p)==114?39:23);types.Add(raw[p..end]);p=end;}
        Check(I(raw,p)==Objects.Length);
        objectsEnd=Objects.Max(o=>o.SizeField)+8;
        int scripts=I(raw,objectsEnd);Check(scripts>=0&&scripts<10000);
        extCount=objectsEnd+4+12*scripts;p=extCount+4;
        int count=I(raw,extCount);Check(count>=0&&count<10000);
        for(int i=0;i<count;i++){
            int start=p;Check(raw[p]==0);p=Array.IndexOf(raw,(byte)0,p+21)+1;Check(p>start+21&&p<=metadataEnd);
            external.Add(raw[start..p]);
        }
        extEnd=p;
    }
    internal string Cab(int i)=>Path.GetFileName(Encoding.ASCII.GetString(external[i-1],21,external[i-1].Length-22));
    internal int FileId(byte[] entry){
        string path=Encoding.ASCII.GetString(entry,21,entry.Length-22);int found=external.FindIndex(e=>Encoding.ASCII.GetString(e,21,e.Length-22).Equals(path,StringComparison.OrdinalIgnoreCase));
        if(found>=0)return found+1;
        external.Add(entry);return external.Count;
    }
    internal int ImportFile(MaterialObjects source,int idx){Check(idx>0&&idx<=source.external.Count);return FileId(source.external[idx-1]);}
    internal long FreeId(long preferred){
        while(added.ContainsKey(preferred)||Objects.Any(o=>o.ID==preferred))preferred=checked(preferred-1);
        return preferred;
    }
    internal void Add(long id,MaterialObjects src,ProbeObject obj,byte[] content){
        Check(FreeId(id)==id);
        byte[] type=src.types[I(src.Raw,obj.SizeField+4)];
        int index=types.FindIndex(t=>t.AsSpan().SequenceEqual(type));
        if(index<0){index=types.Count;types.Add(type);}
        added.Add(id,(content,index));
    }
    internal byte[] Bytes(ProbeObject obj)=>Raw.AsSpan(obj.Offset,obj.Size).ToArray();
    internal byte[] Finish(Dictionary<long,byte[]> updates){
        byte[] baseRaw=NativeGeometry.ReplaceObjects(Raw,Objects,updates);var os=SerializedProbe.Objects(baseRaw);
        using var meta=new MemoryStream();using var writer=new BinaryWriter(meta);
        writer.Write(baseRaw,0,typeCount);writer.Write(types.Count);foreach(var t in types)writer.Write(t);
        writer.Write(os.Length+added.Count);while(meta.Position%4!=0)writer.Write((byte)0);
        var records=os.ToDictionary(o=>o.ID,o=>(o.Offset-data,o.Size,I(baseRaw,o.SizeField+4)));
        using var body=new MemoryStream();body.Write(baseRaw,data,baseRaw.Length-data);
        foreach(var (id,obj) in added){
            while(body.Length%8!=0)body.WriteByte(0);
            records.Add(id,((int)body.Length,obj.Bytes.Length,obj.Type));body.Write(obj.Bytes);
        }
        foreach(var (id,(offset,size,type)) in records.OrderBy(p=>p.Key)){writer.Write(id);writer.Write(offset);writer.Write(size);writer.Write(type);}
        writer.Write(baseRaw,objectsEnd,extCount-objectsEnd);writer.Write(external.Count);foreach(var e in external)writer.Write(e);
        writer.Write(baseRaw,extEnd,metadataEnd-extEnd);
        int last=(int)meta.Length,start=Math.Max(data,(last+15)&~15);meta.SetLength(start);meta.Position=start;body.Position=0;body.CopyTo(meta);
        var result=meta.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(result,last-20);BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4),result.Length);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(12),start);
        var check=SerializedProbe.Objects(result);Check(check.Length==records.Count&&check.All(o=>o.Size==records[o.ID].Item2));
        return result;
    }
}
