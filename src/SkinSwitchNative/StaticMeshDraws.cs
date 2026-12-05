using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal record MeshStyle(string Variable,int Index,bool Default,string Label,string Caption) {
    internal (string Variable,int Index,bool Default) Identity=>(Variable,Index,Default);
}
internal sealed record DrawAxis(string Key,string Section,string[] Variables,int[][] Rows,int Initial,DrawLabels Names,KeyText Text=null) {
    internal string Caption {get;}=Text?.Title??KeyText.SectionTitle(Section);
    internal string[] Labels {get;}=DrawLabels.DistinctRows(Rows.Select(row=>Text?.Option(row)??Names.State(Variables,row)).ToArray(),Variables,Rows);
}

// These comments belong to one Key section. Selection and persistence use the original section and integers.
internal sealed class KeyText {
    internal string Title {get;private set;}
    internal int? Order {get;private set;}
    readonly Dictionary<string,string> options=new();
    internal void Read(string directive){
        var pair=directive.Split('=',2,StringSplitOptions.TrimEntries);
        if(pair.Length!=2 || pair[1].Length==0)return;
        if(pair[0].Equals("wardrobe.title",StringComparison.OrdinalIgnoreCase)){Title=pair[1];return;}
        if(pair[0].Equals("wardrobe.order",StringComparison.OrdinalIgnoreCase)){
            if(int.TryParse(pair[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int order))
                Order=order;
            return;
        }
        const string prefix="wardrobe.option.";
        if(!pair[0].StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return;
        var tokens=pair[0][prefix.Length..].Split(',',StringSplitOptions.TrimEntries);
        var row=new int[tokens.Length];
        for(int i=0;i<tokens.Length;i++)if(!int.TryParse(tokens[i],System.Globalization.CultureInfo.InvariantCulture,out row[i]))return;
        options[RowKey(row)]=pair[1];
    }
    static string RowKey(int[] row)=>string.Join(",",row.Select(v=>v.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    internal string Option(int[] row)=>options.GetValueOrDefault(RowKey(row));
    internal KeyText ForColumns(Dictionary<string,string> section,string[] visible){
        var columns=section.Keys.Where(k=>k.StartsWith('$')).ToArray();
        if(columns.SequenceEqual(visible,StringComparer.OrdinalIgnoreCase))return this;
        // A cycle can also write unused variables. Collapse the same columns as the draw reader,
        // keeping a label only if the author's full rows agree on the visible choice.
        var selected=visible.Select(v=>Array.FindIndex(columns,k=>k.Equals(v,StringComparison.OrdinalIgnoreCase))).ToArray();
        var projected=new KeyText{Title=Title,Order=Order};
        if(selected.Contains(-1))return projected;
        var sequences=columns.Select(k=>section[k].Split(',',StringSplitOptions.TrimEntries)).ToArray();
        var row=new int[columns.Length];
        if(sequences.Length==0 || sequences.Any(c=>c.Length!=sequences[0].Length))return projected;
        for(int i=0;i<sequences[0].Length;i++){
            if(!Enumerable.Range(0,row.Length).All(j=>int.TryParse(sequences[j][i],out row[j])))continue;
            if(Option(row) is not {} label)continue;
            string key=RowKey(selected.Select(j=>row[j]).ToArray());
            if(!projected.options.TryAdd(key,label) && projected.options[key]!=label)projected.options[key]=null;
        }
        return projected;
    }
    internal static string SectionTitle(string section){
        if(section.StartsWith("Key",StringComparison.OrdinalIgnoreCase)){
            var name=section[3..].TrimStart(' ','\t','_','-','.');
            if(name.Any(char.IsLetter))return name;
        }
        return section;
    }
}

internal sealed class DrawLabels {
    readonly Dictionary<string,Dictionary<int,HashSet<string>>> names=new(StringComparer.OrdinalIgnoreCase);
    internal void Add(string variable,int value,string name){
        if(!names.TryGetValue(variable,out var states))names[variable]=states=[];
        if(!states.TryGetValue(value,out var labels))states[value]=labels=new(StringComparer.Ordinal);
        labels.Add(name);
    }
    internal static string Assignment(string variable,int value)=>variable+"="+value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal static string[] DistinctRows(string[] labels,string[] vars,int[][] rows){
        foreach(var group in Enumerable.Range(0,labels.Length).GroupBy(i=>labels[i],StringComparer.Ordinal).Where(g=>g.Count()>1))
            foreach(int i in group)labels[i]+=" · "+string.Join(", ",vars.Select((v,j)=>Assignment(v,rows[i][j])));
        return labels;
    }
    internal string State(string[] variables,int[] row){
        return string.Join(", ",variables.Select((v,i)=>{
            var labels=names.GetValueOrDefault(v)?.GetValueOrDefault(row[i]);
            return labels is {Count:>0 and <=4}?string.Join(" + ",labels):Assignment(v,row[i]);
        }));
    }
}
internal record DrawMenu(DrawAxis[] Axes,Func<int[],(ImportFile File,int Width)[]> Indices);

// A static outfit can bake a finite set of drawindexed ranges into Unity submeshes.
internal sealed class StaticMeshDraws {
    record Term(string Variable,int Value,bool Equal);
    record Branch(Term[][] Previous,Term[] Current) {
        internal bool Accepts(Dictionary<string,int> state){
            bool Matches(Term[] tests)=>tests.All(t=>(state[t.Variable]==t.Value)==t.Equal);
            return !Previous.Any(Matches) && (Current==null || Matches(Current));
        }
    }
    record Range(int Count,int First,Branch[] Conditions);
    record Group(ImportFile File,int Width,List<Range> Ranges);
    static readonly Regex Condition=new(@"^(if|else\s+if|elif)\s+(.+)$",RegexOptions.IgnoreCase);
    static readonly Regex Comparison=new(@"^(\$\w+)\s*(==|!=)\s*(-?\d+)$");
    static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
    const int Limit=16*1024*1024;
    readonly List<Group> groups=[];
    readonly HashSet<string> variables=new(Ci);

    // An exporter can leave a zero-count draw at any index between visible parts.
    // Neither the index buffer nor the material is consumed by this command.
    internal static bool EmptyIndexedDraw(string value){
        if(value=="0")return true;
        if(string.IsNullOrEmpty(value))return false;
        var fields=value.Split(',',StringSplitOptions.TrimEntries);
        return fields.Length==3 && int.TryParse(fields[0],out int count) && count==0 &&
            uint.TryParse(fields[1],out _) && int.TryParse(fields[2],out _);
    }

    internal bool Add(string[] lines,ImportFile file,int width,int callerCount=0) {
        if(lines==null){groups.Add(null);return true;} // No override inside a globally skipped index buffer.
        if(file==null || width is not (2 or 4))return false;
        var ranges=new List<Range>();var active=new List<Branch>();bool hasDraw=false;
        foreach(string line in lines) {
            if(Ci.Equals(line,"endif")){if(active.Count==0)return false;active.RemoveAt(active.Count-1);continue;}
            if(Ci.Equals(line,"else")){
                if(active.Count==0 || active[^1].Current==null)return false;
                var prev=active[^1];active[^1]=new([..prev.Previous,prev.Current],null);continue;
            }
            var match=Condition.Match(line);
            if(match.Success) {
                var terms=new List<Term>();
                foreach(string clause in match.Groups[2].Value.Split("&&",StringSplitOptions.TrimEntries)){
                    var term=Comparison.Match(clause);
                    if(!term.Success || !int.TryParse(term.Groups[3].Value,out int value))return false;
                    string name=term.Groups[1].Value;variables.Add(name);terms.Add(new(name,value,term.Groups[2].Value=="=="));
                }
                if(Ci.Equals(match.Groups[1].Value,"if"))active.Add(new([],terms.ToArray()));
                else {
                    if(active.Count==0 || active[^1].Current==null)return false;
                    var prev=active[^1];active[^1]=new([..prev.Previous,prev.Current],terms.ToArray());
                }
                continue;
            }
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2)return false;
            string key=pair[0].ToLowerInvariant();
            if(ModManifest.IsTextureEffect(key,pair[1]))continue;
            if(key=="draw" && Ci.Equals(pair[1],"from_caller")){
                // A replay of an indexed caller must use its original count. For a
                // separately bound group accept it only when the replacement exactly fits.
                if(callerCount<=0 || callerCount%3!=0 || file.Bytes(Limit).Length!=(long)callerCount*width)return false;
                hasDraw=true;ranges.Add(new(callerCount,0,active.ToArray()));continue;
            }
            if(key=="drawindexed") {
                hasDraw=true;
                if(EmptyIndexedDraw(pair[1]))continue;
                var numbers=pair[1].Split(',',StringSplitOptions.TrimEntries);
                if(numbers.Length!=3 || !int.TryParse(numbers[0],out int count) || count<0 || count%3!=0 ||
                    !int.TryParse(numbers[1],out int first) || first<0 || numbers[2]!="0")return false;
                if(count>0)ranges.Add(new(count,first,active.ToArray()));continue;
            }
            if(active.Count!=0)return false;
            if(key=="run" && (Ci.Equals(pair[1],@"CommandList\GIMI\SetTextures") || Ci.Equals(pair[1],@"CommandList\global\ORFix\ORFix") ||
                Ci.Equals(pair[1],@"CommandList\global\ORFix\NNFix")))continue;
            if(key is "hash" or "match_first_index" or "ib" || key.StartsWith("ps-t") || key.StartsWith(@"resource\gimi\"))continue;
            if(key=="handling" && Ci.Equals(pair[1],"skip"))continue;
            return false;
        }
        if(active.Count!=0 || !hasDraw)return false;
        groups.Add(new(file,width,ranges));return true;
    }

    internal List<PartFiles> Build(PartFiles buffers,Dictionary<string,int[]> cycles,Dictionary<string,int> defaults,List<DrawAxis> axes,HashSet<string> unknownWrites,DrawLabels labels) {
        if(groups.All(g=>g==null))return [];
        var names=variables.Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(names.Any(v=>!defaults.ContainsKey(v) || unknownWrites.Contains(v)))return [];
        var controls=axes.Where(a=>a.Variables.Any(variables.Contains)).ToArray();
        bool many=names.Aggregate(1,(product,v)=>Math.Min(33,product*(cycles.TryGetValue(v,out var values)?values.Length:1)))>32;
        if(controls.Any(a=>a.Variables.Length>1) || names.Any(v=>!cycles.ContainsKey(v) || !cycles[v].Contains(defaults[v])) ||
            many && names.All(v=>controls.Any(a=>a.Variables.Contains(v,Ci)))) {
            // Columns written by one key advance together. Combine different keys only
            // when the user selects a look, without expanding a Cartesian product on import.
            (ImportFile,int)[] Selected(int[] choices) {
                var state=new Dictionary<string,int>(defaults,Ci);
                for(int i=0;i<controls.Length;i++){
                    var axis=controls[i];var row=axis.Rows[choices[i]];
                    for(int j=0;j<row.Length;j++)state[axis.Variables[j]]=row[j];
                }
                return SelectRanges(state);
            }
            var initial=controls.Select(a=>a.Initial).ToArray();
            return [buffers with {Indices=Selected(initial),Menu=controls.Length>0?new(controls,Selected):null}];
        }
        var states=new List<Dictionary<string,int>>{new(Ci)};
        // Large independent menus still have a well-defined original outfit.
        bool onlyDefault=names.Aggregate(1,(n,v)=>Math.Min(33,n*cycles[v].Length))>32;
        foreach(string name in names) {
            int[] values=onlyDefault?[defaults[name]]:cycles[name];
            states=states.SelectMany(state=>values.Select(value=>new Dictionary<string,int>(state,Ci){[name]=value})).ToList();
        }
        var result=new List<PartFiles>();
        var single=controls.Where(a=>a.Variables.Length==1).ToDictionary(a=>a.Variables[0],Ci);
        string variable=string.Join("+",names);
        string caption=string.Join(" + ",names.Select(v=>single.TryGetValue(v,out var a)?a.Caption:v));
        var rows=states.Select(state=>names.Select(v=>state[v]).ToArray()).ToArray();
        string Column(string v,int value){
            if(single.TryGetValue(v,out var axis)){
                int at=Array.FindIndex(axis.Rows,r=>r[0]==value);
                if(at>=0)return axis.Labels[at];
            }
            return labels.State([v],[value]);
        }
        var display=DrawLabels.DistinctRows(rows.Select(row=>string.Join(", ",names.Select((v,j)=>Column(v,row[j])))).ToArray(),names,rows);
        foreach(var state in states) {
            var style=states.Count==1?null:new MeshStyle(variable,result.Count,names.All(v=>state[v]==defaults[v]),display[result.Count],caption);
            result.Add(buffers with {Indices=SelectRanges(state),Style=style});
        }
        return result;
    }
    (ImportFile,int)[] SelectRanges(Dictionary<string,int> state) {
        var indices=new List<(ImportFile,int)>();
        foreach(var g in groups) {
            if(g==null){indices.Add((new("Hidden",()=>Stream.Null),2));continue;}
            var selected=g.Ranges.Where(r=>r.Conditions.All(b=>b.Accepts(state))).ToArray();
            indices.Add((new(g.File.Name,()=>Slice(g,selected)),g.Width));
        }
        return indices.ToArray();
    }

    static Stream Slice(Group group,Range[] ranges) {
        var data=group.File.Bytes(Limit);
        long size=ranges.Sum(r=>(long)r.Count*group.Width);
        if(size>Limit || data.Length%group.Width!=0 || ranges.Any(r=>((long)r.First+r.Count)*group.Width>data.Length))
            throw new InvalidDataException(Locale.Text("staticMeshDraws.TriangleRangeExceedsBuffer", group.File.Name));
        var output=new byte[(int)size];int position=0;
        foreach(var range in ranges) {
            int count=range.Count*group.Width;
            Array.Copy(data,range.First*group.Width,output,position,count);position+=count;
        }
        return new MemoryStream(output,false);
    }
}
