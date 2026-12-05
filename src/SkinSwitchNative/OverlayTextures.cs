using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    static bool DrawsScreenQuad(Dictionary<string,string> section)=>
        Ci.Equals(section.GetValueOrDefault("o0"),"set_viewport bb") && Ci.Equals(section.GetValueOrDefault("topology"),"triangle_strip") &&
        section.GetValueOrDefault("draw")?.Replace(" ","")=="4,0" && !section.ContainsKey("drawindexed");
    void IdentifyOverlayTextures(){
        var byName=sections.ToLookup(s=>s.Name,s=>s.Values,Ci);
        var overlays=sections.Where(s=>s.Name.StartsWith("CustomShader",StringComparison.OrdinalIgnoreCase) &&
            DrawsScreenQuad(s.Values)).Select(s=>s.Values).ToHashSet();
        if(overlays.Count==0)return;
        var calls=sections.SelectMany(s=>lines[s.Values].Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
            .Where(kv=>kv.Length==2 && Ci.Equals(kv[0],"run")).SelectMany(kv=>byName[kv[1]].Select(c=>(From:s.Values,To:c)))).ToArray();
        static HashSet<Dictionary<string,string>> Walk(IEnumerable<Dictionary<string,string>> starts,
            ILookup<Dictionary<string,string>,Dictionary<string,string>> edges){
            var seen=new HashSet<Dictionary<string,string>>();
            var todo=new Stack<Dictionary<string,string>>(starts);
            while(todo.TryPop(out var s))if(seen.Add(s))foreach(var n in edges[s])todo.Push(n);
            return seen;
        }
        var forward=calls.ToLookup(c=>c.From,c=>c.To);
        var screen=Walk(byName["Present"],forward);
        screen.IntersectWith(Walk(overlays,calls.ToLookup(c=>c.To,c=>c.From)));
        screen.ExceptWith(Walk(overrides,forward));
        var other=new HashSet<string>(Ci);
        var missingIcons=new HashSet<string>(Ci);
        var requiredElsewhere=new HashSet<string>(Ci);
        foreach(var (_,section) in sections)
            foreach(var line in lines[section]){
                var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                if(kv.Length!=2)continue;
                string resource=StripRef(kv[1]);
                bool icon=screen.Contains(section) && kv[0].StartsWith("ps-t",StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(kv[0].AsSpan(4),out int reg) && reg is >=64 and <128;
                if(missingResources.Count>0){
                    if(icon && missingResources.ContainsKey(resource))missingIcons.Add(resource);
                    else if(kv[1].Contains("Resource",StringComparison.OrdinalIgnoreCase))foreach(Match token in Regex.Matches(kv[1],@"\bResource[\w.-]+",RegexOptions.IgnoreCase))
                        if(missingResources.ContainsKey(token.Value))requiredElsewhere.Add(token.Value);
                }
                if(resources.GetValueOrDefault(resource).File is not {} f || !PngTexture.IsTexture(f.Name))continue;
                if(icon)OverlayTextures.Add(f.Name);
                else other.Add(f.Name);
            }
        OverlayTextures.ExceptWith(other);
        missingIcons.ExceptWith(requiredElsewhere);
        var optional=missingIcons.Select(id=>missingResources[id]).ToHashSet(Ci);
        optional.ExceptWith(missingResources.Where(p=>!missingIcons.Contains(p.Key)).Select(p=>p.Value));
        FileIssues.RemoveAll(optional.Contains);
    }
}
