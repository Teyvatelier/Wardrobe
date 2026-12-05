using System.Text.RegularExpressions;

namespace SkinSwitchNative;

// Merged outfits sometimes bind keys to action numbers. A branch in Present
// advances one clothing setting and adds its displacement to a shared mesh index.
internal sealed partial class ModManifest {
    sealed record ActionLeaf((string Var,int Value)[] Guards,List<(string Var,string Value)> Writes);
    sealed record TableDetail(int Mode,string Variable,Dictionary<int,int> Offsets);
    sealed record KeyedOutfitTable(string Index,string Mode,Dictionary<int,int> Bases,List<TableDetail> Details,
        List<DrawAxis> Axes,Dictionary<string,(string Variable,int Value)> Gates,string[] RuntimeKeys){
        internal void Apply(Dictionary<string,int> state){
            int mode=Mode==null?0:state[Mode];
            state[Index]=Bases[mode]+Details.Where(d=>d.Mode==mode).Sum(d=>d.Offsets[state[d.Variable]]);
        }
    }

    static List<ActionLeaf> ReadActionTree(List<string> lines,string action){
        var leaves=new List<ActionLeaf>();
        var guards=new List<(string Var,int Value)>();
        List<(string Var,string Value)> writes=[];
        int depth=0;
        bool reading=false,seen=false;
        void Flush(){
            if(writes.Count>0)leaves.Add(new(guards.ToArray(),writes));
            writes=[];
        }
        foreach(string line in lines){
            bool first=line.StartsWith("if ",StringComparison.OrdinalIgnoreCase);
            if(first && depth==0){
                var condition=SwitchCondition.Match(line);
                reading=condition.Success && Ci.Equals(condition.Groups[2].Value,action);
                if(reading && seen)return null;
                seen|=reading;
            }
            if(first)depth++;
            if(reading){
                if(first || BranchLine.IsMatch(line)){
                    var m=SwitchCondition.Match(line);
                    if(!m.Success || !int.TryParse(m.Groups[3].Value,out int value) || guards.Count>6)return null;
                    Flush();
                    if(!first)guards.RemoveAt(guards.Count-1);
                    guards.Add((m.Groups[2].Value.ToLowerInvariant(),value));
                }else if(Ci.Equals(line,"endif")){
                    if(guards.Count==0)return null;
                    Flush();guards.RemoveAt(guards.Count-1);
                }else{
                    var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
                    if(pair.Length!=2 || !Regex.IsMatch(pair[0],@"^\$\w+$"))return null;
                    writes.Add((pair[0].ToLowerInvariant(),pair[1].ToLowerInvariant()));
                }
            }
            if(Ci.Equals(line,"endif")){
                if(--depth<0)return null;
                if(depth==0)reading=false;
            }
        }
        return depth==0 && leaves.Count is >0 and <=512?leaves:null;
    }

