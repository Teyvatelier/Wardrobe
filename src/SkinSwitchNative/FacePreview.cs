using System.Text.Json;
using System.Numerics;

namespace SkinSwitchNative;

// The stock prefab supplies the diffuse material for each facial submesh (including
// pupils on a separate mesh). These bindings are only used to draw the wardrobe.
internal record FacePreview(Dictionary<string,Dictionary<string,string[]>> Meshes,Dictionary<string,TextureSource> Textures) {
    internal static readonly FacePreview Current=Load();
    static FacePreview Load(){
        using var stream=typeof(FacePreview).Assembly.GetManifestResourceStream("preview-faces.json");
        return JsonSerializer.Deserialize<FacePreview>(stream);
    }
    internal static bool IsPart(string name)=>name is "Face" or "Face_Eye" or "Brow" or "Pupil" or "EyeStar" or "Eyes";
    // An empty material array marks a renderer disabled in the original prefab.
    internal string[] Materials(string mesh,string name)=>Meshes.GetValueOrDefault(mesh)?.GetValueOrDefault(name);

    internal static bool[] ShellVertices(PreviewVertex[] vertices,ReadOnlySpan<byte> stream,int stride){
        var shell=new bool[vertices.Length];
        var visible=new Dictionary<Vector2,Vector3>();
        for(int i=0;i<vertices.Length;i++){
            var uv=vertices[i].Uv;
            var bytes=stream[(i*stride+20)..];
            var tag=new Vector2(BitConverter.ToSingle(bytes),BitConverter.ToSingle(bytes[4..]));
            // Some exporters leave a tiny UV offset on the untagged layer.
            // The copied UVs and coincident surface positions below corroborate it.
            const float nearOrigin=1f/4096;
            if(tag.LengthSquared()<=nearOrigin*nearOrigin)visible.TryAdd(uv,vertices[i].Position);
            // A closed-eye layer can carry a slightly displaced copy of the
            // face UVs. Require matching surface positions below as well.
            else if(Vector2.DistanceSquared(tag,uv)<=1f/(128*128))shell[i]=true;
            else return null;
        }
        // Repeated positions and UVs on both layers distinguish this arrangement
        // from independent pieces which happen to use different UV channels.
        int shared=0;
        for(int i=0;i<vertices.Length;i++)
            if(shell[i] && visible.TryGetValue(vertices[i].Uv,out var position) &&
                Vector3.DistanceSquared(position,vertices[i].Position)<1e-8f && ++shared>=3)return shell;
        return null;
    }

    internal static int[] VisibleTriangles(int[] indices,bool[] shell){
        int keep=0;
        for(int i=0;i<indices.Length;i+=3){
            bool layer=shell[indices[i]];
            if(shell[indices[i+1]]!=layer || shell[indices[i+2]]!=layer)return indices;
            if(!layer)keep+=3;
        }
        if(keep==0 || keep==indices.Length)return indices;
        var visible=new int[keep];
        for(int i=0,at=0;i<indices.Length;i+=3){
            if(shell[indices[i]])continue;
            indices.AsSpan(i,3).CopyTo(visible.AsSpan(at));at+=3;
        }
        return visible;
    }
}
