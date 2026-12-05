using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal record LookOption(string Key,string Caption,string[] Labels,int Index,ControlForms Model=null);
internal record LookSelection(string Character,string Title,List<Choice> Items,List<LookOption> Options,string Error=null,
    Dictionary<string,int> Retained=null) {
    internal ModelForm SelectedForm=>Options.FirstOrDefault(o=>o.Model?.Switch!=null) is {} marker &&
        marker.Index==marker.Model.Switch.Water?ModelForm.Water:ModelForm.Human;
}
internal record OutfitPreset(string Source,int Order,bool Default,string Label,string Caption);

// Folder names describe variants only where their contents replace the same game resources.
internal sealed class ImportLooks {
    static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
    readonly record struct Target(string Slot,long? ObjectId);
    static IEnumerable<Target> TargetsOf(Choice item)=>item.Parts==null?[new(item.Slot.Name,null)]:
        item.Parts.Select(part=>new Target(item.Slot.Name,part.Layout.ObjectId));
    sealed class Folder(string path) {
        internal readonly string Path=path;
        internal readonly SortedDictionary<string,Folder> Children=new(Ci);
        internal readonly List<Choice> Items=[];
        internal readonly HashSet<Target> Targets=[];
        internal bool HasModel {get;private set;}
        internal bool Shared=>System.IO.Path.GetFileName(Path).ToLowerInvariant() is "common" or "shared" or "спільні";
        internal void Add(Choice item,string folder) {
            var targets=TargetsOf(item).ToArray();
            var node=this;node.Targets.UnionWith(targets);node.HasModel|=item.Parts!=null;
            foreach(var piece in folder.Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries)) {
                if(!node.Children.TryGetValue(piece,out var child))node.Children[piece]=child=new(System.IO.Path.Combine(node.Path,piece));
                node=child;node.Targets.UnionWith(targets);node.HasModel|=item.Parts!=null;
            }
            node.Items.Add(item);
        }
    }
    readonly SortedDictionary<string,Folder> characters=new(Ci);
    readonly Dictionary<string,int> selected=[];
    readonly Dictionary<string,(string Preset,int[] Order)> formerFolderMenus=new(Ci);
    readonly Dictionary<ModelForm,LookSelection> formViews=[];
    readonly string package;
    internal ImportLooks(string title,IEnumerable<Choice> items) {
        package=title;
        var all=items.ToList();
        var separate=all.Where(c=>c.Preset!=null).GroupBy(c=>(c.Slot.Character,Path.GetDirectoryName(c.Preset.Source)))
            .Where(g=>g.Select(c=>c.Preset.Source).Distinct(Ci).Count()>1).Select(g=>g.Key).ToHashSet();
        foreach(var item in all){
            if(!characters.TryGetValue(item.Slot.Character,out var root))characters.Add(item.Slot.Character,root=new(""));
            string folder=item.Variant;
            if(item.Preset!=null) {
                folder=Path.GetDirectoryName(item.Preset.Source)??"";
                if(separate.Contains((item.Slot.Character,folder)))folder=item.Preset.Source;
            }
            root.Add(item,folder);
        }
        // Earlier archives could lose the first path component and appear as
        // sibling outfits. Restore the chosen folder even if INI rows use another order.
        foreach(var family in all.GroupBy(c=>c.Slot.Character)){
            var sources=family.Select(c=>c.Preset?.Source).Distinct(Ci).ToArray();
            if(sources is not [string source])continue;
            var states=family.GroupBy(c=>c.Preset).OrderBy(g=>g.Key.Order).Select((g,i)=>
                (Row:i,Folders:g.SelectMany(c=>c.Parts??[]).Where(p=>!p.Hidden)
                    .Select(p=>Path.GetDirectoryName(p.Positions.Name)).Distinct(Ci).ToArray())).ToArray();
            if(states.Length<2 || states.Any(s=>s.Folders.Length!=1 || string.IsNullOrEmpty(s.Folders[0])))continue;
            var ordered=states.OrderBy(s=>s.Folders[0],Ci).ToArray();
            string first=ordered[0].Folders[0],parent=Path.GetDirectoryName(first);
            if(ordered.Select(s=>s.Folders[0]).Distinct(Ci).Count()!=states.Length ||
                !Ci.Equals(parent,Path.GetDirectoryName(source)) || ordered.Any(s=>!Ci.Equals(Path.GetDirectoryName(s.Folders[0]),parent)))continue;
            var menu=(family.Key+"|preset|"+source,ordered.Select(s=>s.Row).ToArray());
            formerFolderMenus[family.Key+"|folder|"+first]=menu;
            if(!string.IsNullOrEmpty(parent))formerFolderMenus[family.Key+"|folder|"+Path.GetFileName(first)]=menu;
        }
    }
    internal void Select(string key,int index){
        selected[key]=index;formViews.Clear();
    }
    internal void Restore(IReadOnlyDictionary<string,int> options) {
        selected.Clear();formViews.Clear();
        foreach(var pair in options)selected[pair.Key]=pair.Value;
        foreach(var (key,index) in options)
            if(formerFolderMenus.TryGetValue(key,out var old) && (uint)index<(uint)old.Order.Length)
                selected.TryAdd(old.Preset,old.Order[index]);
    }

    internal LookSelection Current(){
        var main=Resolve(selected);
        if(main.Error!=null || !main.Options.Any(o=>o.Model?.Switch!=null))return main;
        if(main.Options.Any(o=>o.Model?.Switch is {} marker && o.Index!=marker.Row(main.SelectedForm)))main=ForForm(main.SelectedForm);
        else formViews[main.SelectedForm]=main;
        var other=ForForm(main.SelectedForm==ModelForm.Human?ModelForm.Water:ModelForm.Human);
        if(other.Error!=null)return main with {Error=other.Error};
        var keys=main.Options.Select(o=>o.Key).ToHashSet();
        var retained=other.Options.Where(o=>!keys.Contains(o.Key) && selected.ContainsKey(o.Key)).ToDictionary(o=>o.Key,o=>o.Index);
        return main with {Items=ModelForms.Combine(main.Items,other.Items,main.SelectedForm,ModelForms.For(main.Character)),Retained=retained};
    }
    internal LookSelection ForForm(ModelForm form){
        if(!formViews.TryGetValue(form,out var view))formViews[form]=view=Resolve(selected,view:form);
        return view;
    }

    internal IEnumerable<LookSelection> All() {
        var path=new Dictionary<string,int>();
        var traversal=new List<LookOption>();
        while(true) {
            traversal.Clear();
            var look=Resolve(path,fromFirst:true,traversal:traversal);
            yield return look;
            // Later menus can depend on the earlier selection. Rebuild that suffix
            // from the same selector the dialog uses instead of multiplying menu sizes.
            int next=traversal.FindLastIndex(o=>o.Index+1<o.Labels.Length);
            if(next<0)yield break;
            path.Clear();
            for(int i=0;i<=next;i++){
                var option=traversal[i];
                path[option.Key]=option.Index+(i==next?1:0);
            }
        }
    }

    LookSelection Resolve(IReadOnlyDictionary<string,int> selection,bool fromFirst=false,ModelForm? view=null,List<LookOption> traversal=null) {
        var options=new List<LookOption>();
        Dictionary<string,(string Source,int Rank)> authorOrder=null;
        int Pick(string key,string caption,string[] labels,int initial=0,ControlForms model=null,DrawAxis axis=null){
            int index=view.HasValue && model?.Switch!=null?model.Switch.Row(view.Value):selection.GetValueOrDefault(key,fromFirst?0:initial);
            if(index<0||index>=labels.Length)index=initial;
            if(axis?.Text?.Order is int rank)
                (authorOrder??=new(Ci))[key]=(axis.Key.Split('|',2)[0],rank);
            options.Add(new(key,caption,labels,index,model));return index;
        }
        List<LookOption> DisplayOptions(){
            // Visit parent controls before their dependents, even when the author
            // placed the dependent row first on screen. Sort within each INI only.
            traversal?.AddRange(options);
            if(authorOrder!=null){
                var groups=options.Select((option,index)=>(option,index)).Where(v=>authorOrder.ContainsKey(v.option.Key))
                    .GroupBy(v=>authorOrder[v.option.Key].Source,Ci);
                foreach(var group in groups){
                    var ordered=group.OrderBy(v=>authorOrder[v.option.Key].Rank);
                    foreach(var (slot,item) in group.Zip(ordered))options[slot.index]=item.option;
                }
            }
            return options;
        }
        var ids=characters.Keys.ToArray();
        string character=ids.Length==1?ids[0]:ids[Pick("character",Locale.Text("importLooks.Character"),ids.Select(Files.Label).ToArray())];
        var profile=ModelForms.For(character);
        ControlForms Scope(IEnumerable<Target> targets){
            if(profile==null)return null;
            var found=targets.Select(t=>profile.Target(t.Slot,t.ObjectId)).Distinct().ToArray();
            return new(found.Length==0?ModelForm.Both:found.Aggregate((ModelForm)0,(a,b)=>a|b),found.Contains(ModelForm.Both));
        }
        var layers=new List<Choice>();
        var claimed=new HashSet<Target>();
        bool Needed(Choice item)=>TargetsOf(item).Any(t=>!claimed.Contains(t));
        void Offer(Choice item){
            if(!Needed(item))return;
            layers.Add(item);claimed.UnionWith(TargetsOf(item));
        }
        var selectedNames=new List<string>();
        void Collect(Folder node) {
            var items=node.Items.Where(c=>c.Preset==null).ToList();
            foreach(var set in node.Items.Where(c=>c.Preset!=null).GroupBy(c=>c.Preset.Source,Ci)) {
                var states=set.GroupBy(c=>c.Preset).OrderBy(g=>g.Key.Order).ToArray();
                var labels=states.Select(g=>g.Key.Label).ToArray();
                int initial=Array.FindIndex(states,g=>g.Key.Default);
                int index=Pick(character+"|preset|"+set.Key,states[0].Key.Caption,labels,Math.Max(0,initial),Scope(set.SelectMany(TargetsOf)));
                foreach(var choice in states[index])Offer(choice);
                selectedNames.Add(labels[index]);
            }
            var remaining=node.Children.Values.ToDictionary(child=>child,child=>child.Targets.Except(claimed).ToHashSet());
            var branches=node.Children.Values.Where(c=>!c.Shared && remaining[c].Count>0).ToList();
            var common=node.Children.Values.Where(c=>c.Shared).ToList();
            var models=branches.Where(c=>c.HasModel).ToArray();
            // A portrait or recolour folder may overlap a full outfit in one
            // material. Selecting it must keep the outfit and its other materials.
            if(models.Length==1 && branches.Any(c=>!c.HasModel && c.Targets.Overlaps(models[0].Targets))){
                branches.Remove(models[0]);common.Add(models[0]);
            }
            // A child folder can optionally override part of the base mesh bundle.
            // Keep its original folder menu and saved selection.
            var defaults=items.Select(c=>c.Slot.Name).Concat(common.SelectMany(c=>c.Targets.Select(t=>t.Slot))).ToHashSet();
            while(branches.Count>0) {
                var group=new List<Folder>{branches[0]};branches.RemoveAt(0);
                // Transitive overlap makes three or more alternatives one choice.
                for(int i=0;i<group.Count;i++){
                    var current=remaining[group[i]];
                    // Keep the option order in existing recipes for sibling replacements
                    // of one base bundle. Independent sibling modules need no selector.
                    var baseSlots=current.Select(t=>t.Slot).Where(defaults.Contains).ToHashSet();
                    var overlapping=branches.Where(b=>remaining[b].Overlaps(current) ||
                        remaining[b].Any(t=>baseSlots.Contains(t.Slot))).ToList();
                    foreach(var b in overlapping){group.Add(b);branches.Remove(b);}
                }
                group.Sort((a,b)=>Ci.Compare(a.Path,b.Path));
                bool hasBase=group.Any(child=>remaining[child].All(t=>defaults.Contains(t.Slot)));
                if(group.Count==1&&!hasBase){Collect(group[0]);continue;}
                string[] names=group.Select(b=>Path.GetFileName(b.Path)).ToArray();
                string caption=string.IsNullOrEmpty(node.Path)?package:Path.GetFileName(node.Path);
                string baseline=common.Count==1?Path.GetFileName(common[0].Path):node.Path.Length>0?node.Path:package;
                var labels=hasBase?new[]{baseline}.Concat(names).ToArray():names;
                int chosen=Pick(character+"|folder|"+group[0].Path,caption,labels,model:Scope(group.SelectMany(g=>remaining[g])));
                selectedNames.Add(labels[chosen]);
                if(!hasBase || chosen>0)Collect(group[hasBase?chosen-1:chosen]);
            }
            // A variant overrides common files. Unrelated folders contribute their own parts.
            var alternatives=new List<(Choice[] Files,string[] Match)>();
            foreach(var group in items.Where(Needed).GroupBy(c=>c.Slot.Name)) {
                // Saved recipes refer to row indices. Keep the original collation and grouping
                // for loose texture alternatives, independently of the displayed source text.
                var files=group.OrderBy(c=>c.Style?.Index??0).ThenBy(MatchName,Ci).ThenBy(c=>c.Name,Ci).ToArray();
                if(files.Length==1){Offer(files[0]);continue;}
                var labels=files.Select(MatchName).ToArray();
                if(labels.Distinct(Ci).Count()!=labels.Length)labels=files.Select(c=>Path.GetFileNameWithoutExtension(c.Name)).ToArray();
                alternatives.Add((files,labels));
            }
            // A flat package can repeat the same color names for clothing, hair and lighting.
            foreach(var family in alternatives.GroupBy(a=>string.Join("\u001f",a.Match),Ci)) {
                var first=family.First();
                var authored=family.SelectMany(a=>a.Files.Select((f,i)=>(f,i)).Where(v=>v.f.Declared).Select(v=>v.i)).Distinct().ToArray();
                string caption=first.Files[0].Style?.Caption??Path.GetFileName(node.Path);
                if(family.Count()==1 && first.Files[0].Style==null){
                    string alias=FileAlias(first.Files[0]);
                    if(alias!=null && first.Files.All(c=>string.Equals(FileAlias(c),alias,StringComparison.OrdinalIgnoreCase)))caption=alias;
                }
                var labels=first.Files.Select(FileLook).ToArray();
                if(labels.Distinct(StringComparer.Ordinal).Count()!=labels.Length)labels=first.Files.Select(c=>c.DisplayName).ToArray();
                var scope=Scope(family.SelectMany(a=>a.Files).SelectMany(c=>c.Style==null?TargetsOf(c):
                    c.Parts.Where(p=>p.Style!=null).Select(p=>new Target(c.Slot.Name,p.Layout.ObjectId))));
                int index=Pick(character+"|part|"+node.Path+"|"+first.Files[0].Slot.Name,string.IsNullOrEmpty(caption)?package:caption,labels,authored.Length==1?authored[0]:0,scope);
                selectedNames.Add(labels[index]);
                foreach(var a in family)Offer(a.Files[index]);
            }
            foreach(var child in common)if(!child.Targets.IsSubsetOf(claimed))Collect(child);
        }
        Collect(characters[character]);
        var plans=layers.Select(c=>c.Plan).OfType<StaticLookPlan>().Distinct().ToList();
        foreach(var plan in plans){
            var values=plan.Axes.Select(axis=>axis.Initial).ToArray();
            for(int i=0;i<values.Length;i++){
                var axis=plan.Axes[i];
                if(!plan.Visible(axis,values))continue;
                values[i]=Pick(character+"|manifest|"+axis.Key,axis.Caption,axis.Labels,axis.Initial,plan.ModelControls?.GetValueOrDefault(axis.Key),axis);
                if(values[i]!=axis.Initial)selectedNames.Add(axis.Caption+" · "+axis.Labels[values[i]]);
            }
            int at=layers.FindIndex(c=>c.Plan==plan);
            layers.RemoveAll(c=>c.Plan==plan);
            try{layers.InsertRange(at,plan.Select(values));}
            catch(InvalidDataException e){return new(character,package,[],DisplayOptions(),e.Message);}
        }
        // One converted bundle can hold the body, hat and other independent meshes.
        // A higher-priority edit (including an explicit hide) wins only for its own object.
        var picked=new Dictionary<string,Choice>();
        foreach(var group in layers.GroupBy(c=>c.Slot.Name)){
            var primary=group.First();
            picked.Add(group.Key,primary.Parts==null || group.Count()==1?primary:
                primary with {Parts=group.SelectMany(c=>c.Parts).DistinctBy(p=>p.Layout.ObjectId).ToList()});
        }
        var menus=picked.Values.SelectMany(c=>c.Parts??[]).Select(p=>p.Menu).OfType<DrawMenu>().ToArray();
        var states=new Dictionary<string,int>(Ci);
        foreach(var axis in menus.SelectMany(m=>m.Axes).DistinctBy(a=>a.Key,Ci)){
            var scope=Scope(picked.Values.SelectMany(c=>(c.Parts??[]).Where(p=>p.Menu?.Axes.Any(a=>Ci.Equals(a.Key,axis.Key))==true)
                .Select(p=>new Target(c.Slot.Name,p.Layout.ObjectId))));
            int row=Pick(character+"|draw|"+axis.Key,axis.Caption,axis.Labels,axis.Initial,scope,axis);
            states[axis.Key]=row;
            if(row!=axis.Initial)selectedNames.Add(axis.Caption+" · "+axis.Labels[row]);
        }
        if(menus.Length>0){
            foreach(var c in picked.Values.Where(c=>c.Parts?.Any(p=>p.Menu!=null)==true).ToArray()){
                var parts=c.Parts.Select(p=>p.Menu is {} menu?p with {Indices=menu.Indices(menu.Axes.Select(a=>states[a.Key]).ToArray())}:p).ToList();
                picked[c.Slot.Name]=c with {Parts=parts};
            }
        }
        string title=selectedNames.Count==0?package:string.Join(" · ",selectedNames.Distinct(StringComparer.Ordinal));
        if(selectedNames.Count>0 && (menus.Length>0 || picked.Values.Any(c=>c.Style!=null) || plans.Count>0))title=package+" · "+title;
        if(characters.Count>1 && selectedNames.Count==0)title=Files.Label(character)+" · "+title;
        return new(character,title,picked.Values.ToList(),DisplayOptions());
    }

    internal static string LegacySpelling(string s) {
        var words=Regex.Replace(s,@"[_\-]+"," ");
        return Regex.Replace(Regex.Replace(words,@"(?<=[a-z])(?=[A-Z])"," "),@"\s+"," ").Trim();
    }
    static string MatchName(Choice choice) {
        if(choice.Style is {} style)return "\0"+style.Variable+"="+style.Index;
        string stem=VariantStem(choice);
        if(stem.Length==0)return "Основний"; // Historical sort key in existing recipes.
        string character=choice.Slot.Character,s=LegacySpelling(stem),prefix=LegacySpelling(character);
        if(s.StartsWith(prefix+" ",StringComparison.OrdinalIgnoreCase))s=s[(prefix.Length+1)..];
        else if(s.StartsWith(character+" ",StringComparison.OrdinalIgnoreCase))s=s[(character.Length+1)..];
        return s;
    }
    static string VariantStem(Choice choice) {
        string name=Path.GetFileNameWithoutExtension(choice.Name);
        foreach(string alias in choice.Slot.Aliases.OrderByDescending(a=>a.Length)){
            if(!name.Contains(alias,StringComparison.OrdinalIgnoreCase))continue;
            name=name.Replace(alias,"",StringComparison.OrdinalIgnoreCase).Trim(' ','_','-','.');
            break;
        }
        return name;
    }
    static string FileAlias(Choice choice){
        string stem=Path.GetFileNameWithoutExtension(choice.Name);
        foreach(string alias in choice.Slot.Aliases.OrderByDescending(a=>a.Length)){
            int index=stem.IndexOf(alias,StringComparison.OrdinalIgnoreCase);
            if(index>=0)return stem.Substring(index,alias.Length);
        }
        return null;
    }
    internal static string FileLook(Choice choice) {
        if(choice.Style!=null)return choice.Style.Label;
        if(choice.Parts?.FirstOrDefault()?.Positions is {HiddenComponent: {} hidden} file && file.Name==choice.Name)
            return Locale.Text("modManifest.Hidden",hidden);
        string filename=Path.GetFileName(choice.Name),stem=Path.GetFileNameWithoutExtension(filename);
        string alias=FileAlias(choice);
        if(alias==null)return stem;
        string variant=stem.StartsWith(alias,StringComparison.Ordinal)?stem[alias.Length..].TrimStart(' ','_','-','.'):
            stem.EndsWith(alias,StringComparison.Ordinal)?stem[..^alias.Length].TrimEnd(' ','_','-','.'):stem;
        return variant.Length>0?variant:filename;
    }
}
