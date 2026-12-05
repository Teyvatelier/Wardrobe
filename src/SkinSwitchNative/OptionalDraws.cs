using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // A namespaced write in a companion INI can target a variable in this file.
    static readonly Regex VariableWrite=new(@"^[ \t]*(?:(?:global|persist|local|pre|post)[ \t]+)*\$(?:\\[\w./\\-]*\\)?(\w+)[ \t]*(?==|\[|;|\r?$)",RegexOptions.Multiline|RegexOptions.IgnoreCase);
    static readonly Regex OptionalGuard=new(@"^if\s+(\$\w+)\s*==\s*(0|[1-9]\d*)$",RegexOptions.IgnoreCase);
    static readonly Regex IndexRange=new(@"^drawindexed\s*=\s*[1-9]\d*\s*,\s*\d+\s*,\s*0$",RegexOptions.IgnoreCase);
    internal static IEnumerable<string> VariableWrites(string text)=>VariableWrite.Matches(text).Select(m=>"$"+m.Groups[1].Value);

    IEnumerable<string> DrawableCommands(string text,Func<string,bool> packageWrites,string path){
        var written=VariableWrites(text).ToHashSet(Ci);
        var omitted=new SortedSet<string>(Ci);
        var zero=new SortedSet<string>(Ci);
        var input=text.Split('\n');
        bool drawing=false;
        static string Command(string line){
            int comment=line.IndexOf(';');
            return (comment<0?line:line[..comment]).Trim();
        }
        for(int i=0;i<input.Length;i++){
            string line=Command(input[i]);
            if(line.StartsWith('['))drawing=line.StartsWith("[TextureOverride",StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("[CommandList",StringComparison.OrdinalIgnoreCase);
            if(drawing && line.StartsWith("if",StringComparison.OrdinalIgnoreCase)){
                var guard=OptionalGuard.Match(line);
                var flag=guard.Groups[1].Value;
                if(guard.Success && !written.Contains(flag)){
                    // Only omit a standalone opt-in block made entirely of draw ranges.
                    // Preserve else branches, resource bindings and runtime expressions for the full parser.
                    int end=i+1;bool hasRange=false;
                    for(;end<input.Length;end++){
                        string next=Command(input[end]);
                        if(next.Length==0)continue;
                        if(!IndexRange.IsMatch(next))break;
                        hasRange=true;
                    }
                    if(hasRange && end<input.Length && Ci.Equals(Command(input[end]),"endif") && packageWrites?.Invoke(flag)!=true){
                        if(guard.Groups[2].Value=="0"){
                            zero.Add(flag);
                            for(int j=i+1;j<end;j++)yield return input[j];
                        }else{
                            omitted.Add(flag);
                            yield return "drawindexed = 0";
                        }
                        i=end;
                        continue;
                    }
                }
            }
            yield return input[i];
        }
        omitted.ExceptWith(zero);
        if(omitted.Count>0)DrawIssues.Add(Locale.Text("optionalDraws.SkippedPartsWithNoSelectorValuesInThe", Path.GetFileName(path), string.Join(", ",omitted)));
        if(zero.Count>0)DrawIssues.Add(Locale.Text("optionalDraws.UsedTheInitialValue0ForUndeclaredSelectors", Path.GetFileName(path), string.Join(", ",zero)));
    }
}