    KeyedOutfitTable KeyedTable(string path,HashSet<string> variables,string[] conditions){
        if(variables.Count!=1 || !HasSwitching)return null;
        string index=variables.Single().ToLowerInvariant();
        if(!defaults.TryGetValue(index,out int initial))return null;
        var table=new HashSet<int>();
        foreach(string condition in conditions){
            var term=TestValue.Match(condition.Trim());
            if(!term.Success || !Ci.Equals(term.Groups[1].Value,index) || term.Groups[2].Value!="==" ||
                !int.TryParse(term.Groups[3].Value,out int value))return null;
            table.Add(value);
        }
        if(table.Count is <2 or >512 || !table.Contains(initial))return null;
        var present=sections.Where(s=>Ci.Equals(s.Name,"Present")).ToArray();
        if(present.Length!=1)return null;
        var keys=sections.Where(s=>s.Name.StartsWith("Key",StringComparison.OrdinalIgnoreCase) && s.Values.ContainsKey("key")).ToArray();
        if(keys.Any(k=>k.Values.ContainsKey(index)))return null;
        var events=keys.Where(s=>!s.Values.ContainsKey("type") || Ci.Equals(s.Values["type"],"activate"))
            .Select(s=>(s.Name,Inputs:s.Values.Where(p=>p.Key.StartsWith('$')).ToArray()))
            .Where(s=>s.Inputs.Length==1 && int.TryParse(s.Inputs[0].Value,out _))
            .GroupBy(s=>s.Inputs[0].Key,Ci);
        foreach(var family in events){
            string action=family.Key.ToLowerInvariant();
            var groups=family.GroupBy(k=>int.Parse(k.Inputs[0].Value)).ToArray();
            if(groups.Any(g=>g.Count()!=1))continue;
            var names=groups.ToDictionary(g=>g.Key,g=>g.Single().Name);
            var leaves=ReadActionTree(Commands(present[0].Values),action);
            if(leaves==null || leaves.Any(l=>l.Guards.Length==0 || l.Guards[0].Var!=action || !names.ContainsKey(l.Guards[0].Value)))continue;
            var result=Build(leaves,names,action);
            if(result!=null)return result;
        }
        return null;

        KeyedOutfitTable Build(List<ActionLeaf> leaves,Dictionary<int,string> names,string action){
            var active=leaves.Where(l=>l.Writes.Any(w=>w.Var==index)).ToArray();
            if(active.Length==0 || !defaults.TryGetValue(action,out int idle) || names.ContainsKey(idle))return null;
            var axes=new List<DrawAxis>();
            var gates=new Dictionary<string,(string,int)>(Ci);
            var details=new List<TableDetail>();
            var bases=new Dictionary<int,int>();
            string modeVar=null;
            var modeLeaves=active.Where(l=>l.Writes.Any(w=>w.Var==index && Regex.IsMatch(w.Value,@"^\$\w+$"))).ToArray();
            var saved=new Dictionary<int,string>();
            var writeThrough=new HashSet<int>();
            DrawAxis Axis(string caption,string variable,int[] states)=>new(path+"|"+caption+"|"+variable,
                caption,[variable],states.Select(s=>new[]{s}).ToArray(),Array.IndexOf(states,defaults[variable]),drawLabels,
                keyText.GetValueOrDefault(keys.First(k=>Ci.Equals(k.Name,caption)).Values));
            if(modeLeaves.Length>0){
                if(modeLeaves.Length!=2 || modeLeaves.Any(l=>l.Guards.Length!=2) ||
                    modeLeaves[0].Guards[0]!=modeLeaves[1].Guards[0] || modeLeaves[0].Guards[1].Var!=modeLeaves[1].Guards[1].Var)return null;
                modeVar=modeLeaves[0].Guards[1].Var;
                if(!defaults.TryGetValue(modeVar,out int startMode))return null;
                foreach(var l in modeLeaves){
                    var (from,to)=(l.Guards[1].Value,modeLeaves.Single(other=>other!=l).Guards[1].Value);
                    int load=l.Writes.FindIndex(w=>w.Var==index);
                    if(from==to || load is <0 or >1 || l.Writes.Count!=load+3 || load==1 && l.Writes[0].Value!=index ||
                        !l.Writes.Contains((modeVar,to.ToString())) || !l.Writes.Contains((action,idle.ToString())) ||
                        !defaults.TryGetValue(l.Writes[load].Value,out int baseValue))return null;
                    saved[to]=l.Writes[load].Value;
                    if(load==0)writeThrough.Add(from);
                    bases[to]=to==startMode?initial:baseValue;
                }
                if(!bases.ContainsKey(startMode) || saved.Values.Distinct(Ci).Count()!=2 ||
                    modeLeaves.Any(l=>!writeThrough.Contains(l.Guards[1].Value) && l.Writes[0].Var!=saved[l.Guards[1].Value]))return null;
                axes.Add(Axis(names[modeLeaves[0].Guards[0].Value],modeVar,bases.Keys.Order().ToArray()));
            }else bases[0]=initial;
            int levels=modeVar==null?2:3;
            var deltas=active.Except(modeLeaves).ToArray();
            if(deltas.Any(l=>l.Guards.Length!=levels || modeVar!=null &&
                (l.Guards[1].Var!=modeVar || !bases.ContainsKey(l.Guards[1].Value))))return null;
            var controlled=new HashSet<string>(saved.Values,Ci){action,index};
            if(modeVar!=null && !controlled.Add(modeVar))return null;
            foreach(var group in deltas.GroupBy(l=>(Key:l.Guards[0].Value,Mode:modeVar==null?0:l.Guards[1].Value))){
                string variable=group.First().Guards[^1].Var;
                if(!defaults.TryGetValue(variable,out int start) || !controlled.Add(variable))return null;
                var edges=new Dictionary<int,(int To,int Delta)>();
                foreach(var l in group){
                    if(l.Guards[^1].Var!=variable || l.Writes.Count(w=>w.Var==index)!=1 ||
                        l.Writes.Count(w=>w.Var==variable)!=1 || l.Writes.Count(w=>w.Var==action)!=1 ||
                        !l.Writes.Contains((action,idle.ToString())))return null;
                    var delta=Regex.Match(l.Writes.First(w=>w.Var==index).Value,"^"+Regex.Escape(index)+@"\s*([+-])\s*(\d+)$");
                    if(!delta.Success || !int.TryParse(delta.Groups[2].Value,out int amount) || amount>65536 ||
                        !int.TryParse(l.Writes.First(w=>w.Var==variable).Value,out int next) ||
                        l.Writes.Any(w=>w.Var!=index && w.Var!=variable && w.Var!=action &&
                            !(saved.GetValueOrDefault(group.Key.Mode)==w.Var && w.Value==index)) ||
                        writeThrough.Contains(group.Key.Mode) && l.Writes.FindIndex(w=>w.Var==saved[group.Key.Mode] && w.Value==index)<=l.Writes.FindIndex(w=>w.Var==index) ||
                        !edges.TryAdd(l.Guards[^1].Value,(next,delta.Groups[1].Value=="+"?amount:-amount)))return null;
                }
                if(!edges.ContainsKey(start) || edges.Values.Any(e=>!edges.ContainsKey(e.To)))return null;
                var offsets=new Dictionary<int,int>{{start,0}};
                int before;
                do{
                    before=offsets.Count;
                    foreach(var (from,(to,delta)) in edges){
                        if(offsets.TryGetValue(from,out int here)){
                            if(offsets.TryGetValue(to,out int there) && there!=here+delta)return null;
                            offsets[to]=here+delta;
                        }else if(offsets.TryGetValue(to,out int there))offsets[from]=there-delta;
                    }
                }while(offsets.Count!=before);
                if(offsets.Count!=edges.Count || offsets.Count<2)return null;
                var axis=Axis(names[group.Key.Key],variable,offsets.Keys.Order().ToArray());
                axes.Add(axis);
                if(modeVar!=null)gates[axis.Key]=(modeVar,group.Key.Mode);
                details.Add(new(group.Key.Mode,variable,offsets));
            }
            if(leaves.Except(active).SelectMany(l=>l.Writes).Any(w=>controlled.Contains(w.Var) && w!=(action,idle.ToString())))return null;
            // Every offered combination must select exactly one authored table row.
            var covered=new HashSet<long>();
            foreach(var (mode,baseValue) in bases){
                long[] rows=[baseValue];
                foreach(var detail in details.Where(d=>d.Mode==mode)){
                    if(rows.Length*detail.Offsets.Count>table.Count)return null;
                    rows=rows.SelectMany(r=>detail.Offsets.Values.Select(d=>r+d)).ToArray();
                }
                foreach(long r in rows)if(r<int.MinValue || r>int.MaxValue || !table.Contains((int)r) || !covered.Add(r))return null;
            }
            if(covered.Count!=table.Count || details.Count==0)return null;
            var manual=axes.Select(a=>a.Section).ToHashSet(Ci);
            return new(index,modeVar,bases,details,axes,gates,keys.Where(k=>!manual.Contains(k.Name)).Select(k=>k.Name).ToArray());
        }
    }
}
