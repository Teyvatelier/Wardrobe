using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // Some merged outfits use one integer index for their mesh and texture tables.
    // Recognize a pure two-branch sum of named inputs. Do not execute the INI.
    sealed record SelectorSum(string Target,string Test,int Expected,string[] Yes,string[] No) {
        internal IEnumerable<string> Inputs=>Yes.Concat(No).Where(t=>t.StartsWith('$')).Append(Test);
        internal void Apply(Dictionary<string,int> state){
            var terms=state[Test]==Expected?Yes:No;
            long value=terms.Sum(t=>t.StartsWith('$')?(long)state[t]:int.Parse(t));
            if(value<int.MinValue || value>int.MaxValue)throw new InvalidDataException(Locale.Text("computedSelector.TheSelectorValueIsOutOfRange"));
            state[Target]=(int)value;
        }
    }
    IEnumerable<SelectorSum> ComputedSelectors(HashSet<string> needed){
        var present=sections.Where(s=>Ci.Equals(s.Name,"Present")).ToArray();
        if(present.Length!=1)yield break;
        var commands=Commands(present[0].Values);
        int depth=0;
        for(int i=0;i<commands.Count;i++){
            string line=commands[i];
            if(Ci.Equals(line,"endif")){depth--;continue;}
            if(depth==0 && line.StartsWith('$')){
                var comparison=Regex.Match(line,@"^(\$\w+)\s*=\s*(\$\w+)\s*==\s*(-?\d+)$");
                string target=comparison.Groups[1].Value,input=comparison.Groups[2].Value;
                if(comparison.Success && needed.Contains(target) && defaults.ContainsKey(input) && !Ci.Equals(target,input) &&
                    int.TryParse(comparison.Groups[3].Value,out int expected) && sections.Where(s=>!Ci.Equals(s.Name,"Constants"))
                    .SelectMany(s=>Commands(s.Values)).Count(c=>Regex.IsMatch(c,@"^(?:(?:post|pre)\s+)?"+Regex.Escape(target)+@"\s*=",RegexOptions.IgnoreCase))==1)
                    yield return new(target,input,expected,["1"],["0"]);
            }
            if(!line.StartsWith("if ",StringComparison.OrdinalIgnoreCase))continue;
            if(depth++!=0 || i+4>=commands.Count || !Ci.Equals(commands[i+2],"else") || !Ci.Equals(commands[i+4],"endif"))continue;
            var test=SwitchCondition.Match(line);
            if(!test.Success || !int.TryParse(test.Groups[3].Value,out int val))continue;
            var yes=commands[i+1].Split('=',2,StringSplitOptions.TrimEntries);
            var no=commands[i+3].Split('=',2,StringSplitOptions.TrimEntries);
            if(yes.Length!=2 || no.Length!=2 || !Ci.Equals(yes[0],no[0]) || !needed.Contains(yes[0]))continue;
            var sum=new SelectorSum(yes[0],test.Groups[2].Value,val,yes[1].Split('+',StringSplitOptions.TrimEntries),no[1].Split('+',StringSplitOptions.TrimEntries));
            if(sum.Yes.Concat(sum.No).Any(t=>!defaults.ContainsKey(t) && !int.TryParse(t,out _)) ||
                !defaults.ContainsKey(sum.Test) || sum.Inputs.Contains(sum.Target,Ci))continue;
            if(commands.Count(c=>Regex.IsMatch(c,@"^(?:(?:post|pre)\s+)?"+Regex.Escape(sum.Target)+@"\s*=",RegexOptions.IgnoreCase))!=2)continue;
            yield return sum;
        }
    }
    static bool StateMarker(IEnumerable<string> commands)=>commands.All(line=>
        BranchLine.IsMatch(line) || Ci.Equals(line,"else") || Ci.Equals(line,"endif") ||
        Regex.IsMatch(line,@"^(?:hash|match_priority|\$\w+)\s*=",RegexOptions.IgnoreCase));

    // A renderer can report its own visibility to the next frame. Its mesh is
    // absent in a preview of the zero state, but must remain in the game bundle.
    Dictionary<MeshLayout,string> VisibilityMarkers(Costume costume,HashSet<string> states,out HashSet<string> direct){
        var result=new Dictionary<MeshLayout,string>();
        direct=new(Ci);
        var present=sections.Where(s=>Ci.Equals(s.Name,"Present")).ToArray();
        var writes=sections.SelectMany(s=>Commands(s.Values).Select(line=>(s.Values,Pair:line.Split('=',2,StringSplitOptions.TrimEntries))))
            .Where(p=>p.Pair.Length==2).ToLookup(p=>Regex.Replace(p.Pair[0],@"^(pre|post)\s+","",RegexOptions.IgnoreCase),Ci);
        // Some exporters read the renderer's presence flag directly, resetting it
        // after each frame instead of copying it to a second variable.
        foreach(string variable in states){
            var marks=writes[variable].Where(w=>overrides.Contains(w.Values) && Ci.Equals(w.Pair[0],variable) && w.Pair[1]=="1")
                .Select(w=>w.Values["hash"]).Distinct(Ci).ToArray();
            if(marks.Length!=1)continue;
            var component=costume.Components.FirstOrDefault(c=>c.Layout!=null && Ci.Equals(c.Position,marks[0]));
            if(component!=null && TracksPosition(variable,component.Position) && result.TryAdd(component.Layout,variable))
                direct.Add(variable);
        }
        foreach(var (_,frameSection) in present){
            var frame=Commands(frameSection);
            if(frame.Any(l=>BranchLine.IsMatch(l)))continue;
            for(int i=0;i<frame.Count-1;i++){
                var copy=frame[i].Split('=',2,StringSplitOptions.TrimEntries);
                var reset=frame[i+1].Split('=',2,StringSplitOptions.TrimEntries);
                if(copy.Length!=2 || reset.Length!=2)continue;
                var copyPhase=Regex.Match(copy[0],@"^(?:post|pre)\s+",RegexOptions.IgnoreCase);
                var resetPhase=Regex.Match(reset[0],@"^(?:post|pre)\s+",RegexOptions.IgnoreCase);
                if(!Ci.Equals(copyPhase.Value.Trim(),resetPhase.Value.Trim()))continue;
                copy[0]=copy[0][copyPhase.Length..];reset[0]=reset[0][resetPhase.Length..];
                if(!states.Contains(copy[0]) || !Ci.Equals(copy[1],reset[0]) || reset[1]!="0" ||
                    writes[copy[0]].Count()!=1 || !defaults.TryGetValue(copy[1],out int initial) || initial!=0)continue;
                var marks=writes[copy[1]].Where(p=>p.Values!=frameSection).ToArray();
                if(writes[copy[1]].Count()!=marks.Length+1 || marks.Length==0 ||
                    marks.Any(p=>!overrides.Contains(p.Values) || !Ci.Equals(p.Pair[0],copy[1]) || p.Pair[1]!="1" || Commands(p.Values).Any(BranchLine.IsMatch)))continue;
                foreach(var mark in marks){
                    var c=costume.Components.FirstOrDefault(c=>c.Layout!=null && Ci.Equals(c.Ib,mark.Values["hash"]));
                    if(c!=null && (c.Groups.Length==1 || !mark.Values.ContainsKey("match_first_index")))result.TryAdd(c.Layout,copy[0]);
                }
            }
        }
        return result;
    }

    bool SingleShaderDraw(string name){
        var shaders=sections.Where(s=>s.Name.StartsWith("CustomShader",StringComparison.OrdinalIgnoreCase) && Ci.Equals(s.Name,name)).ToArray();
        if(shaders.Length!=1)return false;
        var commands=Commands(shaders[0].Values);
        return commands.Count(l=>Regex.IsMatch(l,@"^drawindexed\s*=",RegexOptions.IgnoreCase))==1 &&
            commands.All(l=>Regex.IsMatch(l,@"^(?:(?:ps|blend(?:\[\d+\])?|blend_factor\[\d+\])\s*=|handling\s*=\s*skip$|drawindexed\s*=\s*auto$)",RegexOptions.IgnoreCase));
    }
}
