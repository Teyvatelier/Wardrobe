using System.Buffers.Binary;
using System.Numerics;

namespace SkinSwitchNative;

internal static class AuxiliaryMeshes {
    static int I(ReadOnlySpan<byte> bytes,int at)=>BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);

    // The draw hash covers the stream bytes and the six fields of its D3D11 descriptor.
    internal static uint Fingerprint(ReadOnlySpan<byte> data,uint bindFlags=0x8a) =>
        ResourceFingerprint(data,[(uint)data.Length,0,bindFlags,0,0,0]);

    internal static uint ResourceFingerprint(ReadOnlySpan<byte> data,ReadOnlySpan<uint> descriptor) {
        uint crc=uint.MaxValue;
        int at=0;
        for(;at+4<=data.Length;at+=4)crc=BitOperations.Crc32C(crc,BinaryPrimitives.ReadUInt32LittleEndian(data[at..]));
        for(;at<data.Length;at++)crc=BitOperations.Crc32C(crc,data[at]);
        foreach(uint field in descriptor)crc=BitOperations.Crc32C(crc,field);
        return ~crc;
    }
    // Validate the stock submesh layout independently of its blend shapes or vertex layout.
    static bool Descriptors(ReadOnlySpan<byte> mesh,out int start,out int groups,out int bytes) {
        start=groups=bytes=0;
        if(mesh.Length<12 || I(mesh,0)<0 || I(mesh,0)>mesh.Length-8)return false;
        start=(I(mesh,0)+7)&~3;groups=I(mesh,start);start+=4;
        if(groups is <1 or >64 || groups*48>mesh.Length-start)return false;
        for(int g=0;g<groups;g++) {
            int d=start+48*g,count=I(mesh,d+4);
            if(I(mesh,d)!=bytes || I(mesh,d+8)!=0 || I(mesh,d+12)!=0 ||
                count<0 || count%3!=0 || count>(mesh.Length-bytes)/2)return false;
            bytes+=2*count;
        }
        return bytes>0;
    }
    static bool CoversVertices(ReadOnlySpan<byte> mesh,int start,int groups,ReadOnlySpan<byte> indices) {
        for(int g=0;g<groups;g++) {
            int d=start+48*g,first=I(mesh,d+16),length=I(mesh,d+20);
            if(first<0 || length<0 || first>65536-length)return false;
            var sub=indices.Slice(I(mesh,d),2*I(mesh,d+4));
            for(int at=0;at<sub.Length;at+=2) {
                int v=BinaryPrimitives.ReadUInt16LittleEndian(sub[at..]);
                if(v<first || v-first>=length)return false;
            }
        }
        return true;
    }

    internal static void Hide(byte[] stock,ProbeObject[] objects,List<PartFiles> parts,Dictionary<long,byte[]> updates,List<string> notes) {
        var wanted=new HashSet<uint>();var matched=new HashSet<uint>();
        var anchors=parts.Select(p=>p.Layout.ObjectId).ToHashSet();
        var requests=parts.SelectMany(p=>p.Hides??[]).Select(h=>Convert.ToUInt32(h.Hash,16)).ToHashSet();
        foreach(var p in parts.Where(p=>p.Hides?.Length>0)) {
            var o=objects.Single(o=>o.ID==p.Layout.ObjectId);
            var raw=stock.AsSpan(o.Offset,o.Size);int at=p.Layout.IndexField;
            if(!Descriptors(raw,out _,out _,out int count) || at<0 || at>raw.Length-4-count || I(raw,at)!=count)continue;
            uint anchor=Fingerprint(raw.Slice(at+4,count));
            foreach(var h in p.Hides)if(Convert.ToUInt32(h.Anchor,16)==anchor)wanted.Add(Convert.ToUInt32(h.Hash,16));
        }
        var found=new Dictionary<uint,List<(ProbeObject Obj,int Start,int Groups)>>();
        foreach(var o in objects.Where(o=>o.ClassID==43 && !anchors.Contains(o.ID) && wanted.Count>0)) {
            var raw=stock.AsSpan(o.Offset,o.Size);
            if(!Descriptors(raw,out int start,out int groups,out int bytes))continue;
            var first=new int[groups];
            for(int g=0;g<groups;g++)first[g]=I(raw,start+48*g)/2;
            for(int at=start+48*groups;at<=raw.Length-4-bytes;at+=4) {
                if(I(raw,at)!=bytes)continue;
                var indices=raw.Slice(at+4,bytes);
                uint hash=Fingerprint(indices);
                if(!wanted.Contains(hash) || !parts.SelectMany(p=>p.Hides??[]).Any(rule=>Convert.ToUInt32(rule.Hash,16)==hash &&
                    (rule.First==null || first.SequenceEqual(rule.First))) || !CoversVertices(raw,start,groups,indices))continue;
                if(!found.TryGetValue(hash,out var list))found[hash]=list=[];
                list.Add((o,start,groups));
            }
        }
        var byObject=found.Values.SelectMany(hits=>hits).ToLookup(hit=>hit.Obj.ID);
        foreach(var (hash,hits) in found.Where(pair=>pair.Value.Count==1 && byObject[pair.Value[0].Obj.ID].Count()==1)) {
            var (o,start,groups)=hits[0];
            var mesh=stock.AsSpan(o.Offset,o.Size).ToArray();
            for(int g=0;g<groups;g++)mesh.AsSpan(start+48*g+4,4).Clear();
            updates[o.ID]=mesh;matched.Add(hash);
        }
        if(requests.Except(matched).Any())notes?.Add(Locale.Text("auxiliaryMeshes.SomeHiddenPartsCouldNotBeMatchedTo"));
    }
}
