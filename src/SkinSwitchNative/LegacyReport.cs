using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

// Older skin.json files contain rendered sentences. Recognize whole historical
// messages and explicit report separators, never replace words inside filenames.
internal static class LegacyReport {
    static bool WasUsedInReports(string key) => key.AsSpan(0,key.IndexOf('.')) is
        "report" or "auxiliaryMeshes" or "blendDraws" or "characterCatalog" or "computedSelector" or
        "drawAtlas" or "drawCondition" or "formMaterials" or "linearShapeKeys" or "manifestForms" or
        "manifestLinks" or "manifestPresets" or "materialObjects" or "materialPasses" or "modManifest" or
        "multiMaterialDraws" or "nativeGeometry" or "nativeMaterialTexture" or "nativeTextures" or
        "optionalDraws" or "outfitAssignmentTable" or "packageSettings" or "packLayout" or "pngTexture" or
        "sharedMaterials" or "skinArchive" or "staticLookPlan" or "staticMeshDraws" or "surfaceMask" or
        "transparentPrefab" or "wardrobeLibrary";

    sealed record Pattern(string Key,string Anchor,Regex Expression,int Count);
    static readonly Regex field=new(@"\{(\d+)(?::[^{}]+)?\}");
    sealed class Catalog {
        internal readonly Dictionary<string,string> Exact=new(StringComparer.Ordinal);
        internal readonly List<Pattern> Patterns=[];
        internal Catalog() {
            using var resource=typeof(LegacyReport).Assembly.GetManifestResourceStream("legacy-report-uk.json");
            var ukrainian=JsonSerializer.Deserialize<Dictionary<string,string>>(resource);
            foreach(var (key,line) in Locale.English.Concat(ukrainian)){
                if(!WasUsedInReports(key) || key is "report.detail" or "modManifest.Hidden")continue;
                var fields=field.Matches(line);
                if(fields.Count==0){Exact.TryAdd(line,key);continue;}
                int start=0,count=0;
                var parts=new List<string>();var literals=new List<string>();
                foreach(Match item in fields){
                    var literal=line[start..item.Index];literals.Add(literal);parts.Add(Regex.Escape(literal));
                    int index=int.Parse(item.Groups[1].Value);count=Math.Max(count,index+1);
                    parts.Add("(?<v"+index+">.*?)");start=item.Index+item.Length;
                }
                var tail=line[start..];literals.Add(tail);parts.Add(Regex.Escape(tail));
                var anchor=literals.MaxBy(x=>x.Length);
                if(string.IsNullOrWhiteSpace(anchor))continue;
                Patterns.Add(new(key,anchor,new Regex(@"\A"+string.Concat(parts)+@"\z",
                    RegexOptions.NonBacktracking|RegexOptions.Singleline),count));
            }
            Patterns.Sort((a,b)=>b.Anchor.Length.CompareTo(a.Anchor.Length));
        }
    }
    static readonly Lazy<Catalog> templates=new(()=>new());
    internal static ReportMessage Read(string line) => Parse(line??"",0)??new(Literal:line??"");
    static ReportMessage Parse(string line,int depth) {
        if(depth>12 || line.Length==0)return null;
        var catalog=templates.Value;
        if(catalog.Exact.TryGetValue(line,out var key))return new(Key:key);
        // A saved report may wrap another warning in a path, possibly more than once.
        const string separator=" — ";
        int split=line.IndexOf(separator,StringComparison.Ordinal);
        for(int at=split;at>0;at=line.IndexOf(separator,at+separator.Length,StringComparison.Ordinal)){
            // A file or directory name may itself contain the report separator.
            ReadOnlySpan<char> ext=Path.GetExtension(line.AsSpan(0,at));
            if(ext.Length is <2 or >12 || ext[1..].ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"))
                continue;
            if(Parse(line[(at+separator.Length)..],depth+1) is {} nested)
                return Detail(new(Literal:line[..at]),nested);
            break;
        }
        foreach(var p in catalog.Patterns){
            if(!line.Contains(p.Anchor,StringComparison.Ordinal))continue;
            var match=p.Expression.Match(line);
            if(!match.Success)continue;
            var args=new ReportMessage[p.Count];
            for(int i=0;i<args.Length;i++){
                string value=match.Groups["v"+i].Value;
                bool nestedArgument=(p.Key,i) is ("surfaceMask.TransparencySkipped",1) or
                    ("wardrobeLibrary.TransparencyWasSkippedForThisLook",0) or ("wardrobeLibrary.CouldNotRead",1) or
                    ("report.withCommands",0);
                if(p.Key=="wardrobeLibrary.WardrobeHasNoVerifiedGameResourceForThis" && i==0){
                    int at=value.IndexOf(separator,StringComparison.Ordinal);
                    if(at>0 && catalog.Exact.TryGetValue(value[..at],out var role) && role.StartsWith("characterCatalog.")){
                        args[i]=Detail(new(Key:role),new(Literal:value[(at+separator.Length)..]));continue;
                    }
                }
                args[i]=(nestedArgument?Parse(value,depth+1):null)??new(Literal:value);
            }
            return new(Key:p.Key,Args:args);
        }
        if(split>0 && catalog.Exact.TryGetValue(line[(split+separator.Length)..],out var reason) &&
            reason is "modManifest.TheModReassignsIndicesOrMaterialsBetweenDraw" or "modManifest.TheTriangleRangesDependOnUnsupportedCommands")
            return Detail(catalog.Exact.GetValueOrDefault(line[..split])=="modManifest.Model"?new(Key:"modManifest.Model"):new(Literal:line[..split]),new(Key:reason));
        return null;
    }
    static ReportMessage Detail(ReportMessage label,ReportMessage detail) => new(Key:"report.detail",Args:[label,detail]);
}
