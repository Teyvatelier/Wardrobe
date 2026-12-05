using System.Numerics;
using System.Runtime.InteropServices;

namespace SkinSwitchNative;

// Unity stores each skinned mesh in its renderer's local coordinate system.
// Bind poses for the same bone map two such spaces into the same bone space.
internal sealed class PreviewBindPose {
    readonly Dictionary<uint,Matrix4x4> bones=new();

    internal static PreviewBindPose Read(ReadOnlySpan<byte> mesh){
        int at=0;
        static bool SkipArray(ReadOnlySpan<byte> data,ref int at,int elementSize,bool align=false){
            if(at>data.Length-4)return false;
            int count=BitConverter.ToInt32(data[at..]);
            long end=at+4L+(long)count*elementSize;
            if(align)end=(end+3)&~3L;
            if(count<0 || end>data.Length)return false;
            at=(int)end;
            return true;
        }
        // Name, submeshes and blend shape data precede the bind poses.
        if(!SkipArray(mesh,ref at,1,true) || !SkipArray(mesh,ref at,48) ||
            !SkipArray(mesh,ref at,40) || !SkipArray(mesh,ref at,12) || at>mesh.Length-4)return null;
        int channels=BitConverter.ToInt32(mesh[at..]);at+=4;
        if(channels<0 || channels>(mesh.Length-at)/16)return null;
        for(int i=0;i<channels;i++){
            if(!SkipArray(mesh,ref at,1,true) || at>mesh.Length-12)return null;
            at+=12;
        }
        if(!SkipArray(mesh,ref at,4) || at>mesh.Length-4)return null;
        int poses=BitConverter.ToInt32(mesh[at..]);at+=4;
        if(poses is <1 or >1024 || at+68L*poses+4>mesh.Length)return null;
        int hashes=at+64*poses;
        if(BitConverter.ToInt32(mesh[hashes..])!=poses)return null;
        var rig=new PreviewBindPose();
        for(int i=0;i<poses;i++){
            uint hash=BitConverter.ToUInt32(mesh[(hashes+4+4*i)..]);
            // Serialized matrices multiply column vectors. Numerics uses row vectors.
            var pose=Matrix4x4.Transpose(MemoryMarshal.Read<Matrix4x4>(mesh[(at+64*i)..]));
            if(hash!=0 && !rig.bones.TryAdd(hash,pose))return null;
        }
        return rig;
    }

    static bool Close(Matrix4x4 a,Matrix4x4 b){
        const float tolerance=0.0002f;
        return Vector3.DistanceSquared(a.Translation,b.Translation)<tolerance*tolerance &&
            new Vector3(a.M11-b.M11,a.M12-b.M12,a.M13-b.M13).LengthSquared()<tolerance*tolerance &&
            new Vector3(a.M21-b.M21,a.M22-b.M22,a.M23-b.M23).LengthSquared()<tolerance*tolerance &&
            new Vector3(a.M31-b.M31,a.M32-b.M32,a.M33-b.M33).LengthSquared()<tolerance*tolerance;
    }
    static bool Affine(Matrix4x4 m)=>m.M14==0 && m.M24==0 && m.M34==0 && MathF.Abs(m.M44-1)<0.0001f &&
        float.IsFinite(m.GetDeterminant()) && float.IsFinite(m.Translation.LengthSquared());

    internal void Align(PreviewVertex[] vertices,PreviewBindPose body){
        Matrix4x4? transform=null;
        foreach(var (hash,local) in bones){
            if(!body.bones.TryGetValue(hash,out var target))continue;
            if(!Affine(local) || !Affine(target) || !Matrix4x4.Invert(target,out var inverse))return;
            var next=local*inverse;
            if(!Affine(next) || transform.HasValue && !Close(transform.Value,next))return;
            transform=next;
        }
        if(transform is not {} position || Close(position,Matrix4x4.Identity) || !Matrix4x4.Invert(position,out var back))return;
        var normalTransform=Matrix4x4.Transpose(back);
        for(int i=0;i<vertices.Length;i++){
            var v=vertices[i];
            var normal=Vector3.TransformNormal(v.Normal,normalTransform);
            vertices[i]=v with {Position=Vector3.Transform(v.Position,position),Normal=normal.LengthSquared()>0?Vector3.Normalize(normal):normal};
        }
    }
}
