using System.IO.Compression;

namespace SkinSwitchNative;

internal record PreviewOmission(string Slot,long ObjectId);
internal record Skin(string Id, string Title, string Character, bool TexturesOnly, Converted[] Textures,string[] ImportNotes=null,
    string OutfitId=null, LookRecipe Recipe=null,PreviewOmission[] HiddenInPreview=null,SavedSurface[] TransparentSurfaces=null,
    ReportMessage[] ReportMessages=null) {
    internal IEnumerable<string> ReportLines(IReadOnlyDictionary<string,string> language=null) {
        language??=Locale.Active;
        var notes=ImportNotes??[];
        for(int i=0;i<notes.Length;i++){
            var message=ReportMessages?.Length==notes.Length?ReportMessages[i]:null;
            yield return (message??LegacyReport.Read(notes[i])).Display(language,notes[i]);
        }
    }
}
internal sealed class BatchResult {
    internal int Added,Existing;
    internal string FirstId;
    internal bool Stopped;
    internal readonly List<string> Errors=[];
    internal readonly HashSet<string> Notes=[];
    internal string Summary=>Locale.Text("wardrobeLibrary.AddedAlreadyInWardrobe", (Stopped?Locale.Text("wardrobeLibrary.ImportStopped"):""), Added, Existing, (Errors.Count>0?Locale.Text("wardrobeLibrary.SkippedDueToErrors", Errors.Count):""));
}
internal record Choice(string Name, Slot Slot, Func<Stream> Open,List<PartFiles> Parts=null,bool Declared=false,MeshStyle Style=null,OutfitPreset Preset=null,StaticLookPlan Plan=null,string[] Sources=null,bool IsAtlas=false) {
    internal string DisplayName=>Parts?.FirstOrDefault()?.Positions is {HiddenComponent:not null} file && file.Name==Name?file.DisplayName:Name;
    internal IEnumerable<string> Inputs=>Sources??[Name];
    internal string Variant=>Path.GetDirectoryName(Plan?.Source??Name)??"";
}
internal sealed class ImportSource : IDisposable {
    readonly SkinArchive archive=new();
    readonly List<ImportFile> files=[], descriptions=[],shaderSources=[],settings=[];
    readonly Slot manual;
    internal readonly List<Choice> Choices=[];
    internal readonly List<string> Other=[];
    internal readonly List<string> Backups=[];
    internal readonly HashSet<string> Recognized=[], Ambiguous=[];
    internal readonly HashSet<string> UnmappedHides=[];
    internal readonly HashSet<string> MissingPositionCharacters=[];
    internal readonly string Title;
    internal bool Geometry, Scripts;
    internal readonly HashSet<string> SwitchingCharacters=[];
    internal readonly HashSet<string> UnsupportedDrawCharacters=[],IncompletePresetCharacters=[],MaterialConflictCharacters=[];
    internal readonly HashSet<string> Notices=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> sourceFormats=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> fileReasons=new(StringComparer.OrdinalIgnoreCase);
    internal string Reason(string name)=>fileReasons.GetValueOrDefault(name)??Locale.Text("wardrobeLibrary.TheGameCatalogHasNoUniqueMatchFor");
    internal List<string> Omitted(IEnumerable<Choice> selected)=>Other.Except(selected.SelectMany(c=>c.Parts==null?c.Inputs:
        c.Parts.SelectMany(p=>(p.Masks??[]).SelectMany(m=>m.Inputs))),StringComparer.OrdinalIgnoreCase).ToList();
    internal string[] Report(List<Choice> selected)=>Notices.Concat(Omitted(selected).Select(f=>Locale.Text("report.detail",f,Reason(f)))).Distinct().ToArray();
    internal string Unavailable(){
        if(Scripts && files.Count==0 && sourceFormats.Count==0)
            return Locale.Text("wardrobeLibrary.ThePackageContainsOnlyAnIniConfigurationA");
        var detail=Notices.ToList();
        if(IncompletePresetCharacters.Count>0)detail.Add(Locale.Text("wardrobeLibrary.WardrobeCouldNotBuildTheVariantsFromThe"));
        if(Recognized.Count>0)detail.Add(Locale.Text("wardrobeLibrary.CharacterSomePackageComponentsHaveNoVerifiedMatch", string.Join(", ",Recognized.Select(Files.Label))));
        if(detail.Count==0)detail.Add(sourceFormats.Count>0?Locale.Text("wardrobeLibrary.ThisIsASource3DModelImportA", string.Join(", ",sourceFormats)):files.Count==0?
            Locale.Text("wardrobeLibrary.TheArchiveContainsNoDdsTexturesOrGame"):Locale.Text("wardrobeLibrary.CouldNotIdentifyTheCharacterAndResourceTargets", (Scripts?Locale.Text("wardrobeLibrary.TheIniHashesOrBindingsDoNotMatch"):Locale.Text("wardrobeLibrary.ThePackageHasNoIniConfigurationAndThe"))));
        return string.Join("\n",detail.Distinct());
    }

