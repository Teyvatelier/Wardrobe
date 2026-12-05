using SkinSwitchNative;

internal static class GalleryCheck {
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    // The Xiangling fixture has separate mesh spaces for the hair and facial layers.
    internal static void FaceAlignment(string game,string archive){
        var tmp=Directory.CreateTempSubdirectory("wardrobe-face-alignment-");
        try{
            using var source=new ImportSource(archive,gameRoot:game);
            var looks=new ImportLooks(source.Title,source.Choices);
            var library=new WardrobeLibrary(tmp.FullName);
            var materials=new PreviewMaterials();
            int count=0;
            foreach(var look in looks.All()){
                Check(look.Error==null,look.Error);
                var (skin,_)=library.Import(game,look.Title,look.Items,true,source.Report(look.Items));
                var scene=PreviewScene.Load(library,skin,game,default,materials);
                Check(!scene.MissingFacePart,"Missing facial layer.");
                var hair=scene.Parts.First(p=>p.Name=="Body");
                var head=hair.Indices.Select(i=>hair.Vertices[i].Position).ToArray();
                foreach(string name in new[]{"Face","Face_Eye","Brow"}){
                    var layer=scene.Parts.Single(p=>p.Name==name);
                    var points=layer.Indices.Select(i=>layer.Vertices[i].Position).ToArray();
                    var center=(points.Aggregate(System.Numerics.Vector3.Min)+points.Aggregate(System.Numerics.Vector3.Max))/2;
                    Check(center.Y>head.Min(p=>p.Y) && center.Y<head.Max(p=>p.Y) &&
                        center.X>head.Min(p=>p.X) && center.X<head.Max(p=>p.X),name+" is outside the hair in "+look.Title);
                }
                count++;
                Directory.Delete(library.Folder(skin.Id),true);
            }
            Check(count==18,"Expected all 18 Xiangling presets.");
            Console.WriteLine($"PASS facial layers align with the rendered head in all {count} presets.");
        }finally{tmp.Delete(true);}
    }
    internal static void FacialPreview(string game,string archive){
        var tmp=Directory.CreateTempSubdirectory("wardrobe-face-check-");
        try{
            using var source=new ImportSource(archive);
            var looks=new ImportLooks(source.Title,source.Choices);
            var library=new WardrobeLibrary(tmp.FullName);
            foreach(var look in looks.All()){
                Check(look.Error==null,look.Error);
                var (skin,_)=library.Import(game,look.Title,look.Items,true,source.Report(look.Items));
                var scene=PreviewScene.Load(library,library.Get(skin.Id),game,default);
                Check(!scene.MissingFacePart,"Facial resources missing from the saved outfit preview");
                var pupil=scene.Parts.Single(p=>p.Name=="Pupil");
                Check(pupil.Texture!=null,"Missing pupil diffuse material");
                using var full=OutfitRenderer.Render(scene,560,650,0,true,default);
                scene.Parts.Remove(pupil);
                using var without=OutfitRenderer.Render(scene,560,650,0,true,default);
                int left=0,right=0;
                for(int y=0;y<full.Height;y++)for(int x=0;x<full.Width;x++)
                    if(full.GetPixel(x,y)!=without.GetPixel(x,y)){if(x<full.Width/2)left++;else right++;}
                Check(left>4 && right>4,"Both textured pupils must be visible through the facial mesh");
                Console.WriteLine($"PASS {skin.Title}: visible pupil pixels, left {left}, right {right}.");
            }
            int[] mixed=[0,1,2,3,4,5,0,1,4];
            Check(FacePreview.VisibleTriangles(mixed,[false,false,false,true,true,true])==mixed,
                "Mixed UV layers must retain their original triangles");
        }finally{tmp.Delete(true);}
    }
    internal static void LibraryWindow(string game,string existing,string screenshot){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        var temp=Directory.CreateTempSubdirectory("wardrobe-ux-");
        try{
            var library=new WardrobeLibrary(temp.CreateSubdirectory("Library").FullName);
            using(var first=new WardrobeWindow(library,temp.FullName)){
                first.Show();Application.DoEvents();
                var controls=WardrobeCheck.Descendants(first).ToArray();
                Check(!controls.OfType<Button>().Single(b=>b.Text=="Запустити гру").Enabled,"Launch available without a game");
                Check(controls.OfType<Button>().Any(b=>b.Visible && b.Text=="Вибрати папку гри…"),"Missing setup action");
                first.Close();
            }
            File.WriteAllText(Path.Combine(library.Root,"game.json"),"invalid json");
            using(var repaired=new WardrobeWindow(library)){
                repaired.Show();Application.DoEvents();
                Check(WardrobeCheck.Descendants(repaired).OfType<Button>().Any(b=>b.Visible && b.Text=="Вибрати папку гри…"),"Damaged settings silently selected a game");
                repaired.Close();
            }
            var state=temp.CreateSubdirectory(".skinswitch-native");
            File.WriteAllBytes(Path.Combine(temp.FullName,"GenshinImpact.exe"),[]);
            Files.Save(Path.Combine(state.FullName,"pending.json"),new Transaction(Guid.NewGuid().ToString("N"),Installed.Empty(),[]));
            using(var blocked=new WardrobeWindow(library,temp.FullName)){
                blocked.Show();Application.DoEvents();
                var controls=WardrobeCheck.Descendants(blocked).OfType<Button>().ToArray();
                Check(!controls.Single(b=>b.Text=="Імпортувати костюм ▾").Enabled && !controls.Single(b=>b.Text=="Запустити гру").Enabled,"Pending change permits import or launch");
                Check(controls.Any(b=>b.Visible && b.Enabled && b.Text=="Відновити"),"No recovery action with empty library");
                blocked.Close();
            }
            var drop=new DataObject();
            string candidate=Path.Combine(temp.FullName,"costume.ZIP");File.WriteAllBytes(candidate,[]);
            drop.SetData(DataFormats.FileDrop,new[]{candidate});Check(WardrobeWindow.DroppedSource(drop)==candidate,"Valid archive drop rejected");
            drop.SetData(DataFormats.FileDrop,new[]{temp.FullName});Check(WardrobeWindow.DroppedSource(drop)==temp.FullName,"Folder drop rejected");
            drop.SetData(DataFormats.FileDrop,new[]{Path.Combine(temp.FullName,"GenshinImpact.exe")});Check(WardrobeWindow.DroppedSource(drop)==null,"Accepted an executable drop");
            drop.SetData(DataFormats.FileDrop,new[]{candidate,candidate});Check(WardrobeWindow.DroppedSource(drop)==null,"Multi-file drop partially accepted");
            using(var slots=new SlotPicker()){
                slots.Show();var controls=WardrobeCheck.Descendants(slots).ToArray();var ok=(Button)slots.AcceptButton;
                Check(!ok.Enabled && slots.Chosen==null,"An unknown DDS was assigned a default texture");
                controls.OfType<ComboBox>().Single(b=>b.AccessibleName=="Персонаж").SelectedIndex=0;
                var parts=controls.OfType<ComboBox>().Single(b=>b.AccessibleName=="Частина костюма");
                Check(parts.Enabled && !ok.Enabled,"Selecting a character accepted an unspecified texture");
                parts.SelectedIndex=0;Check(ok.Enabled && slots.Chosen!=null,"A chosen texture cannot be imported");
                slots.Close();
            }
            using(var compatibility=new SupportedCharacters()){
                compatibility.Size=compatibility.MinimumSize;compatibility.Show();Application.DoEvents();
                var controls=WardrobeCheck.Descendants(compatibility).ToArray();
                var list=controls.OfType<ListBox>().Single();
                var all=list.Items.Cast<string>().ToArray();
                Check(all.Length>1 && all.SequenceEqual(all.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)),"Character list is empty, duplicated or unsorted");
                Check(all.Contains("Paimon") && all.Contains("Manekin") && all.Contains("Kamisato Ayaka") &&
                    !all.Any(n=>n.Contains("Costume") || n is "Xilonen Skates" or "Ayaka Springbloom" or "Jean CN"),"An outfit appeared as a character or a supported character is missing");
                var query=controls.OfType<TextBox>().Single();
                foreach(var (term,name) in new[]{("huTAO","Hu Tao"),("Jean","Jean"),("Xilonen","Xilonen"),("Traveler","Traveler"),("MomokaCostumeErrantry","Kirara")}){
                    query.Text=term;Check(list.Items.Cast<string>().SequenceEqual([name]),"Unexpected result for "+term);
                }
                query.Text="unknown character";Check(list.Items.Count==0 && controls.OfType<Label>().Any(l=>l.Visible && l.Text=="Персонажів не знайдено"),"No feedback for an unknown name");
                controls.OfType<Button>().Single(b=>b.AccessibleName=="Очистити пошук").PerformClick();
                Check(list.Items.Count==all.Length,"Clearing search failed to restore the roster");
                Check(query.RectangleToScreen(query.ClientRectangle).Bottom<=list.RectangleToScreen(list.ClientRectangle).Top,"Compatibility search overlaps the results");
                Console.WriteLine($"PASS searchable list of {all.Length} supported characters.");
                compatibility.Close();
            }
            var source=new WardrobeLibrary(existing);
            using(var playing=new WardrobeWindow(library,game,gameIsRunning:()=>true)){
                playing.Show();Application.DoEvents();var buttons=WardrobeCheck.Descendants(playing).OfType<Button>().ToArray();
                Check(!buttons.Single(b=>b.Text=="Гру запущено").Enabled && buttons.Single(b=>b.Text=="Імпортувати костюм ▾").Enabled,"Game activity blocks browsing or permits second launch");
                playing.Close();
            }
            foreach(string file in Directory.EnumerateFiles(Path.Combine(existing,"Outfits"),"outfit.json",SearchOption.AllDirectories).Order().Take(8)){
                var card=Files.Read<OutfitCard>(file);var dest=Directory.CreateDirectory(Path.Combine(library.Root,"Outfits",card.Id));
                File.Copy(file,Path.Combine(dest.FullName,"outfit.json"));
                var snapshot=Directory.CreateDirectory(library.Folder(card.Current));
                foreach(var part in Directory.GetFiles(source.Folder(card.Current)))File.Copy(part,Path.Combine(snapshot.FullName,Path.GetFileName(part)));
            }
            var members=library.List();var characters=members.Select(s=>s.Character).ToHashSet();
            string previewGame=temp.CreateSubdirectory("GalleryGame").FullName;
            File.WriteAllBytes(Path.Combine(previewGame,"GenshinImpact.exe"),[]);File.Copy(Path.Combine(game,"config.ini"),Path.Combine(previewGame,"config.ini"));
            var modelSlots=Profile.Current.Targets.Where(s=>characters.Contains(s.Character)).ToArray();
            foreach(string rel in modelSlots.Select(s=>s.File).Concat(modelSlots.Where(s=>s.Binding!=null).Select(s=>Profile.Current.Template(s.Binding.Template).File)).Distinct()){
                string backup=Path.Combine(game,".skinswitch-native","original",rel),dst=Path.Combine(previewGame,"GenshinImpact_Data",rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));File.Copy(File.Exists(backup)?backup:Path.Combine(game,"GenshinImpact_Data",rel),dst);File.SetAttributes(dst,FileAttributes.Normal);
            }
            var wearing=members.GroupBy(s=>s.Character).OrderBy(g=>Files.Label(g.Key)).First(g=>g.Count()>=2).Last();
            Files.Save(Path.Combine(library.Folder(wearing.Id),"skin.json"),wearing with {ImportNotes=["Перший рядок","Другий рядок"]});
            var active=Installed.Empty();active.Enabled[wearing.Character]=wearing.Id;
            string stateDir=Directory.CreateDirectory(Path.Combine(previewGame,".skinswitch-native")).FullName;Files.Save(Path.Combine(stateDir,"active.json"),active);
            string removalQuestion=null;bool allowRemoval=false;int confirmations=0;
            using var main=new WardrobeWindow(library,previewGame,question=>{removalQuestion=question;confirmations++;return allowRemoval;},()=>false);Exception error=null;
            main.Shown+=async (_,_)=>{
                try{
                    var controls=WardrobeCheck.Descendants(main).ToArray();
                    var list=controls.OfType<ListView>().Single();
                    var search=controls.OfType<TextBox>().Single();
                    int count=list.Items.Count;Check(count>1,"Expected a populated library");
                    var notice=controls.OfType<Label>().Single(c=>c.AccessibleRole==AccessibleRole.StatusBar);
                    Check(notice.Visible,"New message did not appear");
                    var menu=controls.OfType<Button>().Single(b=>b.Text=="Імпортувати костюм ▾");
                    menu.PerformClick();Check(menu.ContextMenuStrip.Visible && menu.ContextMenuStrip.Items.Count==3,"Import sources are unavailable");menu.ContextMenuStrip.Close();
                    Check(list.Groups.Count==characters.Count && list.Groups.Cast<ListViewGroup>().All(g=>g.Header==Files.Label(g.Name) && g.Items.Cast<ListViewItem>().All(i=>((Skin)i.Tag).Character==g.Name)),"Character groups mixed costumes");
                    var group=list.Groups[wearing.Character];var worn=group.Items[0];var selected=group.Items[1];
                    void CheckGrid(){
                        Check(selected.Bounds.Top==worn.Bounds.Top && selected.Bounds.Left>=worn.Bounds.Right &&
                            selected.Bounds.Right<=list.ClientSize.Width,"Expected two complete cards side by side. "+worn.Bounds+" "+selected.Bounds+" in "+list.ClientSize);
                    }
                    CheckGrid();
                    Check(((Skin)worn.Tag).Id==wearing.Id && worn.SubItems[2].Text=="Увімкнено","Active costume missing at top of its group");
                    selected.Selected=true;selected.EnsureVisible();list.Focus();
                    await main.PreviewsReady();
                    Check(controls.OfType<Button>().Single(b=>b.Text=="На повний зріст").Enabled,"Model preview unavailable");
                    Check(list.Items.Cast<ListViewItem>().All(i=>i.ImageIndex>0),"Gallery thumbnails unavailable");
                    bool ContainsColor(ListViewItem row,Color expected){
                        using var image=new Bitmap(list.Width,list.Height);list.DrawToBitmap(image,list.ClientRectangle);
                        var bounds=Rectangle.Intersect(row.Bounds,list.ClientRectangle);
                        for(int y=bounds.Top;y<bounds.Bottom;y++)for(int x=bounds.Left;x<bounds.Right;x++)
                            if(image.GetPixel(x,y).ToArgb()==expected.ToArgb())return true;
                        return false;
                    }
                    bool badge=ContainsColor(worn,Color.FromArgb(34,95,72)),highlight=ContainsColor(selected,Color.FromArgb(252,244,225));
                    if(!badge || !highlight)Capture(screenshot);
                    Check(badge && highlight,$"Active badge {badge} or browsing highlight {highlight} missing. {worn.Bounds}, {selected.Bounds}, {list.ClientSize}.");
                    worn.Selected=true;Check(ContainsColor(worn,Color.FromArgb(34,95,72)) && ContainsColor(worn,Color.FromArgb(162,115,44)),"Selecting worn costume lost a state");
                    bool reportOpened=false,readable=false;
                    main.BeginInvoke(()=>{
                        var dialog=main.OwnedForms.Single();
                        var text=WardrobeCheck.Descendants(dialog).OfType<TextBox>().Single();
                        reportOpened=text.SelectionLength==0;text.Focus();
                        readable=text.SelectionLength==0;text.Select(0,6);readable&=text.SelectedText=="Перший";
                        dialog.Close();
                    });
                    controls.OfType<Button>().Single(b=>b.Text=="Звіт імпорту").PerformClick();
                    Check(reportOpened && readable,"Opening or focusing the saved report selected its text, or copying was disabled");
                    selected.Selected=true;await main.PreviewsReady();
                    void Capture(string path){using var image=new Bitmap(main.Width,main.Height);main.DrawToBitmap(image,new Rectangle(Point.Empty,main.Size));image.Save(path);}
                    var preview=controls.OfType<OutfitStage>().Single();
                    Button Action(string caption)=>controls.OfType<Button>().Single(b=>b.Visible && b.Text==caption);
                    async Task CheckSelectionLayout(){
                        var mode=Action("Вибрати кілька");
                        list.Items[list.Items.Count-1].EnsureVisible();mode.Focus();
                        Rectangle Screen(Control control)=>control.RectangleToScreen(control.ClientRectangle);
                        void CheckShelfAction(Button button){
                            Check(button.Parent.Parent==list.Parent && Screen(button).Top>=Screen(list).Bottom &&
                                Screen(list.Parent).Contains(Screen(button)) && button.Parent.ClientRectangle.Contains(button.Bounds),
                                "Costume action outside the shelf: "+button.Text);
                        }
                        Rectangle[] Positions()=>[Screen(list),Screen(preview),Screen(search),Screen(mode),list.Items[0].Bounds];
                        var before=Positions();
                        CheckShelfAction(controls.OfType<Button>().Single(b=>b.Visible && b.Text is "Увімкнути" or "Вимкнути"));
                        mode.PerformClick();await Task.Yield();
                        var during=Positions();
                        Check(during.SequenceEqual(before),$"Layout changed entering multi-selection at {main.Size}. Before {string.Join(" | ",before)}. During {string.Join(" | ",during)}.");
                        CheckShelfAction(Action("До обраного"));CheckShelfAction(Action("Видалити…"));
                        Action("Готово").PerformClick();await Task.Yield();
                        Check(Positions().SequenceEqual(before),"Leaving multi-selection moved gallery content at "+main.Size);
                        selected.EnsureVisible();
                    }
                    await CheckSelectionLayout();Capture(screenshot);
                    main.Size=main.MinimumSize;await Task.Yield();CheckGrid();await CheckSelectionLayout();Capture(Path.ChangeExtension(screenshot,"small.png"));
                    worn.Selected=true;await CheckSelectionLayout();
                    foreach(var b in controls.OfType<Button>().Where(b=>b.Visible))
                        Check(b.Parent.ClientRectangle.Contains(b.Bounds),"Clipped button at minimum size: "+b.Text);
                    selected.Selected=true;
                    var picker=controls.OfType<ComboBox>().Single();picker.SelectedIndex=picker.FindStringExact(group.Header);
                    search.Text="no such costume";Check(list.Items.Count==0 && list.Groups.Count==0,"Unmatched query listed items");
                    var clear=controls.OfType<Button>().Single(b=>b.AccessibleName=="Очистити пошук");clear.PerformClick();
                    Check(!clear.Visible && search.Focused && list.Groups.Count==1 && picker.SelectedIndex>0,"Clearing text reset other filters or lost focus");
                    search.Text="no such costume";
                    var empty=controls.OfType<Button>().Single(b=>b.Visible && b.Text=="Скинути фільтри").Parent;
                    Check(empty.Controls.Cast<Control>().Count(c=>c.Visible)==2,"Empty result has redundant copy");
                    controls.OfType<Button>().Single(b=>b.Visible && b.Text=="Скинути фільтри").PerformClick();
                    Check(search.Text.Length==0 && list.Items.Count==count && list.SelectedItems.Count==1 && ((Skin)list.SelectedItems[0].Tag).Id==((Skin)selected.Tag).Id,"Reset failed to restore the selected costume");
                    await main.PreviewsReady();
                    var starred=controls.OfType<CheckBox>().Single(b=>b.Text=="Обране");
                    var favoriteButton=controls.OfType<Button>().Single(b=>b.AccessibleName=="Додати до обраного");
                    var outfitShelf=new OutfitShelf(library);
                    var victims=list.Items.Cast<ListViewItem>().Select(r=>(Skin)r.Tag).Where(s=>s.Id!=wearing.Id).Take(2).ToArray();
                    string[] keys=victims.Select(OutfitShelf.CardKey).ToArray();
                    ListViewItem Row(Skin skin)=>list.Items.Cast<ListViewItem>().Single(r=>((Skin)r.Tag).Id==skin.Id);
                    void Mark(Skin skin){
                        var row=Row(skin);row.Selected=true;row.EnsureVisible();
                        var point=new Point(row.Bounds.Left+9,row.Bounds.Top+9);
                        typeof(Control).GetMethod("OnMouseDown",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                            .Invoke(list,[new MouseEventArgs(MouseButtons.Left,1,point.X,point.Y,0)]);
                    }
                    Row(victims[0]).Selected=true;favoriteButton.PerformClick();starred.Checked=true;
                    Check(list.Items.Count==1 && outfitShelf.Favorites().SetEquals(keys.Take(1)),"Single favorite did not persist or filter");
                    Check(OutfitShelf.CardKey(victims[0] with {Id=Guid.NewGuid().ToString("N")})==keys[0],"Favorite tied to compiled snapshot");
                    favoriteButton.PerformClick();Check(list.Items.Count==0 && outfitShelf.Favorites().Count==0,"Removing last filtered favorite failed");
                    starred.Checked=false;Action("Вибрати кілька").PerformClick();Mark(victims[0]);Mark(victims[1]);
                    Check(controls.OfType<Label>().Any(l=>l.Text=="Вибрано — 2"),"Plain clicks failed to accumulate");
                    Mark(victims[0]);Mark(victims[0]);Action("До обраного").PerformClick();
                    Check(outfitShelf.Favorites().SetEquals(keys),"Batch favorite did not persist");
                    starred.Checked=true;Check(list.Items.Count==2,"Favorites filter lost a card");
                    Action("Вибрати кілька").PerformClick();Mark(victims[0]);Mark(victims[1]);
                    Action("Прибрати з обраного").PerformClick();
                    Check(list.Items.Count==0 && outfitShelf.Favorites().Count==0,"Batch unfavorite failed");
                    starred.Checked=false;Action("Вибрати кілька").PerformClick();Mark(victims[0]);Mark(victims[1]);
                    Action("До обраного").PerformClick();Action("Вибрати кілька").PerformClick();Mark(victims[0]);Mark(victims[1]);
                    var delete=(WardrobeButton)Action("Видалити…");delete.PerformClick();
                    Check(confirmations==1 && victims.All(s=>removalQuestion.Contains(s.Title)) && library.List().Count==count,"Unsafe batch confirmation");
                    Capture(Path.ChangeExtension(screenshot,"selection.png"));
                    allowRemoval=true;delete.PerformClick();Check(delete.Loading && !delete.Enabled,"Busy action has no loader");
                    using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)))while(delete.Loading)await Task.Delay(25,timeout.Token);
                    Check(confirmations==2 && list.Items.Count==count-2 && !outfitShelf.Favorites().Overlaps(keys) &&
                        victims.All(s=>!Directory.Exists(library.Folder(s.Id))) && Row(wearing)!=null,"Batch deletion affected incorrect cards");
                    Check(notice.Visible,"Missing completion notice");
                    var stage=controls.OfType<OutfitStage>().Single();var stageBounds=stage.Bounds;var listBounds=list.Bounds;
                    var deadline=Environment.TickCount64+11000;
                    while(notice.Visible && Environment.TickCount64<deadline)await Task.Delay(100);
                    Check(!notice.Visible,"Completed notice never disappeared");
                    Check(list.Bounds==listBounds && stage.Bounds==stageBounds,"Dismissing the notice moved gallery content");
                }catch(Exception ex){error=ex;}finally{main.Close();}
            };
            Application.Run(main);if(error!=null)throw error;
            Console.WriteLine("PASS setup, file drops, grouped previews, minimum window, persistent favorites, stable multi-selection layout and scroll position, batch delete and cancel, action loader and stable notice area.");
        }finally{temp.Delete(true);}
    }
    internal static void Run(string game,string existing,string screenshot) {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        var root=Directory.CreateTempSubdirectory("wardrobe-gallery-").FullName;
        try{
            var from=new WardrobeLibrary(existing);var shelf=new WardrobeLibrary(root);
            var saved=from.List();
            foreach(var skin in saved){
                string dst=shelf.Folder(skin.Id);Directory.CreateDirectory(dst);
                foreach(string file in Directory.GetFiles(from.Folder(skin.Id)))
                    if(Path.GetExtension(file) is ".json" or ".blk")File.Copy(file,Path.Combine(dst,Path.GetFileName(file)));
            }
            var first=saved.First(s=>s.Character=="Furina");
            var testSkin=saved.First(s=>s.Character=="HuTao" && s.Title=="1.Normal");
            // A texture-only entry must use the complete stock mesh and companion surfaces.
            var surface=testSkin.Textures.First(t=>t.Slot.EndsWith("Body_Diffuse"));
            var recolor=testSkin with {Id=Guid.NewGuid().ToString("N"),Title="Texture only",Textures=[surface]};
            Directory.CreateDirectory(shelf.Folder(recolor.Id));
            File.Copy(Path.Combine(shelf.Folder(testSkin.Id),surface.Slot+".blk"),Path.Combine(shelf.Folder(recolor.Id),surface.Slot+".blk"));
            Files.Save(Path.Combine(shelf.Folder(recolor.Id),"skin.json"),recolor);
            Check(PreviewScene.Load(shelf,recolor,game,default).Parts.Count>=3,"Missing stock mesh for recolor");
            Check(PreviewScene.Load(shelf,recolor,Path.Combine(root,"Offline"),default).Atlas!=null,"Missing texture fallback when stock model is unavailable");
            string Thumbnail(Skin s)=>Path.Combine(shelf.Folder(s.Id),OutfitRenderer.ThumbnailFile);
            var cached=saved.Last();
            string existingPng=Path.Combine(from.Folder(cached.Id),OutfitRenderer.ThumbnailFile);
            if(File.Exists(existingPng))File.Copy(existingPng,Thumbnail(cached));
            else{
                using var image=OutfitRenderer.Render(PreviewScene.Load(shelf,cached,game,default),224,256,0,false,default);
                using var thumb=OutfitRenderer.Thumbnail(image,new Size(70,86));
                thumb.Save(Thumbnail(cached),System.Drawing.Imaging.ImageFormat.Png);
            }
            var stamp=File.GetLastWriteTimeUtc(Thumbnail(cached));
            File.WriteAllBytes(Thumbnail(testSkin),[1,2,3]);
            using var window=new WardrobeWindow(shelf,game);
            Exception failure=null;
            window.Shown+=async (_,_)=>{
                try {
                    var controls=WardrobeCheck.Descendants(window).ToList();
                    var rows=controls.OfType<ListView>().Single();
                    var search=controls.OfType<TextBox>().Single();
                    var picker=controls.OfType<ComboBox>().Single();
                    var stage=controls.OfType<OutfitStage>().Single();
                    var turn=controls.OfType<Button>().Single(b=>b.Text=="На повний зріст");
                    async Task WaitForTile(ListViewItem row){
                        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(1));
                        while(row.ImageIndex==0)await Task.Delay(10,timeout.Token);
                    }
                    var items=rows.Items.Cast<ListViewItem>().ToArray();
                    await WaitForTile(items.Single(r=>((Skin)r.Tag).Id==cached.Id));
                    Check(items.Count(r=>r.ImageIndex>0)<items.Length,"A saved portrait waited behind every missing one");
                    var last=items.Last(r=>r.ImageIndex==0);
                    last.EnsureVisible();
                    var offscreen=items.Where(r=>r.ImageIndex==0 && !r.Bounds.IntersectsWith(rows.ClientRectangle)).ToArray();
                    await WaitForTile(last);
                    if(offscreen.Length>1)Check(offscreen.Any(r=>r.ImageIndex==0),"Scrolling did not prioritize the new viewport");
                    search.Text="1.Normal";await window.PreviewsReady();
                    Check(rows.Items.Count==1 && rows.Items[0].ImageIndex>0,"Filter lost a pending portrait");
                    search.Clear();await window.PreviewsReady();
                    Check(File.GetLastWriteTimeUtc(Thumbnail(cached))==stamp,"Saved thumbnail was unnecessarily rewritten");
                    using(var repaired=new Bitmap(Thumbnail(testSkin)))Check(repaired.Size==new Size(70,86),"Corrupt thumbnail was not repaired");
                    Check(rows.Items.Count==saved.Count+1 && rows.Items.Cast<ListViewItem>().All(i=>i.ImageIndex>0),"Missing thumbnails");
                    var other=saved.First(s=>s.Character==testSkin.Character && s.Title.Contains("NoHat"));
                    Check(Files.Hash(Path.Combine(shelf.Folder(testSkin.Id),OutfitRenderer.ThumbnailFile))!=Files.Hash(Path.Combine(shelf.Folder(other.Id),OutfitRenderer.ThumbnailFile)),"Two different outfit silhouettes have the same thumbnail");
                    Check(rows.Items.Cast<ListViewItem>().Count(i=>((Skin)i.Tag).Title is "4.UnderwearOnly" or "8.UnderwearOnly")==2,"A skin with a matching thumbnail disappeared");
                    var active=controls.OfType<CheckBox>().Single(b=>b.Text=="Увімкнені");active.Checked=true;
                    Check(rows.Items.Cast<ListViewItem>().All(i=>i.SubItems[2].Text=="Увімкнено"),"Active filter leaked");
                    active.Checked=false;
                    search.Text="no such outfit";Check(rows.Items.Count==0,"Empty query not respected");
                    search.Text="";picker.SelectedIndex=picker.FindStringExact(Files.Label("HuTao"));
                    Check(rows.Items.Count>0 && rows.Items.Cast<ListViewItem>().All(i=>((Skin)i.Tag).Character=="HuTao"),"Character filter leaked");
                    search.Text="1.Normal";Check(rows.Items.Count==1 && ((Skin)rows.SelectedItems[0].Tag).Id==testSkin.Id,"Wrong preview after filtering");
                    await window.PreviewsReady();Check(turn.Enabled,"Model controls unavailable");
                    string Pixels(){using var bmp=new Bitmap(stage.Width,stage.Height);stage.DrawToBitmap(bmp,stage.ClientRectangle);using var png=new MemoryStream();bmp.Save(png,System.Drawing.Imaging.ImageFormat.Png);return Files.Hash(png.ToArray());}
                    string front=Pixels();stage.RestoreCamera(stage.Camera.Orbit(80,25));await window.PreviewsReady();Check(Pixels()!=front,"Rotation did not change the portrait");
                    turn.PerformClick();await window.PreviewsReady();Check(stage.Camera==PreviewCamera.Front && Pixels()==front,"Home failed to restore framing");
                    search.Clear();picker.SelectedIndex=0;rows.Items.Cast<ListViewItem>().Single(i=>((Skin)i.Tag).Id==first.Id).Selected=true;
                    await window.PreviewsReady();Check(turn.Enabled,"Final selected model unavailable");
                    using var shot=new Bitmap(window.Width,window.Height);
                    window.DrawToBitmap(shot,new Rectangle(Point.Empty,window.Size));shot.Save(screenshot,System.Drawing.Imaging.ImageFormat.Png);
                    Console.WriteLine($"PASS {rows.Items.Count} gallery tiles, stock model for a recolor, scroll and filter priority, cache reuse and repair, selection, rotation and zoom.");
                } catch(Exception ex){failure=ex;}
                finally{window.Close();}
            };
            Application.Run(window);if(failure!=null)throw new InvalidOperationException("Gallery failed",failure);
        }finally {Directory.Delete(root,true);}
    }
}
