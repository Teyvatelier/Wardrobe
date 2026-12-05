using System.Globalization;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    readonly Dictionary<string,byte> blendDraws=new(Ci);

    void ReadBlendDraws(){
        var candidates=sections.Where(s=>s.Name.StartsWith("CustomShader",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(candidates.Length==0)return;
        var called=sections.Where(s=>s.Name.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase) ||
            s.Name.StartsWith("CommandList",StringComparison.OrdinalIgnoreCase)).SelectMany(s=>Commands(s.Values))
            .Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries)).Where(p=>p.Length==2 && Ci.Equals(p[0],"run")).Select(p=>p[1]).ToHashSet(Ci);
        foreach(var group in candidates.GroupBy(s=>s.Name,Ci)){
            var definitions=group.ToArray();
            if(definitions.Length==1 && ConstantBlend(Commands(definitions[0].Values)) is byte opacity)
                blendDraws.Add(group.Key,opacity);
            else if(called.Contains(group.Key) && definitions.Any(s=>!DrawsScreenQuad(s.Values) &&
                s.Values.Keys.Any(k=>Ci.Equals(k,"blend") || Ci.Equals(k,"blend[0]"))))
                DrawIssues.Add(Locale.Text("blendDraws.TheGameSMaterialCouldNotReproduceThe", group.Key));
        }
    }

    // Recognize a fixed-function draw by its equation, without executing any
    // shader code. One native opacity is valid only for equal RGB coefficients.
    internal static byte? ConstantBlend(IEnumerable<string> commands){
        var factors=new decimal?[4];
        bool? inverse=null;
        bool drawn=false,skip=false;
        foreach(string line in commands){
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2)return null;
            string key=pair[0].ToLowerInvariant(),value=pair[1];
            switch(key){
                case "blend":case "blend[0]":
                    if(inverse.HasValue)return null;
                    inverse=Regex.Replace(value.ToUpperInvariant(),@"\s+"," ") switch {
                        "ADD BLEND_FACTOR INV_BLEND_FACTOR"=>false,
                        "ADD INV_BLEND_FACTOR BLEND_FACTOR"=>true,
                        _=>(bool?)null};
                    if(!inverse.HasValue)return null;
                    break;
                case "handling":
                    if(skip || !Ci.Equals(value,"skip"))return null;
                    skip=true;break;
                case "drawindexed":
                    if(drawn || !Ci.Equals(value,"auto"))return null;
                    drawn=true;break;
                default:
                    var channel=Regex.Match(key,@"^blend_factor\[([0-3])\]$");
                    if(!channel.Success || !decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) || n<0 || n>1)return null;
                    int i=channel.Groups[1].Value[0]-'0';
                    if(factors[i].HasValue)return null;
                    factors[i]=n;break;
            }
        }
        if(!drawn || !skip || !inverse.HasValue || factors[0] is not decimal rgb || factors[1]!=rgb || factors[2]!=rgb)return null;
        return (byte)decimal.Round(255*(inverse.Value?1-rgb:rgb),0,MidpointRounding.AwayFromZero);
    }

    SurfaceMask ReadBlendSurface(IEnumerable<string> commands,string diffuse,int group){
        if(diffuse==null)return null;
        byte? opacity=null;
        foreach(string line in commands){
            var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(kv.Length!=2)return null;
            var key=kv[0].ToLowerInvariant();
            if(key=="run" && blendDraws.TryGetValue(kv[1],out var alpha)){
                if(opacity.HasValue)return null;
                opacity=alpha;
            }else if(key.StartsWith('$') || key is "hash" or "match_first_index" or "match_priority" or "handling" ||
                DrawBinding.IsMatch(key) || key=="run" && IsMaterialSetup(kv[1]))continue;
            else return null; // Another draw or an unknown call may use a different blend state.
        }
        return opacity.HasValue?new(group,null,diffuse,opacity.Value):null;
    }
}