    readonly string gameRoot;
    internal ImportSource(string path, Slot manual=null,string gameRoot=null) {
        this.gameRoot=gameRoot;
        this.manual=manual;
        Title=Directory.Exists(path)?new DirectoryInfo(path).Name:Path.GetFileNameWithoutExtension(path);
        if(Directory.Exists(path)) {
            var opts=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false};
            foreach(var file in Directory.EnumerateFiles(path,"*",opts))Item(Path.GetRelativePath(path,file),()=>File.OpenRead(file));
        } else if(SkinArchive.Supported(path)) {
            try {archive.Read(path,Item);}
            catch(Exception e) when(e is InvalidDataException or IOException){
                archive.Dispose();throw new IOException(Locale.Text("wardrobeLibrary.CouldNotRead", Path.GetFileName(path), e.Message),e);
            }catch{archive.Dispose();throw;}
        } else Item(Path.GetFileName(path),()=>File.OpenRead(path));
        try{Resolve();}catch{archive.Dispose();throw;}
    }
    void Item(string name,Func<Stream> open) {
        var file=new ImportFile(name.Replace('/',Path.DirectorySeparatorChar),open);
        if(PackageSettings.IsSettings(file.Name)){settings.Add(file);return;}
        switch(Path.GetExtension(name).ToLowerInvariant()){
            case ".ini": Scripts=true;descriptions.Add(file);break;
            case ".hlsl":shaderSources.Add(file);break;
            case ".buf":case ".vb":case ".ib":Geometry=true;files.Add(file);break;
            case ".dds":files.Add(file);break;
            case ".png":files.Add(file with {Open=()=>PngTexture.Open(file)});break;
            case ".fbx":case ".pmx":case ".blend":case ".glb":sourceFormats.Add(Path.GetExtension(name));break;
        }
    }
    internal void Resolve(string preferred=null) {
        Choices.Clear();Other.Clear();Backups.Clear();Ambiguous.Clear();Recognized.Clear();UnmappedHides.Clear();MissingPositionCharacters.Clear();SwitchingCharacters.Clear();
        UnsupportedDrawCharacters.Clear();IncompletePresetCharacters.Clear();MaterialConflictCharacters.Clear();Notices.Clear();
        fileReasons.Clear();
        var known=Profile.ByName;
        var names=files.Concat(shaderSources).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
        var parts=new Dictionary<(string folder,string slot),List<PartFiles>>();
        var widths=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        var textures=new Dictionary<string,HashSet<Slot>>(StringComparer.OrdinalIgnoreCase);
        var generated=new Dictionary<string,ImportFile>(StringComparer.OrdinalIgnoreCase);
        var unusedTextures=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var blocked=new HashSet<(string,string,long)>();
        var missingPositions=new HashSet<(string,string,long)>();
        var manifests=new List<ModManifest>();
        var hides=new Dictionary<(string Folder,string Slot,long Object),HashSet<MeshHideRequest>>();
        var declaredFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var effectFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overlayFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var referencedAssets=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionOwners=new Dictionary<string,HashSet<(string Slot,long Object)>>(StringComparer.OrdinalIgnoreCase);
        void RecordPosition(string file,string slot,long obj){
            if(!positionOwners.TryGetValue(file,out var owners))positionOwners[file]=owners=[];
            owners.Add((slot,obj));
        }
        bool AllowsInferredMesh(string file,string slot,long obj)=>
            !positionOwners.TryGetValue(file,out var owners) || owners.Contains((slot,obj));
        var conflicts=new HashSet<(string File,string Slot)>();
        var presetFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presetDeclarations=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presetUsed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var boundTextureSlots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Part(Slot slot,PartFiles data) {
            var key=(Path.GetDirectoryName(data.Positions.Name)??"",slot.Name);
            if(!parts.TryGetValue(key,out var list))parts[key]=list=[];
            var same=list.Where(p=>p.Layout.ObjectId==data.Layout.ObjectId);
            if(data.Style==null && same.Any())return;
            if(data.Style!=null)list.RemoveAll(p=>p.Layout.ObjectId==data.Layout.ObjectId && p.Style==null);
            if(!same.Any(p=>p.Style?.Identity==data.Style?.Identity))list.Add(data);
        }
        bool Disabled(ImportFile ini)=>Path.GetFileName(ini.Name).StartsWith("DISABLED",StringComparison.OrdinalIgnoreCase);
        var enabled=PackageSettings.Apply(descriptions.Where(ini=>!Disabled(ini)).ToArray(),settings,Title,Notices);
        var packageWrites=new Lazy<HashSet<string>>(()=>enabled.SelectMany(ini=>ModManifest.VariableWrites(ModManifest.ReadIni(ini))).ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach(var (ini,linked,missingControls) in ManifestLinks.Resolve(enabled,Notices).Concat(descriptions.Where(Disabled).Select(f=>(f,false,(Dictionary<string,string>)null)))) {
            var manifest=new ModManifest(ini,names,descriptions.Count>1?v=>packageWrites.Value.Contains(v):null,gameRoot);var matches=manifest.Detect();
            if(Disabled(ini) && manifest.Definitions.Any() && manifest.Definitions.All(d=>presetDeclarations.Contains(d.File.Name)))continue;
            if(!Disabled(ini)){
                if(manifest.HasCustomShader)Notices.Add(Locale.Text("wardrobeLibrary.TheConfigurationContainsACustomShaderWardrobeImports", ini.Name));
                var external=OtherObject.Match(manifest.ObjectHashes);
                if(external!=null && matches.Length==0){
                    string reason=Locale.Text("wardrobeLibrary.WardrobeHasNoVerifiedGameResourceForThis", external.Description);
                    Notices.Add(reason);
                    foreach(var (file,_) in manifest.Definitions)fileReasons.TryAdd(file.Name,reason);
                }else if(matches.Length==0 && manifest.Definitions.Any(d=>Path.GetExtension(d.File.Name).ToLowerInvariant() is ".buf" or ".ib" or ".vb") &&
                    manifest.ObjectHashes.Any()){
                    Notices.Add(Locale.Text("wardrobeLibrary.SeparateModelTheseConfigurationHashesDoNotIdentify", ini.Name));
                }
            }
            foreach(string file in manifest.EffectFiles)fileReasons[file]=Locale.Text("wardrobeLibrary.ShaderEffectMapTheModPassesItTo");
            foreach(var (file,inputs) in manifest.AuxiliaryInputs)
                fileReasons.TryAdd(file,Locale.Text("wardrobeLibrary.TheIniPassesThisTextureToShaderInput", string.Join(", ",inputs.Select(i=>"ps-t"+i))));
            effectFiles.UnionWith(manifest.EffectFiles);
            referencedAssets.UnionWith(manifest.Definitions.Select(d=>d.File.Name).Except(manifest.UnreferencedTextures,StringComparer.OrdinalIgnoreCase));
            if(!Disabled(ini) && matches.Length>0 && manifest.OverlayTextures.Count>0){
                unusedTextures.UnionWith(manifest.OverlayTextures);
                foreach(string f in manifest.OverlayTextures){
                    var dir=Path.GetDirectoryName(f);
                    if(!string.IsNullOrEmpty(dir) && !string.Equals(dir,Path.GetDirectoryName(ini.Name),StringComparison.OrdinalIgnoreCase))overlayFolders.Add(dir);
                }
                Notices.Add(Locale.Text("wardrobeLibrary.SkippedTexturesUsedForTheModSOn", Path.GetFileName(ini.Name), manifest.OverlayTextures.Count));
            }
            foreach(var (file,width) in manifest.Definitions) {
                declaredFiles.Add(file.Name);
                if(width==0)continue;
                if(widths.TryGetValue(file.Name,out int previous) && width!=previous) widths[file.Name]=0;
                else widths[file.Name]=width;
            }
            var candidates=matches.Length<=1?matches:matches.Where(c=>c.Id==preferred).ToArray();
            var assigned=new HashSet<Slot>();
            void BoundSlot(string folder,Slot slot){
                if(Disabled(ini))return;
                assigned.Add(slot);
                boundTextureSlots.Add(Path.Combine(folder,slot.Name));
                boundTextureSlots.Add(Path.Combine(Path.GetDirectoryName(ini.Name)??"",slot.Name));
            }
            void Texture(ImportFile file,Slot slot) {
                if(file.Sources!=null){generated[file.Name]=file;unusedTextures.UnionWith(file.Sources);}
                if(!textures.TryGetValue(file.Name,out var set))textures[file.Name]=set=[];
                set.Add(slot);
                BoundSlot(Path.GetDirectoryName(file.Name)??"",slot);
            }
            if(matches.Length>1 && candidates.Length==0){foreach(var c in matches)Ambiguous.Add(c.Id);}
            bool hasPresets=false;
            foreach(var c in candidates){
                Recognized.Add(c.Id);
                manifest.ResolveIndexGroups(c);
                if(!Disabled(ini))foreach(var (file,slot,obj) in manifest.PositionBindings(c))RecordPosition(file,slot,obj);
                if(manifest.HasSwitching)SwitchingCharacters.Add(c.Character);
                var rules=manifest.HideRules(c).ToArray();
                foreach(var (anchor,rule) in rules) {
                    var key=(Path.GetDirectoryName(ini.Name)??"",anchor.MeshSlot,anchor.Layout.ObjectId);
                    if(!hides.TryGetValue(key,out var set))hides[key]=set=[];
                    set.Add(rule);
                }
                if(manifest.HasUnmappedHide(c,rules.Select(r=>r.Request)))UnmappedHides.Add(c.Character);
                var plan=Disabled(ini)?null:manifest.Presets(c,ini.Name);
                var form=plan==null?manifest.FormChoices(c,ini.Name):null;
                if(form?.Any(item=>item.Preset!=null)==true){
                    manifest.IncludeFormFolderTextures(form,files,c.Character);
                    plan=new(form,false);
                }
                if(plan!=null) {
                    Choices.AddRange(plan.Choices);hasPresets=true;
                    if(plan.Incomplete)IncompletePresetCharacters.Add(c.Character);
                    presetFiles.UnionWith(manifest.Definitions.Select(d=>d.File.Name));
                    presetDeclarations.UnionWith(manifest.Definitions.Select(d=>d.File.Name));
                    if(plan.Unused!=null)unusedTextures.UnionWith(plan.Unused);
                    presetUsed.UnionWith(plan.Choices.Where(item=>item.Parts==null).SelectMany(item=>item.Inputs));
                    foreach(var item in plan.Choices.Where(c=>c.Parts==null))BoundSlot(item.Variant,item.Slot);
                    continue;
                }
                if(form!=null){
                    foreach(var item in form){
                        if(item.Parts==null)Texture(new(item.Name,item.Open,Sources:item.Sources,IsAtlas:item.IsAtlas),item.Slot);
                        else foreach(var mesh in item.Parts)Part(item.Slot,mesh);
                    }
                }else if(!Disabled(ini) && manifest.StaticLooks(c,ini.Name,Notices,linked,missingControls) is {} live){
                    Choices.AddRange(live.Initial.Select(item=>item with {Plan=live}));
                    foreach(var item in live.Initial.Where(c=>c.Parts==null))BoundSlot(item.Variant,item.Slot);
                    presetFiles.UnionWith(live.Files);
                    presetDeclarations.UnionWith(manifest.Definitions.Select(d=>d.File.Name));
                    presetUsed.UnionWith(live.Mapped);
                    foreach(var f in live.Files.Except(live.Mapped,StringComparer.OrdinalIgnoreCase).Where(PngTexture.IsTexture))
                        fileReasons.TryAdd(f,Locale.Text("wardrobeLibrary.ConditionalBindingNoAssociatedMaterialWasIdentifiedFor"));
                    hasPresets=true;
                }else{
                    if(linked)Notices.Add(Locale.Text("wardrobeLibrary.CouldNotBuildEveryVariantFromTheShared", Path.GetFileName(ini.Name)));
                    manifest.Bind(c,Texture,(slot,p)=>{
                        if(!Disabled(ini) || !presetFiles.Contains(p.Positions.Name))Part(slot,p);
                    },f=>unusedTextures.Add(f),(f,s)=>conflicts.Add((f.Name,s.Name)));
                }
            }
            if(!Disabled(ini))foreach(string issue in manifest.FileIssues)Notices.Add(Locale.Text("report.detail",ini.Name,issue));
            if(!hasPresets)manifests.Add(manifest);
            foreach(string file in manifest.UnreferencedTextures)
                fileReasons.TryAdd(file,Locale.Text("wardrobeLibrary.TheIniDeclaresThisTextureButNoCommand"));
            foreach(var (folder,slot) in manifest.BoundMaterials)BoundSlot(folder,slot);
            // A spare declaration may point into a different folder from the active map.
            if(assigned.Count>0)foreach(string file in manifest.UnreferencedTextures)
                if(Profile.NamedSlots(Path.GetFileNameWithoutExtension(file),candidates[0].Character) is [var slot] && assigned.Contains(slot))
                    unusedTextures.Add(file);
            Notices.UnionWith(manifest.DrawIssues);
            blocked.UnionWith(manifest.UnsupportedMeshes);
            UnsupportedDrawCharacters.UnionWith(manifest.UnsupportedMeshes.Select(m=>known[m.Slot].Character));
            foreach(var missing in manifest.MissingPositions){
                missingPositions.Add(missing);MissingPositionCharacters.Add(known[missing.Slot].Character);
            }
        }
        // A texture can be shared by unrelated meshes. An alias for that
        // texture cannot reassign a position stream already bound by the INI.
        foreach(var (key,list) in parts)
            foreach(var part in list)RecordPosition(part.Positions.Name,key.slot,part.Layout.ObjectId);
        foreach(var manifest in manifests) {
            foreach(var body in CharacterCatalog.Current.Bodies??[]){
                if(preferred!=null && body.Prefix!=preferred)continue;
                var model=manifest.StockBody(body,preferred==body.Prefix);
                if(model!=null && AllowsInferredMesh(model.Positions.Name,body.Slot,model.Layout.ObjectId) &&
                    !presetFiles.Contains(model.Positions.Name) && !blocked.Contains((model.Positions.Name,body.Slot,model.Layout.ObjectId)) &&
                    !missingPositions.Contains((Path.GetDirectoryName(model.Positions.Name)??"",body.Slot,model.Layout.ObjectId))){
                    Recognized.Add(body.Prefix);Part(known[body.Slot],model);
                }
            }
        }
        var selected=CharacterCatalog.Current.Costumes.FirstOrDefault(c=>c.Id==preferred);
        if(overlayFolders.Count>0 && manual==null){
            var spare=files.Where(f=>PngTexture.IsTexture(f.Name) && overlayFolders.Contains(Path.GetDirectoryName(f.Name)) &&
                !referencedAssets.Contains(f.Name) && !textures.ContainsKey(f.Name) && !presetUsed.Contains(f.Name) &&
                Profile.NamedSlots(Path.GetFileNameWithoutExtension(f.Name)).Length==0).Select(f=>f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            unusedTextures.UnionWith(spare);
            if(spare.Count>0)Notices.Add(Locale.Text("wardrobeLibrary.TheOnScreenMenuFolderContainsAdditionalImages", spare.Count));
        }
        var checkedHashes=new Dictionary<ImportFile,string>();
        string Fingerprint(ImportFile f) {
            if(!checkedHashes.TryGetValue(f,out var sig)){sig=Files.Hash(f.Bytes(90*1024*1024));checkedHashes[f]=sig;}
            return sig;
        }
        foreach(var f in files.Concat(generated.Values).Where(f=>PngTexture.IsTexture(f.Name))) {
            if(manual==null && unusedTextures.Contains(f.Name) && !textures.ContainsKey(f.Name) && !conflicts.Any(p=>p.File==f.Name))continue;
            if(manual==null && presetFiles.Contains(f.Name) && !textures.ContainsKey(f.Name)){
                if(!presetUsed.Contains(f.Name)){
                    fileReasons.TryAdd(f.Name,Locale.Text("wardrobeLibrary.TheVariantPackageContainsThisFileButNo"));
                    Other.Add(f.Name);
                }
                continue;
            }
            var stem=Path.GetFileNameWithoutExtension(f.Name);
            Slot[] destinations;
            if(manual!=null)destinations=[manual];
            else if(textures.TryGetValue(f.Name,out var explicitSlots))
                destinations=explicitSlots.Where(s=>selected==null || selected.Character==s.Character).ToArray();
            else if(effectFiles.Contains(f.Name))destinations=[];
            else {
                var hits=Profile.NamedSlots(stem,selected?.Character);
                // A filename is only a fallback. A nearby INI already chose this material's texture.
                if(hits.Length==1 && boundTextureSlots.Contains(Path.Combine(Path.GetDirectoryName(f.Name)??"",hits[0].Name)) &&
                    !conflicts.Any(p=>p.File==f.Name))continue;
                destinations=hits.Length==1?hits:[];
            }
            if(manual==null && conflicts.Any(p=>p.File==f.Name)) {
                MaterialConflictCharacters.UnionWith(conflicts.Where(p=>p.File==f.Name).Select(p=>known[p.Slot].Character));
                destinations=destinations.Where(s=>!conflicts.Contains((f.Name,s.Name))).ToArray();
            }
            if(destinations.Length==0) {
                if(!declaredFiles.Contains(f.Name) && f.Name.EndsWith(".png",StringComparison.OrdinalIgnoreCase))continue;
                if(declaredFiles.Contains(f.Name))fileReasons.TryAdd(f.Name,Locale.Text("wardrobeLibrary.TheIniDeclaresTheFileWithoutAssigningIt"));
                string suffix=new[]{"-old","_old",".old","-backup","_backup",".bak"}.FirstOrDefault(s=>stem.EndsWith(s,StringComparison.OrdinalIgnoreCase));
                bool backup=!declaredFiles.Contains(f.Name) && suffix!=null &&
                    textures.ContainsKey(Path.Combine(Path.GetDirectoryName(f.Name)??"",stem[..^suffix.Length]+".dds"));
                (backup?Backups:Other).Add(f.Name);continue;
            }
            foreach(var slot in destinations) {
                var prior=Choices.Where(c=>c.Slot.Name==slot.Name && c.Variant==(Path.GetDirectoryName(f.Name)??""));
                if(prior.Any(c=>Fingerprint(f)==Fingerprint(new(c.Name,c.Open))))continue;
                Choices.Add(new(f.Name,slot,f.Open,Declared:textures.ContainsKey(f.Name),IsAtlas:f.IsAtlas));
            }
        }
        if(Geometry)foreach(var folder in files.GroupBy(f=>Path.GetDirectoryName(f.Name)??"",StringComparer.OrdinalIgnoreCase)) {
            var basename=folder.ToLookup(f=>Path.GetFileName(f.Name),StringComparer.OrdinalIgnoreCase);
            void Named(string slotName,MeshLayout layout,string prefix,string[] groups) {
                ImportFile Find(string suffix){var hits=basename[prefix+suffix].ToArray();return hits.Length==1?hits[0]:null;}
                var pos=Find("Position.buf");if(pos==null)return;
                if(presetFiles.Contains(pos.Name) || !AllowsInferredMesh(pos.Name,slotName,layout.ObjectId))return;
                if(blocked.Contains((pos.Name,slotName,layout.ObjectId)) || missingPositions.Contains((folder.Key,slotName,layout.ObjectId)))return;
                var blend=Find("Blend.buf");var uv=Find("Texcoord.buf");if(blend==null || uv==null)return;
                var ib=groups.Select(g=>Find(g+".ib")).ToArray();if(ib.Any(f=>f==null || widths.GetValueOrDefault(f.Name)==0))return;
                Part(known[slotName],new(layout,pos,blend,uv,ib.Select(f=>(f,widths[f.Name])).ToArray()));
            }
            var components=CharacterCatalog.Current.Costumes.Where(c=>selected==null||c==selected)
                .SelectMany(costume=>costume.Components.Where(c=>c.Layout!=null).Select(c=>(Prefix:costume.Id+c.Name,Component:c))).ToArray();
            foreach(var (prefix,c) in components)Named(c.MeshSlot,c.Layout,prefix,c.Groups);
            var prefixes=basename.Where(g=>g.Key.EndsWith("Position.buf",StringComparison.OrdinalIgnoreCase)).Select(g=>g.Key[..^"Position.buf".Length]).ToArray();
            foreach(string prefix in prefixes) {
                if(prefix.Length==0 || components.Any(p=>string.Equals(p.Prefix,prefix,StringComparison.OrdinalIgnoreCase)))continue;
                var guesses=new List<(Component Component,string[] Groups)>();
                foreach(var (_,c) in components) {
                    var aliases=c.Materials.Where(m=>m.Slot!=null).SelectMany(m=>known[m.Slot].Aliases
                        .Where(a=>a.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && a.EndsWith(m.Kind,StringComparison.OrdinalIgnoreCase) && a.Length>prefix.Length+m.Kind.Length)
                        .Select(a=>a[prefix.Length..^m.Kind.Length])).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    if(c.Groups.Length==1) {
                        var suffixes=aliases.Where(s=>basename.Contains(prefix+s+".ib") && !prefixes.Any(other=>other.Length>prefix.Length &&
                            (prefix+s).StartsWith(other,StringComparison.OrdinalIgnoreCase))).ToArray();
                        if(suffixes.Length==1)guesses.Add((c,suffixes));
                    } else if(c.Groups.Intersect(aliases,StringComparer.OrdinalIgnoreCase).Any() && c.Groups.All(g=>basename.Contains(prefix+g+".ib")))
                        guesses.Add((c,c.Groups));
                }
                if(guesses.Count==1){var (c,groups)=guesses[0];Named(c.MeshSlot,c.Layout,prefix,groups);}
            }
        }
        List<PartFiles> WithVisibility(List<PartFiles> mesh,string slot,string folder)=>
            mesh.Select(p=>hides.TryGetValue((p.ManifestFolder??folder,slot,p.Layout.ObjectId),out var requests)?p with {Hides=requests.ToArray()}:p).ToList();
        for(int i=0;i<Choices.Count;i++) {
            var item=Choices[i];
            if(item.Preset!=null && item.Parts!=null)Choices[i]=item with {Parts=WithVisibility(item.Parts,item.Slot.Name,item.Variant)};
        }
        foreach(var (key,list) in parts) {
            var slot=known[key.slot];
            void Model(List<PartFiles> selectedParts,MeshStyle style) {
                selectedParts=WithVisibility(selectedParts,key.slot,key.folder);
                Choices.Add(new(selectedParts[0].Positions.Name,slot,null,selectedParts,Declared:style?.Default==true,Style:style));
            }
            var styles=list.Select(p=>p.Style).OfType<MeshStyle>().DistinctBy(s=>s.Identity).ToArray();
            if(styles.Select(s=>s.Variable).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1) {
                foreach(var style in styles)Model(list.Where(p=>p.Style==null || p.Style.Identity==style.Identity).ToList(),style);
            } else Model(list.Where(p=>p.Style==null || p.Style.Default).ToList(),null);
        }
    }
    public void Dispose()=>archive.Dispose();
}

internal sealed class WardrobeLibrary {
    internal string Root { get; }
    internal WardrobeLibrary(string root) { Root=Path.GetFullPath(root); }
    internal static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SkinSwitchNative");
    internal string Folder(string id) {
        if (!Guid.TryParseExact(id,"N",out _)) throw new InvalidDataException(Locale.Text("wardrobeLibrary.InvalidSkinId"));
        return Files.Beneath(Root,"Skins/"+id);
    }
    internal Skin Get(string id) {
        var skin=Files.Read<Skin>(Files.Beneath(Folder(id),"skin.json"));
        if (skin.Id!=id || string.IsNullOrWhiteSpace(skin.Title) || skin.Textures is not {Length: >0} ||
            skin.Textures.Length>Profile.Current.Targets.Length || skin.Textures.Select(x=>x.Slot).Distinct().Count()!=skin.Textures.Length ||
            skin.Textures.Any(t=>!Profile.ByName.TryGetValue(t.Slot,out var host) || host.Character!=skin.Character ||
                (t.AdditionalSlots??[]).Any(n=>!Profile.ByName.TryGetValue(n,out var part) || part.Character!=host.Character ||
                    part.Binding==null || part.File!=host.File || part.Offset!=host.Offset)))
            throw new InvalidDataException(Locale.Text("wardrobeLibrary.DamagedSkinDescription"));
        // Earlier releases kept unused resource declarations in the stored import report.
        if(skin.ReportMessages==null && skin.ImportNotes is {Length:>0} notes)
            skin=skin with {ImportNotes=notes.Where(n=>n?.Contains(".ini — Оголошено відсутній файл без команди використання — ",StringComparison.OrdinalIgnoreCase)!=true).ToArray()};
        return skin;
    }
    internal List<Skin> List() {
        var dir=Files.Beneath(Root,"Skins");
        if (!Directory.Exists(dir)) return [];
        var skins=new List<Skin>();
        foreach(string folder in Directory.GetDirectories(dir)) {
            string name=Path.GetFileName(folder);
            if(Guid.TryParseExact(name,"N",out _)) {
                try { skins.Add(Get(name)); } catch(DirectoryNotFoundException) { /* Removed by another window. */ }
            } else if(name.StartsWith(".removed-",StringComparison.Ordinal) && Guid.TryParseExact(name[9..],"N",out _))
                PurgeRemoved(name);
        }
        return skins.OrderBy(s=>s.Title,StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    internal void Remove(string id) {
        string folder=Folder(id),name=".removed-"+id;
        string removed=Files.Beneath(Root,"Skins/"+name);
        if(Directory.Exists(folder))Directory.Move(folder,removed);
        PurgeRemoved(name);
    }
    void PurgeRemoved(string name) {
        string folder=Files.Beneath(Root,"Skins/"+name);
        // The rename commits removal. Retry cleanup on refresh if a file is temporarily in use.
        try { Directory.Delete(folder,true); } catch(IOException) { } catch(UnauthorizedAccessException) { }
    }
    static string ContentKey(Skin skin){
        var resources=Files.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
        skin.Character,skin.Title,Resources=skin.Textures.OrderBy(t=>t.Slot,StringComparer.Ordinal)
            .Select(t=>t with {AdditionalSlots=t.AdditionalSlots?.Order(StringComparer.Ordinal).ToArray()})
        }));
        return skin.HiddenInPreview is {Length:>0} hidden?Files.Hash(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{resources,hidden})):resources;
    }
    internal static bool SameResources(Skin a,Skin b)=>ContentKey(a with {Title=""})==ContentKey(b with {Title=""});
    internal BatchResult ImportAll(string game,IEnumerable<LookSelection> variants,bool partial,int choiceCount,Action<string> progress=null,CancellationToken stop=default,Func<List<Choice>,string[]> report=null) {
        game=Files.Game(game);
        var existing=new Dictionary<string,Skin>();
        foreach(var skin in List())existing.TryAdd(ContentKey(skin),skin);
        var titles=new HashSet<(string Character,string Title)>();
        var result=new BatchResult();
        int index=0;
        foreach(var variant in variants) {
            if(stop.IsCancellationRequested){result.Stopped=true;break;}
            string title=variant.Title;
            for(int n=2;!titles.Add((variant.Character,title));n++)title=$"{variant.Title} ({n})";
            index++;
            progress?.Invoke(Locale.Text("wardrobeLibrary.ImportingVariant", index, title));
            try {
                if(variant.Error!=null)throw new InvalidDataException(variant.Error);
                var saved=Store(game,title,variant.Items,partial || variant.Items.Count!=choiceCount,existing,report?.Invoke(variant.Items));
                if(saved.added)result.Added++;else result.Existing++;
                result.FirstId??=saved.skin.Id;
                result.Notes.UnionWith(saved.notes);
            } catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException) {
                result.Errors.Add(Locale.Text("wardrobeLibrary.outfitError", title, ex.Message));
            }
        }
        return result;
    }
    internal (Skin skin, List<string> notes) Import(string game,string title,List<Choice> choices,bool partial,string[] report=null,CancellationToken stop=default) {
        var result=Store(game,title,choices,partial,null,report,stop);
        return (result.skin,result.notes.Concat(result.unchanged).ToList());
    }
    (Skin skin,List<string> notes,List<string> unchanged,bool added) Store(string game,string title,List<Choice> choices,bool partial,Dictionary<string,Skin> existing,string[] report,CancellationToken stop=default) {
        if (choices.Count==0 || choices.Select(x=>x.Slot.Character).Distinct().Count()!=1 ||
            choices.Select(x=>x.Slot.Name).Distinct().Count()!=choices.Count)
            throw new InvalidDataException(Locale.Text("wardrobeLibrary.SelectOneCharacterAndOneVariantOfEach"));
        if(string.IsNullOrWhiteSpace(title))throw new InvalidDataException(Locale.Text("wardrobeLibrary.EnterASkinName"));
        game=Files.Game(game);
        var store=Files.Beneath(Root,"Skins");Directory.CreateDirectory(store);
        string id=Guid.NewGuid().ToString("N"),stage=Files.Beneath(store,".import-"+id);
        Directory.CreateDirectory(stage);
        try {
            NativeTextures.Init(stage);
            var maps=new List<Converted>();var notes=new List<string>();var unchanged=new List<string>();
            var layers=new List<TransparentLayer>();
            foreach (var group in choices.GroupBy(c=>(c.Slot.File,c.Slot.Offset))) {
                stop.ThrowIfCancellationRequested();
                var choice=group.First();
                var stock=Files.Stock(game,choice.Slot.File);
                var target=Path.Combine(stage,choice.Slot.Name+".blk");
                if(choice.Slot.Binding!=null) {
                    try {maps.Add(NativeMaterialTexture.Convert(group.ToArray(),game,stage,target));}
                    catch(Exception ex){throw new IOException(string.Join(", ",group.Select(c=>c.Name))+" — "+ex.Message,ex);}
                    continue;
                }
                if(choice.Parts!=null) {
                    try {
                        var parts=choice.Parts.Select(p=>SurfaceMasks.Split(choice.Slot.Name,p,layers,notes,stop)).ToList();
                        var mesh=NativeGeometry.Convert(choice.Slot,stock,parts,stage,target,notes,partial);
                        if(mesh!=null)maps.Add(mesh);else unchanged.Add(Locale.Text("wardrobeLibrary.MatchesTheOriginal", choice.DisplayName));
                    } catch(Exception ex){throw new IOException((choice.Parts.Count==1?choice.DisplayName:choice.Slot.Character)+" — "+ex.Message,ex);}
                    continue;
                }
                var dds=Path.Combine(stage,"source.dds");
                using (var src=choice.Open()) using (var dest=File.Create(dds)) {
                    byte[] buffer=new byte[65536]; int count;
                    while ((count=src.Read(buffer))>0) {
                        if(dest.Length+count>90L*1024*1024)throw new InvalidDataException(Locale.Text("wardrobeLibrary.ThisDdsExceedsThe90MibPerTexture"));
                        dest.Write(buffer,0,count);
                    }
                }
                try {
                    var map=NativeTextures.ConvertTexture(choice.Slot,stock,dds,stage,target,choice.IsAtlas);
                    if(map!=null) maps.Add(map); else unchanged.Add(Locale.Text("wardrobeLibrary.MatchesTheOriginal", choice.DisplayName));
                } catch(Exception ex) { throw new IOException(choice.Name+" — "+ex.Message,ex); }
            }
            List<SavedSurface> surfaces;
            try{surfaces=TransparentPrefab.Write(game,stage,layers,choices,maps,stop);}
            catch(Exception ex) when(layers.Count>0 && ex is InvalidDataException or NotSupportedException or EndOfStreamException){
                // A topology split and its renderer/material are one operation. If this game
                // layout cannot host the material, restore every original draw before saving.
                var affected=layers.Select(l=>l.Mesh).ToHashSet();
                var hosts=affected.SelectMany(n=>TransparencyCatalog.Current.Routes[n]).ToHashSet();
                foreach(string name in hosts)File.Delete(Path.Combine(stage,name+".blk"));
                maps.RemoveAll(m=>hosts.Contains(m.Slot)||affected.Contains(m.Slot));
                foreach(var c in choices.Where(c=>affected.Contains(c.Slot.Name))){
                    var path=Path.Combine(stage,c.Slot.Name+".blk");File.Delete(path);
                    var restored=NativeGeometry.Convert(c.Slot,Files.Stock(game,c.Slot.File),c.Parts,stage,path,null,partial);
                    if(restored!=null)maps.Add(restored);
                }
                notes.Add(Locale.Text("wardrobeLibrary.TransparencyWasSkippedForThisLook", ex.Message));surfaces=[];
            }
            if (maps.Count==0) throw new InvalidDataException(Locale.Text("wardrobeLibrary.AllSelectedResourcesMatchTheOriginals"));
            File.Delete(Path.Combine(stage,"source.dds")); File.Delete(Path.Combine(stage,"input.blk"));
            var warnings=(report??[]).Concat(notes).Distinct().ToArray();
            var hidden=choices.SelectMany(c=>(c.Parts??[]).Where(p=>p.HiddenInPreview).Select(p=>new PreviewOmission(c.Slot.Name,p.Layout.ObjectId)))
                .Distinct().OrderBy(p=>p.Slot,StringComparer.Ordinal).ThenBy(p=>p.ObjectId).ToArray();
            var skin=new Skin(id,title.Trim(),choices[0].Slot.Character,partial,maps.ToArray(),warnings,HiddenInPreview:hidden.Length>0?hidden:null,
                TransparentSurfaces:surfaces.Count==0?null:surfaces.ToArray(),
                ReportMessages:warnings.Length==0?null:warnings.Select(ReportMessage.Capture).ToArray());
            string key=null;
            if(existing!=null) {
                key=ContentKey(skin);
                if(existing.TryGetValue(key,out var prior) && Directory.Exists(Folder(prior.Id)))return(prior,notes,unchanged,false);
                skin=skin with {Id=key[..32].ToLowerInvariant()};
            }
            Files.Save(Path.Combine(stage,"skin.json"),skin);
            try {Directory.Move(stage,Folder(skin.Id));}
            catch(IOException) when(existing!=null && Directory.Exists(Folder(skin.Id))) {
                var prior=Get(skin.Id);
                if(ContentKey(prior)!=key)throw;
                existing[key]=prior;return(prior,notes,unchanged,false);
            }
            if(existing!=null)existing[key]=skin;
            return (skin,notes,unchanged,true);
        } finally { if(Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
}
