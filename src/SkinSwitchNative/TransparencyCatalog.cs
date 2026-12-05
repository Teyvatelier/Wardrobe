using System.Text.Json;
namespace SkinSwitchNative;

internal record TransparentPreset(TextureSource Source,long MaterialId);
internal record TransparencyCatalog(TextureSource Shader,long ShaderId,Slot[] Prefabs,Dictionary<string,string[]> Routes,
    Dictionary<string,TextureSource> Materials,Dictionary<string,string> Files,TransparentPreset Preset=null,Dictionary<string,Slot> MaterialTargets=null){
    internal static readonly TransparencyCatalog Current=Load();
    static TransparencyCatalog Load(){
        using var stream=typeof(TransparencyCatalog).Assembly.GetManifestResourceStream("transparency.json");
        return stream==null?new(null,0,[],new(),new(),new()):JsonSerializer.Deserialize<TransparencyCatalog>(stream);
    }
}
