using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    // A preset bank copies a complete row into the fields tested by drawindexed.
    // Compile only local integer tests and copies. Other frame and shader commands
    // never enter this evaluator.
    sealed class AssignmentBlock {
        internal readonly HashSet<string> Targets=new(Ci),Sources=new(Ci),Terms=new(Ci);
        internal HashSet<string> Always=new(Ci);
        internal int WriteCount=>program.Count(p=>p.Op=="set");
        readonly List<(string Op,string Field,string Source,int Number,Func<Dictionary<string,int>,bool> Test)> program=[];

        internal static AssignmentBlock Parse(List<string> lines,int start,int end,Dictionary<string,int> declared){
            var block=new AssignmentBlock();
            var branches=new Stack<(HashSet<string> Before, List<HashSet<string>> Arms,bool HasElse)>();
            for(int i=start;i<=end;i++){
                string line=lines[i];
                var branch=BranchLine.Match(line);
                string op=branch.Success?(Ci.Equals(branch.Groups[1].Value,"if")?"if":"elif"):line.ToLowerInvariant();
                Func<Dictionary<string,int>,bool> test=null;
                if(branch.Success){
                    DrawCondition expression;
                    try{expression=DrawCondition.Parse(branch.Groups[2].Value);}catch(InvalidDataException){return null;}
                    var terms=new Dictionary<string,(string Key,string Op,int Value)>(Ci);
                    foreach(string term in expression.Terms()){
                        var m=ParseTest(term);
                        if(!m.Success || !declared.ContainsKey(m.Groups[1].Value) || !int.TryParse(m.Groups[3].Value,out int n))return null;
                        block.Terms.Add(term);terms[term]=(m.Groups[1].Value,m.Groups[2].Value,n);
                    }
                    test=state=>expression.Evaluate(t=>{var c=terms[t];return Compare(state[c.Key],c.Op,c.Value);});
                }
                if(op=="if"){
                    branches.Push((block.Always,[],false));block.Always=new(Ci);
                }else if(op is "elif" or "else" or "endif"){
                    if(!branches.TryPop(out var b) || b.HasElse && op!="endif")return null;
                    b.Arms.Add(block.Always);
                    if(op=="endif"){
                        block.Always=b.Before;
                        if(b.HasElse){
                            var common=b.Arms[0];foreach(var arm in b.Arms.Skip(1))common.IntersectWith(arm);
                            block.Always.UnionWith(common);
                        }
                    }else{branches.Push((b.Before,b.Arms,op=="else"));block.Always=new(Ci);}
                }else{
                    var kv=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(kv.Length!=2 || !declared.ContainsKey(kv[0]))return null;
                    string source=null;
                    if(!int.TryParse(kv[1],out int number)){
                        if(!declared.ContainsKey(kv[1]))return null;
                        source=kv[1];block.Sources.Add(source);
                    }
                    block.Targets.Add(kv[0]);block.Always.Add(kv[0]);
                    block.program.Add(("set",kv[0],source,number,null));continue;
                }
                block.program.Add((op,null,null,0,test));
            }
            return branches.Count==0 && block.Targets.Count>0?block:null;
        }
        internal void Apply(Dictionary<string,int> values,HashSet<string> reads=null){
            var stack=new Stack<(bool Parent,bool Taken)>();bool active=true;
            foreach(var step in program){
                switch(step.Op){
                    case "if":
                        bool pass=active && step.Test(values);
                        stack.Push((active,pass));active=pass;break;
                    case "elif":case "else":
                        var prior=stack.Pop();
                        active=prior.Parent && !prior.Taken && (step.Test==null || step.Test(values));
                        stack.Push((prior.Parent,prior.Taken||active));break;
                    case "endif":active=stack.Pop().Parent;break;
                    default:
                        if(!active)break;
                        if(step.Source!=null)reads?.Add(step.Source);
                        values[step.Field]=step.Source==null?step.Number:values[step.Source];break;
                }
            }
        }
    }
    sealed record OutfitTable(AssignmentBlock Bank,AssignmentBlock[] Updates,Dictionary<string,int> Declared){
        internal HashSet<string> Drivers=>Bank.Terms.Select(t=>ParseTest(t).Groups[1].Value).ToHashSet(Ci);
        internal void Resolve(Dictionary<string,int> state,HashSet<string> reads=null){
            // Some exporters derive a detail during a mesh draw and copy it back
            // into the active row on the next frame. Require a stable static look.
            var changed=Updates.SelectMany(b=>b.Targets).Distinct(Ci).ToArray();
            for(int pass=0;pass<12;pass++){
                Bank.Apply(state,reads);
                var before=changed.Select(k=>state[k]).ToArray();
                foreach(var update in Updates)update.Apply(state);
                if(changed.Select((k,i)=>state[k]==before[i]).All(v=>v))return;
            }
            throw new InvalidDataException(Locale.Text("outfitAssignmentTable.TheOutfitConditionsDoNotProduceAStable"));
        }
    }
    OutfitTable OutfitAssignments(HashSet<string> render,Dictionary<string,string>[] roots){
        var present=sections.Where(s=>Ci.Equals(s.Name,"Present")).ToArray();
        if(present.Length!=1 || cycles.Count==0 || !Commands(present[0].Values).Any(l=>
            l.Split('=',2,StringSplitOptions.TrimEntries) is [_,var source] && cycles.ContainsKey(source)))return null;
        var declared=new Dictionary<string,int>(defaults,Ci);
        foreach(string line in sections.Where(s=>Ci.Equals(s.Name,"Constants")).SelectMany(s=>Commands(s.Values))){
            var implicitZero=Regex.Match(line,@"^global\s+(?:persist\s+)?("+ManifestLinks.Variable+")$",RegexOptions.IgnoreCase);
            if(implicitZero.Success)declared.TryAdd(implicitZero.Groups[1].Value,0);
        }
        IEnumerable<AssignmentBlock> Blocks(Dictionary<string,string> section){
            var lines=Commands(section);
            int depth=0,start=0;
            for(int i=0;i<lines.Count;i++){
                if(lines[i].StartsWith("if ",StringComparison.OrdinalIgnoreCase)){if(depth++==0)start=i;}
                else if(Ci.Equals(lines[i],"endif") && depth>0 && --depth==0 &&
                    AssignmentBlock.Parse(lines,start,i,declared) is {} block)yield return block;
            }
        }
        var banks=Blocks(present[0].Values).Where(b=>b.Sources.Any(cycles.ContainsKey) && b.Targets.Overlaps(render) &&
            b.Always.SetEquals(b.Targets) && !b.Targets.Overlaps(b.Sources) && b.Targets.IsSubsetOf(render)).Take(2).ToArray();
        if(banks.Length!=1)return null;
        var bank=banks[0];
        var drivers=bank.Terms.Select(t=>ParseTest(t).Groups[1].Value).ToHashSet(Ci);
        if(drivers.Overlaps(bank.Targets) || drivers.Overlaps(bank.Sources))return null;
        // A synchronized keyboard row cannot be split into two independent axes.
        foreach(var (_,section) in sections.Where(s=>s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase))){
            var columns=section.Where(p=>p.Key.StartsWith('$') && p.Value.Split(',').Distinct().Skip(1).Any() &&
                (drivers.Contains(p.Key) || bank.Sources.Contains(p.Key) || render.Contains(p.Key))).Select(p=>p.Key).ToArray();
            if(columns.Length>1 && columns.Any(drivers.Contains))return null;
        }
        var updatesByRoot=roots.Where(s=>s.ContainsKey("match_first_index")).SelectMany(s=>Blocks(s)
            .Where(b=>b.Targets.IsSubsetOf(bank.Sources)).Select(b=>(Section:s,Block:b))).ToArray();
        if(updatesByRoot.SelectMany(u=>u.Block.Targets.Select(t=>(t,u.Section))).GroupBy(p=>p.t,Ci)
            .Any(g=>g.Select(p=>p.Section).Distinct().Skip(1).Any()))return null;
        var updates=updatesByRoot.Select(u=>u.Block).ToArray();
        var known=bank.Targets.Concat(bank.Sources).Concat(drivers).ToHashSet(Ci);
        if(updates.Any(b=>!b.Sources.IsSubsetOf(known) || b.Terms.Any(t=>!known.Contains(ParseTest(t).Groups[1].Value))))return null;
        // Only accept outputs with a single owner and feedback fully accounted
        // for by the recognized blocks. Key cycles are the user's chosen inputs.
        var expected=bank.Targets.Concat(bank.Sources).ToHashSet(Ci);
        int CountWrites(IEnumerable<string> lines)=>lines.Count(l=>{
            var kv=l.Split('=',2,StringSplitOptions.TrimEntries);
            return kv.Length==2 && expected.Contains(Regex.Replace(kv[0],@"^(?:pre|post)\s+","",RegexOptions.IgnoreCase));
        });
        var written=sections.Where(s=>!s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && !Ci.Equals(s.Name,"Constants"))
            .Sum(s=>CountWrites(Commands(s.Values)));
        if(written!=updates.Prepend(bank).Sum(b=>b.WriteCount))return null;
        return new(bank,updates,declared);
    }

    // Recover the author's palette names when both branches bind the same
    // texture from two sibling directories. All observed pairs must agree.
    KeyText PaletteNames(string driver,int[] values,IEnumerable<Dictionary<string,string>> roots){
        if(values.Length!=2)return null;
        var names=new Dictionary<int,string>();
        string folder=null;
        foreach(var root in roots){
            var lines=Commands(root);
            for(int i=0;i<lines.Count;i++){
                var branch=BranchLine.Match(lines[i]);if(!branch.Success)continue;
                var term=ParseTest(branch.Groups[2].Value);
                if(!term.Success || !Ci.Equals(term.Groups[1].Value,driver) ||
                    term.Groups[2].Value!="==" || !int.TryParse(term.Groups[3].Value,out int hit) || !values.Contains(hit))continue;
                var before=new Dictionary<string,string>(Ci);var after=new Dictionary<string,string>(Ci);
                var side=before;bool complete=false;
                for(int j=i+1;j<lines.Count;j++){
                    var line=lines[j];
                    if(Ci.Equals(line,"else") && side==before){side=after;continue;}
                    if(Ci.Equals(line,"endif")){complete=side==after;break;}
                    var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(pair.Length!=2 || !DrawBinding.IsMatch(pair[0]) ||
                        resources.GetValueOrDefault(StripRef(pair[1])).File is not {} file || !PngTexture.IsTexture(file.Name))break;
                    side[pair[0]]=file.Name;
                }
                if(!complete || !before.Keys.ToHashSet(Ci).SetEquals(after.Keys))continue;
                foreach(var (slot,left) in before){
                    string right=after[slot];if(Ci.Equals(left,right))continue;
                    string a=Path.GetDirectoryName(left),b=Path.GetDirectoryName(right);
                    if(string.IsNullOrEmpty(a)||string.IsNullOrEmpty(b)||!Ci.Equals(Path.GetFileName(left),Path.GetFileName(right)) ||
                        !Ci.Equals(Path.GetDirectoryName(a),Path.GetDirectoryName(b)))return null;
                    string parent=Path.GetDirectoryName(a);int miss=values.Single(n=>n!=hit);
                    if(string.IsNullOrEmpty(parent) || folder!=null && !Ci.Equals(folder,parent) ||
                        names.TryGetValue(hit,out var h) && !Ci.Equals(h,Path.GetFileName(a)) ||
                        names.TryGetValue(miss,out var m) && !Ci.Equals(m,Path.GetFileName(b)))return null;
                    folder=parent;names[hit]=Path.GetFileName(a);names[miss]=Path.GetFileName(b);
                }
            }
        }
        if(names.Values.Distinct(Ci).Count()!=2)return null;
        var text=new KeyText();text.Read("wardrobe.title="+Path.GetFileName(folder));
        foreach(var (n,name) in names)text.Read($"wardrobe.option.{n}={name}");
        return text;
    }
}
