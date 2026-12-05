using System.IO.Compression;
using SkinSwitchNative;

internal static class WardrobeCheck {
    static void Check(bool condition,string message){if(!condition)throw new Exception(message);}
    [STAThread]
    static int Main(string[] args) {
        if (args.Length==0 && string.Equals(Path.GetFileName(Environment.ProcessPath),"GenshinImpact.exe",StringComparison.OrdinalIgnoreCase)) {
            try {File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"launched.txt"),Environment.CurrentDirectory);return 0;}
            catch {return 1;}
        }
        try {
            if(args is ["--languages"]){LanguageCheck.Run();return 0;}
            // These regression checks exercise the original Ukrainian UI and author fixtures.
            Locale.LoadFile(Path.Combine(AppContext.BaseDirectory,"translations","uk.json"));
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Exception uiError=null;
            Application.ThreadException+=(_,e)=>{uiError=e.Exception;Console.Error.WriteLine(e.Exception);};
            Control.CheckForIllegalCrossThreadCalls=true;
            if(args is ["--preview",var previewGame,var libraryRoot,var title,var png]) {
                var shelf=new WardrobeLibrary(libraryRoot);
                var skin=shelf.List().Single(s=>s.Title==title);
                var scene=PreviewScene.Load(shelf,skin,previewGame,default);
                using var picture=OutfitRenderer.Render(scene,640,700,0,false,default);
                picture.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                Console.WriteLine(string.Join(", ",scene.Parts.Select(p=>p.Name+" "+p.Indices.Length+" "+p.Texture?.Width)));
            }
            else if(args is ["--transparency",var gamePath,var alphaZip,var alphaMode,var shot])TransparencyCheck.Run(gamePath,alphaZip,alphaMode,shot);
            else if(args is ["--installed-surfaces",var liveGame,var liveLibrary,var character])TransparencyCheck.Installed(liveGame,new WardrobeLibrary(liveLibrary),character);
            else if(args is ["--upgrade-transparency",var alphaGame,var alphaLibrary,var alphaCard])MultiMaterialCheck.Upgrade(alphaGame,alphaLibrary,alphaCard,true);
            else if(args is ["--face-preview",var gameRoot,var archiveWithPupils])GalleryCheck.FacialPreview(gameRoot,archiveWithPupils);
            else if(args is ["--face-alignment",var alignmentGame,var alignmentZip])GalleryCheck.FaceAlignment(alignmentGame,alignmentZip);
            else if(args is ["--fitting-camera",var fittingGame,var fittingZip,var fittingShot])FittingCheck.Run(fittingGame,fittingZip,fittingShot);
            else if(args is ["--builder-packages",var builderGame,var folder])BuilderCheck.Packages(builderGame,folder);
            else if(args is ["--dependent-menu",var menuGame,var menuArchive,var menuCaption])DependentMenuCheck.Run(menuGame,menuArchive,menuCaption);
            else if(args is ["--builder-window",var uiGame,var uiZip])BuilderCheck.Window(uiGame,uiZip);
            else if(args is ["--builder-window",var shotGame,var shotZip,var editorPng])BuilderCheck.Window(shotGame,shotZip,editorPng);
            else if(args is ["--audit-archives",var auditGame,var downloadsRoot,var mode])ArchiveCheck.Run(auditGame,downloadsRoot,mode);
            else if(args is ["--import-patterns"])ImportPatternCheck.Run();
            else if(args is ["--keyed-outfit",var keyedGame,var keyedZip])KeyedOutfitCheck.Run(keyedGame,keyedZip);
            else if(args is ["--model-forms",var formGame,var formFile])ModelFormsCheck.Run(formGame,formFile);
            else if(args is ["--gallery",var galleryGame,var existing,var screenshot])GalleryCheck.Run(galleryGame,existing,screenshot);
            else if(args is ["--wardrobe-window",var wardrobeGame,var shelfPath,var windowShot])GalleryCheck.LibraryWindow(wardrobeGame,shelfPath,windowShot);
            else if(args is ["--form-materials",var formsGame,var formSkin])FormMaterialCheck.Run(formsGame,formSkin);
            else if(args is ["--form-variants",var variantGame,var variantZip])FormMaterialCheck.Run(variantGame,variantZip,variants:true);
            else if(args is ["--form-materials",var oldGame,var oldZip,var oldShelf,var oldId])FormMaterialCheck.Run(oldGame,oldZip,oldShelf,oldId);
            else if(args is ["--thumbnail-timing",var tileGame,var tileLibrary])ThumbnailCheck.Run(tileGame,tileLibrary);
            else if(args is ["--draw-cycles",var stockGame,var cycleZip])DrawCycleCheck.Run(stockGame,cycleZip);
            else if(args is ["--authored-names",var namedZip])DrawCycleCheck.AuthoredNames(namedZip);
            else if(args is ["--wardrobe-labels",var labeledZip])DrawCycleCheck.WardrobeLabels(labeledZip);
            else if(args is ["--blender-export",var exportedZip])DrawCycleCheck.BlenderExport(exportedZip);
            else if(args is ["--blender-masks",var exportedMasks,var inheritedMasks,var guardedMasks])DrawCycleCheck.BlenderMasks(exportedMasks,inheritedMasks,guardedMasks);
            else if(args is ["--blender-compound",var compoundZip])DrawCycleCheck.BlenderCompound(compoundZip);
            else if(args is ["--blender-order",var originalOrder,var customOrder])DrawCycleCheck.BlenderOrder(originalOrder,customOrder);
            else if(args is ["--blender-author-variants",var fixtures])DrawCycleCheck.BlenderAuthorVariants(fixtures);
            else if(args is ["--surfaces",var surfaceGame,var colors,var costumes])VariantSurfaceCheck.Run(surfaceGame,colors,costumes);
            else if(args is ["--presets",var directory])PresetCheck.Run(directory);
            else if(args is ["--material-draws",var archive])MultiMaterialCheck.Run(archive);
            else if(args is ["--shared-materials",var sharedArchive])MultiMaterialCheck.SharedSurfaces(sharedArchive);
            else if(args is ["--shared-materials",var sharedGame,var inheritedArchive])MultiMaterialCheck.SharedSurfaces(inheritedArchive,sharedGame);
            else if(args is ["--upgrade-material-draws",var testGame,var oldLibrary,var card])MultiMaterialCheck.Upgrade(testGame,oldLibrary,card);
            else if(args is ["--upgrade-streamed-atlas",var atlasGame,var atlasLibrary,var atlasCard])MultiMaterialCheck.Upgrade(atlasGame,atlasLibrary,atlasCard,streamedAtlas:true);
            else if(args is ["--stock-streaming",var stockGamePath,var skinsPath,var selectedIds])PackLayoutCheck.Run(stockGamePath,skinsPath,selectedIds);
            else if(args is ["--batch",var originalGame,var packages])BatchCheck.Run(originalGame,packages);
            else if(args is ["--normal-maps",var game,var zip])NormalMapCheck.Run(game,zip);
            else if(args is ["--cross-packs",var stock,var downloads])CrossPackCheck.Run(stock,downloads);
            else Run(args);
            if(uiError!=null)throw new InvalidOperationException("WinForms failed during the check.",uiError);
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
    }
    static void Run(string[] args) {
        if(args.Length!=3)throw new ArgumentException("Expected game folder, FurinaOpenJacket folder and Hu Tao texture folder.");
        var dir=Directory.CreateTempSubdirectory("wardrobe-check-").FullName;
        string game=Path.Combine(dir,"Game"),data=Path.Combine(game,"GenshinImpact_Data");
        Directory.CreateDirectory(game);
        try {
            File.WriteAllText(Path.Combine(game,"config.ini"),"[General]\ngame_version=7.2.0\n");
            File.Copy(Environment.ProcessPath,Path.Combine(game,"GenshinImpact.exe"));
            foreach(var file in Directory.EnumerateFiles(AppContext.BaseDirectory).Where(f=>f.EndsWith(".dll")||f.EndsWith(".json")))
                File.Copy(file,Path.Combine(game,Path.GetFileName(file)));
            var profile=Profile.Current;
            var newProfiles=CharacterCatalog.Current.Costumes.Where(c=>new[]{"RaidenShogun","Nahida","Xiangling","JeanCN","Xingqiu"}.Contains(c.Id)).ToArray();
            Check(newProfiles.Length==5,"Character catalog was not embedded");
            var targets=profile.Targets.Where(s=>s.Character is "Furina" or "HuTao" || newProfiles.Any(c=>c.Character==s.Character)).ToArray();
            var used=targets.Select(s=>s.File).Concat(targets.Where(s=>s.Binding!=null).Select(s=>profile.Template(s.Binding.Template).File))
                .Concat(profile.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct().ToDictionary(k=>k,k=>profile.Files[k]);
            foreach(var (rel,hash) in used) {
                var backup=Path.Combine(args[0],".skinswitch-native","original",rel);
                var src=File.Exists(backup)?backup:Path.Combine(args[0],"GenshinImpact_Data",rel);var dst=Path.Combine(data,rel);
                Check(Files.Hash(src)==hash,"Stock fixture differs: "+rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));File.Copy(src,dst);
            }
            var lib=new WardrobeLibrary(Path.Combine(dir,"Library"));
            var inst=new Installation(game,lib,()=>false);
            using var source=new ImportSource(args[1]);
            Check(source.Geometry && source.Scripts && source.Other.Count==0 && source.Backups.SequenceEqual(new[]{"FurinaWhiteHeadDiffuse-old.dds"}),"Furina texture classification failed");
            var materials=source.Choices.Where(c=>c.Slot.Binding!=null).ToArray();
            Check(materials.All(c=>c.Declared) && new[]{"FurinaWhiteBodyNormalMap.dds","FurinaWhiteHeadNormalMap.dds","FurinaWhiteDressLightMap.dds"}.All(n=>materials.Any(c=>c.Name==n)),
                "Missing declared Furina material texture");
            using(var dialog=new ImportDialog(source)){
                dialog.CreateControl();Check(dialog.Chosen.ToHashSet().SetEquals(source.Choices),"Single outfit omitted a recognized part");
                Check(!Descendants(dialog).Any(c=>c is ComboBox or CheckedListBox) && dialog.AcceptButton is Button{Enabled:true,Text:"Додати до гардероба"},"Single outfit requires a technical choice");
            }
            var body=source.Choices.Single(x=>x.Name.EndsWith("WhiteBodyDiffuse.dds"));
            string zip=Path.Combine(dir,"Furina.zip");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)){var e=z.CreateEntry("variant/FurinaBodyDiffuse.dds");using var w=e.Open();using var s=body.Open();s.CopyTo(w);}
            using var zipped=new ImportSource(zip);
            var f=lib.Import(game,"Фуріна · перший варіант",zipped.Choices,false).skin;
            inst.Apply("enable",f.Id);Check(inst.Current().Enabled["Furina"]==f.Id,"First activation failed");
            VerifyInstance(game,lib,f);
            string partial=Path.Combine(dir,"another.dds");using(var raw=body.Open())using(var output=File.Create(partial)){raw.CopyTo(output);}
            // Swap complete BC7 blocks of valid texture data to exercise a distinct static variant.
            var bytes=File.ReadAllBytes(partial);Array.Copy(bytes,148+16384,bytes,148+405504,2048);File.WriteAllBytes(partial,bytes);
            using var secondSource=new ImportSource(partial,body.Slot);
            var furinaModel=source.Choices.Single(x=>x.Parts!=null);
            Check(furinaModel.Parts.Count==2,"Missing hair model");
            string modelZip=Path.Combine(dir,"geometry.zip");
            using(var archive=ZipFile.Open(modelZip,ZipArchiveMode.Create)) {
                var manifest=new System.Text.StringBuilder();
                foreach(var part in furinaModel.Parts) {
                    foreach(var resource in new[]{part.Positions,part.Weights,part.Uvs}.Concat(part.Indices.Select(i=>i.File))) {
                        using var src=resource.Open();using var dst=archive.CreateEntry("variant/"+resource.Name).Open();src.CopyTo(dst);
                    }
                    foreach(var (resource,width) in part.Indices)manifest.AppendLine($"[{resource.Name}]\nformat=DXGI_FORMAT_R{width*8}_UINT\nfilename=.\\variant\\{resource.Name}");
                }
                using var writer=new StreamWriter(archive.CreateEntry("skin.ini").Open());writer.Write(manifest);
            }
            using var packedModel=new ImportSource(modelZip);
            var zipGeometry=packedModel.Choices.Single(x=>x.Parts!=null);Check(zipGeometry.Parts.Count==2,"ZIP geometry incomplete");
            var rest=source.Choices.Where(c=>c!=body && c.Parts==null).Append(zipGeometry).ToList();
            var second=lib.Import(game,"Фуріна · другий варіант",[..secondSource.Choices,..rest],false).skin;
            VerifyModel(lib,second,furinaModel);
            foreach(var map in secondSource.Choices.Concat(rest).Where(c=>c.Slot.Binding!=null))
                NormalMapCheck.VerifyMaterial(lib,second,map,data,dir);
            inst.Apply("enable",second.Id);
            Check(inst.Current().Enabled.Count==1 && inst.Current().Enabled["Furina"]==second.Id,"Conflicting skins stacked");
            VerifyInstance(game,lib,second);
            using var hutaoSource=new ImportSource(args[2]);
            using var variantDialog=new ImportDialog(hutaoSource);
            var selector=Descendants(variantDialog).OfType<ComboBox>().Single();
            Check(selector.Items.Cast<string>().SequenceEqual(new[]{"Hutao Angelic Butterfly","Hutao Dark Butterfly"}),"Variant names or order are incorrect");
            Check(variantDialog.Chosen.Count>=6 && variantDialog.Chosen.All(c=>c.Variant=="Hutao Angelic Butterfly"),"Incorrect light outfit");
            var light=lib.Import(game,variantDialog.SkinTitle,variantDialog.Chosen,true).skin;
            Check(light.Title=="Hutao Angelic Butterfly","Incorrect light outfit title");
            selector.SelectedIndex=1;
            var choices=variantDialog.Chosen;
            Check(choices.Count>=6 && choices.All(x=>x.Variant=="Hutao Dark Butterfly") && variantDialog.SkinTitle=="Hutao Dark Butterfly","Variant selection mixed folders");
            var hu=lib.Import(game,variantDialog.SkinTitle,choices,true).skin;
            Check(hu.Textures.Any(t=>light.Textures.Any(u=>t.Slot==u.Slot && t.Sha!=u.Sha)),"Light and dark choices used the same textures");
            CheckGrouping(source.Choices,choices);
            VerifyModel(lib,hu,choices.Single(x=>x.Parts!=null));
            inst.Apply("enable",hu.Id);Check(inst.Current().Enabled.Count==2,"Independent character lost");
            bool confirm=false;string question=null;
            using(var window=new WardrobeWindow(lib,game,message=>{question=message;return confirm;})) {
                window.ShowInTaskbar=false;window.Opacity=0;Exception error=null;
                window.Shown+=async (_,_)=>{
                    try {
                        var list=Descendants(window).OfType<ListView>().Single();
                        Check(list.Items.Count==4 && list.Items.Cast<ListViewItem>().Count(i=>i.SubItems[2].Text=="Увімкнено")==2,"Published wardrobe state differs from installation");
                        var remove=Descendants(window).OfType<Button>().Single(b=>b.Text=="Видалити");
                        list.SelectedItems.Clear();
                        Check(!remove.Enabled,"Remove enabled without a selection");
                        list.Items.Cast<ListViewItem>().Single(i=>((Skin)i.Tag).Id==f.Id).Selected=true;
                        Check(remove.Enabled,"Selected skin cannot be removed");
                        remove.PerformClick();
                        Check(question.Contains(f.Title) && Directory.Exists(lib.Folder(f.Id)) && list.Items.Count==4,"Cancel removed a skin");
                        confirm=true;remove.PerformClick();
                        var timeout=System.Diagnostics.Stopwatch.StartNew();
                        while(!list.Enabled && timeout.Elapsed<TimeSpan.FromSeconds(10))await Task.Delay(25);
                        Check(list.Enabled && list.Items.Count==3,"Confirmed removal did not refresh the list");
                        Check(!Directory.Exists(lib.Folder(f.Id)) && File.Exists(zip) && inst.Current().Enabled.Count==2,"Inactive removal changed the source or installation");
                    } catch(Exception ex){error=ex;}
                    finally {window.Close();}
                };
                Application.Run(window);
                if(error!=null)throw new InvalidOperationException("Wardrobe window check failed.",error);
            }
            VerifyInstance(game,lib,second);VerifyInstance(game,lib,hu);
            inst.Play();var marker=Path.Combine(game,"launched.txt");
            Check(SpinWait.SpinUntil(()=>File.Exists(marker) && new FileInfo(marker).Length>0,TimeSpan.FromSeconds(15)) &&
                File.ReadAllText(marker)==game,"Game launch from its own directory failed");
            var running=new Installation(game,lib,()=>true);
            try { running.RemoveSkin(second.Id,id=>running.Apply("disable",id));throw new Exception("An active skin was removed while playing"); }
            catch(IOException) { Check(Directory.Exists(lib.Folder(second.Id)) && inst.Current().Enabled["Furina"]==second.Id,"Failed disable lost the active skin"); }
            running.RemoveSkin(light.Id,_=>throw new Exception("Tried to change game files for an inactive skin"));
            inst.RemoveSkin(second.Id,id=>inst.Apply("disable",id));
            Check(inst.Current().Enabled.Count==1 && !Directory.Exists(lib.Folder(second.Id)) && lib.List().Single().Id==hu.Id,"Incorrect active removal");
            VerifyInstance(game,lib,hu);
            inst.Apply("reset","-");Check(inst.Current().Enabled.Count==0 && !inst.Pending,"Reset failed");
            foreach(var costume in newProfiles)CheckNewCostume(costume,dir,game,lib,inst);
            foreach(var (rel,hash) in used) Check(Files.Hash(Path.Combine(data,rel))==hash,"Restore hash mismatch: "+rel);
            // Exercise the on-disk journal at the boundary between file commit and state commit.
            var stateRoot=Path.Combine(game,".skinswitch-native");
            var key=Guid.NewGuid().ToString("N");
            var plan=new Transaction(key,Installed.Empty(),[new(body.Slot.File,"interrupted",profile.Files[body.Slot.File])]);
            Files.Save(Path.Combine(stateRoot,"pending.json"),plan);
            try { inst.RemoveSkin(hu.Id,_=>throw new Exception("Unexpected disable"));throw new Exception("Removed during a pending transaction"); }
            catch(IOException) { Check(Directory.Exists(lib.Folder(hu.Id)),"Pending transaction lost its library entry"); }
            inst.Apply("recover","-");Check(!inst.Pending,"Recovery failed");
            Console.WriteLine("PASS · ZIP, folder, DDS, geometry, variants, both catalogs, launch, confirmed/cancelled removal, inactive and active removal, recovery and byte-exact restore.");
        } finally{
            foreach(var p in Directory.GetFiles(dir,"*",SearchOption.AllDirectories)){
                var flags=File.GetAttributes(p);if(flags.HasFlag(FileAttributes.ReadOnly))File.SetAttributes(p,flags&~FileAttributes.ReadOnly);
            }
            Directory.Delete(dir,true);
        }
    }
    internal static IEnumerable<Control> Descendants(Control parent)=>parent.Controls.Cast<Control>().SelectMany(c=>Descendants(c).Prepend(c));
    static void CheckGrouping(List<Choice> furina,List<Choice> hutao) {
        var model=furina.First(c=>c.Parts!=null);var color=furina.First(c=>c.Parts==null);var other=furina.First(c=>c.Parts==null && c.Slot!=color.Slot);
        var mixed=new ImportLooks("Bundle",[model with {Name=@"Bundle\Common\Body"},other with {Name=@"Bundle\Textures\face.dds"},
            color with {Name=@"Bundle\Red\Textures\cloth.dds"},color with {Name=@"Bundle\Blue\Textures\cloth.dds"},hutao[0]]);
        var initial=mixed.Current();Check(initial.Options.Count==2 && initial.Items.Count==3,"Missing shared files or character selector");
        var looks=initial.Options.Last();mixed.Select(looks.Key,1);var red=mixed.Current();
        Check(red.Items.Any(c=>c.Name.Contains(@"\Red\")) && red.Items.Contains(initial.Items.Single(c=>c.Parts!=null)) && red.Items.All(c=>c.Slot.Character=="Furina"),"Wrapper or shared-folder grouping failed");
        mixed.Select("character",1);Check(mixed.Current().Items.SequenceEqual(new[]{hutao[0]}),"Pack mixed two characters");
        var all=mixed.All().ToList();
        Check(all.Count==3 && all.Count(v=>v.Character=="Furina")==2 && mixed.Current().Character=="HuTao","Dependent menus or active selection changed");
        var nested=new ImportLooks("Nested",[color with {Name=@"A\color.dds"},color with {Name=@"B\one\color.dds"},color with {Name=@"B\two\color.dds"},
            other with {Name=@"X\other.dds"},other with {Name=@"Y\other.dds"}]);
        var paths=nested.All().Select(v=>string.Join("|",v.Items.Select(i=>i.Name).Order())).ToArray();
        Check(paths.Length==6 && paths.Distinct().Count()==6,"Lost or duplicated nested outfit combination");
        var flat=new ImportLooks("Outfit",[model,color with {Name="A-old.dds",Declared=false},color with {Name="Z-current.dds",Declared=true}]);
        var selection=flat.Current();Check(selection.Items.Count==2 && selection.Items.Any(c=>c.Name=="Z-current.dds"),"Flat alternatives selected a backup");
        var coordinated=new ImportLooks("Colors",new[]{color,other}.SelectMany(c=>new[]{"Dark","Light"}.Select(t=>c with {Name=c.Slot.Aliases[0]+"_"+t+".dds"})));
        var twoColors=coordinated.Current();Check(twoColors.Options.Count==1,"A single colorway required multiple component choices");
        coordinated.Select(twoColors.Options[0].Key,1);
        var sameColor=coordinated.Current().Items;
        Check(sameColor.Count==2 && sameColor.Select(c=>c.Name.Split('_')[^1]).Distinct().Count()==1,"Colorway mixed textures");
    }
    internal static void VerifyModel(WardrobeLibrary lib,Skin skin,Choice model,int expectedPlaceholders=0,bool scaledWeights=false) {
        var cab=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(lib.Folder(skin.Id),model.Slot.Name+".blk")));
        var objects=SerializedProbe.Objects(cab);
        int placeholderCount=0;
        foreach(var part in model.Parts) {
            var obj=objects.Single(o=>o.ID==part.Layout.ObjectId);
            var mesh=cab.AsSpan(obj.Offset,obj.Size).ToArray();
            var pos=part.Positions.Bytes(65536*40);var weight=part.Weights.Bytes(65536*32);var uv=part.Uvs.Bytes(65536*20);
            int count=pos.Length/40,ib=part.Layout.IndexField;
            int cursor=ib+4,sub=(BitConverter.ToInt32(mesh,0)+7)&~3;
            for(int n=0;n<part.Indices.Length;n++) {
                var (file,width)=part.Indices[n];var raw=file.Bytes(16*1024*1024);int descriptor=sub+4+n*48;
                Check(BitConverter.ToInt32(mesh,descriptor)==cursor-ib-4,"Incorrect submesh offset");
                int begin=cursor;
                int Index(int i)=>width==4?BitConverter.ToInt32(raw,i):BitConverter.ToUInt16(raw,i);
                for(int i=0;i<raw.Length;i+=width*3) {
                    if(expectedPlaceholders>0 && weight.AsSpan(Index(i)*32,16).SequenceEqual(new byte[16])) {
                        for(int k=1;k<=2;k++)Check(weight.AsSpan(Index(i+k*width)*32,16).SequenceEqual(new byte[16]),"Mixed placeholder");
                        placeholderCount++;continue;
                    }
                    for(int k=0;k<3;k++,cursor+=2)Check(BitConverter.ToUInt16(mesh,cursor)==Index(i+k*width),"Incorrect triangle");
                }
                Check(BitConverter.ToInt32(mesh,descriptor+4)==(cursor-begin)/2,"Incorrect material group length");
            }
            Check(BitConverter.ToInt32(mesh,ib)==cursor-ib-4,"Incorrect index data length");
            int bones=(cursor+3)&~3;Check(BitConverter.ToInt32(mesh,bones)==count,"Bone count differs");
            for(int i=0;i<weight.Length;i+=32) {
                var values=Enumerable.Range(0,4).Select(k=>BitConverter.ToSingle(weight,i+4*k)).ToArray();float sum=values.Sum();
                if(sum==0 && expectedPlaceholders>0) {
                    Check(BitConverter.ToSingle(mesh,bones+4+i)==1 && mesh.AsSpan(bones+8+i,28).SequenceEqual(new byte[28]),"Invalid unused vertex");continue;
                }
                Check(mesh.AsSpan(bones+4+i+16,16).SequenceEqual(weight.AsSpan(i+16,16)),"Bone indices changed");
                if(scaledWeights)Check(mesh.AsSpan(bones+4+i,16).SequenceEqual(weight.AsSpan(i,16)),"Authored size multiplier changed");
                else for(int k=0;k<4;k++)Check(Math.Abs(BitConverter.ToSingle(mesh,bones+4+i+4*k)-values[k]/sum)<0.00011f,"Bone influence differs");
            }
            int vh=bones+4+weight.Length,blob=vh+12+4*BitConverter.ToInt32(mesh,vh+8)+4;
            Check(BitConverter.ToInt32(mesh,vh+4)==count && mesh.AsSpan(blob,pos.Length).SequenceEqual(pos) &&
                mesh.AsSpan(blob+((pos.Length+15)&~15),uv.Length).SequenceEqual(uv),"Geometry or UV differs");
        }
        Check(placeholderCount==expectedPlaceholders,"Unexpected number of placeholder triangles");
    }
    static void CheckNewCostume(Costume costume,string scratch,string game,WardrobeLibrary library,Installation inst) {
        var component=costume.Components.FirstOrDefault(c=>c.Layout!=null && c.Materials.Any(m=>m.Slot!=null));
        bool named=component==null;
        if(named) {
            var shape=CharacterCatalog.Current.Bodies.Single(b=>b.Prefix==costume.Id);
            var diffuse=Profile.Current.Targets.Single(s=>s.Binding==null && s.Character==costume.Character && s.Aliases.Contains(costume.Id+"BodyDiffuse"));
            component=new("","10101010","20202020","30303030","40404040",shape.First.Select(x=>x.ToString()).ToArray(),shape.First,
                [new("Body","Diffuse","50505050",costume.Id+"BodyDiffuse",diffuse.Name)],shape.Slot,shape.Layout);
        }
        var material=component.Materials.First(m=>m.Slot!=null && m.Kind=="Diffuse");
        var slot=Profile.Current.Targets.Single(s=>s.Name==component.MeshSlot);
        var file=Path.Combine(game,"GenshinImpact_Data",slot.File);
        string pack=Path.Combine(scratch,"sample.blk");
        var bytes=new byte[slot.Length];using(var s=File.OpenRead(file)){s.Position=slot.Offset;s.ReadExactly(bytes);}File.WriteAllBytes(pack,bytes);
        var raw=BlbProbe.Extract(BlbProbe.Inspect(pack));var obj=SerializedProbe.Objects(raw).Single(x=>x.ID==component.Layout.ObjectId);
        var mesh=raw.AsSpan(obj.Offset,obj.Size).ToArray();
        int ib=component.Layout.IndexField,bones=(ib+7+BitConverter.ToInt32(mesh,ib))&~3;
        int n=BitConverter.ToInt32(mesh,bones);int start=bones+4+n*32+48;
        var pos=mesh.AsSpan(start,n*40).ToArray();
        bool upscaled=costume.Id=="Nahida";
        BitConverter.TryWriteBytes(pos.AsSpan(),BitConverter.ToSingle(pos)+0.001f);
        string zip=Path.Combine(scratch,costume.Id+".zip");
        using(var z=ZipFile.Open(zip,ZipArchiveMode.Create)){
            var ini=new System.Text.StringBuilder();
            void Entry(string name,byte[] value){using var s=z.CreateEntry(name).Open();s.Write(value);}
            void Resource(string key,string name, string format="")=>ini.AppendLine($"[Resource{key}]\nfilename={name}\n{format}");
            void Override(string key,string hash,string refs)=>ini.AppendLine($"[TextureOverride{key}]\nhash={hash}\n{refs}");
            string points=named?costume.Id+"Position.buf":"points.buf",skeleton=named?costume.Id+"Blend.buf":"skeleton.buf",channels=named?costume.Id+"Texcoord.buf":"channels.buf";
            var skinWeights=mesh.AsSpan(bones+4,n*32).ToArray();
            if(upscaled)for(int v=0;v<n;v++)for(int k=0;k<4;k++){
                int at=v*32+k*4;BitConverter.TryWriteBytes(skinWeights.AsSpan(at),BitConverter.ToSingle(skinWeights,at)*1.35f);
            }
            Entry(points,pos);Entry(skeleton,skinWeights);
            Entry(channels,mesh.AsSpan(start+((pos.Length+15)&~15),n*component.Layout.UvStride).ToArray());
            Resource("A",points);Resource("B",skeleton);Resource("C",channels);
            Override("A",component.Position,"vb0=ResourceA");Override("B",component.Blend,"vb1=ResourceB");Override("C",component.Texcoord,"vb1=ResourceC");
            int groups=(BitConverter.ToInt32(mesh,0)+7)&~3;
            for(int i=0;i<component.Groups.Length;i++){
                int d=groups+4+48*i,offset=BitConverter.ToInt32(mesh,d),length=BitConverter.ToInt32(mesh,d+4)*2;
                Entry($"tri-{i}.ib",mesh.AsSpan(ib+4+offset,length).ToArray());Resource("I"+i,$"tri-{i}.ib","format=DXGI_FORMAT_R16_UINT");
                Override("I"+i,component.Ib,$"match_first_index={component.First[i]}\nib=ResourceI{i}");
            }
            var textureSlot=Profile.Current.Targets.Single(s=>s.Name==material.Slot);
            var tex=new byte[textureSlot.Length];using(var s=File.OpenRead(Path.Combine(game,"GenshinImpact_Data",textureSlot.File))){s.Position=textureSlot.Offset;s.ReadExactly(tex);}
            File.WriteAllBytes(pack,tex);var texbundle=BlbProbe.Inspect(pack);var decoded=BlbProbe.Extract(texbundle);
            var textureObj=SerializedProbe.Objects(decoded).Single(x=>x.ClassID==28);int fields=textureObj.Offset+4+((BitConverter.ToInt32(decoded,textureObj.Offset)+3)&~3);
            int width=BitConverter.ToInt32(decoded,fields+8),height=BitConverter.ToInt32(decoded,fields+12);
            var dds=new byte[148+((width+3)/4)*((height+3)/4)*16];
            void Set(int at,int v)=>BitConverter.TryWriteBytes(dds.AsSpan(at),v);
            "DDS "u8.CopyTo(dds);"DX10"u8.CopyTo(dds.AsSpan(84));Set(4,124);Set(12,height);Set(16,width);Set(28,1);Set(128,99);Set(132,3);Set(140,1);
            decoded.AsSpan(texbundle.Nodes[1].Offset,dds.Length-148).CopyTo(dds.AsSpan(148));dds[160]^=1;
            string paint=named?costume.Id+"BodyDiffuse.dds":"paint.dds";
            Entry(paint,dds);Resource("Paint",paint);Override("Paint",material.Hash,"this=ResourcePaint");
            Entry("outfit.ini",System.Text.Encoding.UTF8.GetBytes(ini.ToString()));
        }
        using var source=new ImportSource(zip);
        Check(source.Recognized.Contains(costume.Id) && source.Choices.Count==2 && source.Choices.All(c=>c.Slot.Character==costume.Character),"Failed renamed resource recognition: "+costume.Id);
        var skin=library.Import(game,costume.Id,source.Choices,false).skin;
        VerifyModel(library,skin,source.Choices.Single(c=>c.Parts!=null),scaledWeights:upscaled);inst.Apply("enable",skin.Id);VerifyInstance(game,library,skin);
        inst.Apply("disable",skin.Id);Check(inst.Current().Enabled.Count==0,"Failed to disable "+costume.Id);
        Console.WriteLine("PASS "+(named?"native layout":"renamed ZIP")+", mesh + texture, enable/disable: "+costume.Id);
    }
    internal static void VerifyInstance(string game,WardrobeLibrary library,Skin skin){
        string data=Path.Combine(game,"GenshinImpact_Data");
        foreach(var (dir,persistent) in new[]{("StreamingAssets",false),("Persistent",true)}) {
            var index=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(data,dir,Profile.Index)));
            foreach(var entry in skin.Textures) {
                var slot=Profile.Current.Targets.Single(x=>x.Name==entry.Slot);
                int field=(persistent?slot.Persistent:slot.Streaming)[0];int position=BitConverter.ToInt32(index,field+4);
                Check(BitConverter.ToInt32(index,field+8)==entry.Extent,"Bad catalog length");
                var expected=File.ReadAllBytes(Path.Combine(library.Folder(skin.Id),slot.Name+".blk"));var content=new byte[expected.Length];
                using var pack=File.OpenRead(Path.Combine(data,slot.File));pack.Position=position;pack.ReadExactly(content);
                Check(content.AsSpan().SequenceEqual(expected),"Catalog points to incorrect texture");
            }
        }
    }
}
