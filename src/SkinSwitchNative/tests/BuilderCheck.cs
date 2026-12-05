using SkinSwitchNative;

internal static class BuilderCheck {
    static void Check(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
    internal static void Packages(string game,string dir){
        int packages=0,variants=0,previews=0;
        foreach(string file in Directory.EnumerateFiles(dir,"*",new EnumerationOptions{RecurseSubdirectories=true,MaxRecursionDepth=1})
            .Where(SkinArchive.Supported).Order()){
            var temp=Directory.CreateTempSubdirectory("wardrobe-builder-check-");
            try{
                var lib=new WardrobeLibrary(temp.FullName);
                var work=temp.CreateSubdirectory("review");var shelf=new OutfitShelf(lib);
                var package=OutfitPackage.Capture(file,work.FullName);
                using var input=new ImportSource(package.Path);
                var preferred=input.Ambiguous.Order().FirstOrDefault();if(preferred!=null)input.Resolve(preferred);
                Check(input.Choices.Count>0,file+" — "+input.Unavailable());
                foreach(string character in input.Choices.Select(c=>c.Slot.Character).Distinct()){
                    var builder=new BuilderSession(package,character,preferred,null,null,null,game,new(work.FullName));
                    using(builder){
                        var selector=builder.Selector(input);var initial=selector.Current();
                        var recipe=LookRecipe.From(initial,initial.Items);
                        var view=builder.Prepare(recipe,default);using(view.Picture){Check(view.Picture!=null,file+" — "+view.Caption);previews++;}
                        var id=package.Key(character,preferred,null);var install=new Installation(temp.FullName,lib,()=>false);
                        var committed=shelf.Save(null,id,package,preferred,null,"Test outfit",[new("Original",recipe)],recipe,builder.Scratch,builder.Prepared,install,_=>throw new Exception("Import enabled skin"));
                        var member=lib.Get(committed.Current);
                        var card=shelf.Read(id);
                        Check(card.Current==member.Id && card.Saved.Single().Recipe.Same(recipe),"Lost current recipe");
                        using(var again=new ImportSource(shelf.Open(card).Path)){
                            if(preferred!=null)again.Resolve(preferred);
                            var reopened=new ImportLooks(card.PackageTitle,again.Choices.Where(c=>c.Slot.Character==character));
                            foreach(var axis in initial.Options){
                                selector.Restore(recipe.Options);
                                selector.Select(axis.Key,(axis.Index+1)%axis.Labels.Length);
                                var changed=selector.Current();if(changed.Error!=null)continue;
                                var expected=LookRecipe.From(changed,changed.Items);var restored=expected.Resolve(reopened);
                                Check(expected.Same(LookRecipe.From(restored,restored.Items)) &&
                                    changed.Items.Select(c=>c.Slot.Name+"|"+c.Name).SequenceEqual(restored.Items.Select(c=>c.Slot.Name+"|"+c.Name)),"Control failed to round-trip: "+axis.Caption);
                                variants++;
                            }
                        }
                        shelf.Remove(member,install,_=>throw new Exception("Inactive"));
                    }
                }
                packages++;Console.WriteLine("PASS "+Path.GetFileName(file));
            }finally{temp.Delete(true);}
        }
        Console.WriteLine($"Packages {packages}, reopened controls {variants}, rendered previews {previews}.");
    }

    internal static void Window(string stock,string source,string screenshot=null){
        var temp=Directory.CreateTempSubdirectory("wardrobe-builder-ui-");
        var cardsScreenshot=screenshot==null?null:Path.ChangeExtension(screenshot,"saved.png");
        try{
            var raw=temp.CreateSubdirectory("loose");
            string dds=Path.Combine(raw.FullName,"test.dds");File.WriteAllBytes(dds,[1,2,3,4]);
            var loose=OutfitPackage.Capture(dds,temp.CreateSubdirectory("single").FullName);
            File.WriteAllText(Path.Combine(raw.FullName,"readme.txt"),"extra file");
            var directory=OutfitPackage.Capture(raw.FullName,temp.CreateSubdirectory("directory").FullName);
            Check(loose.Digest==directory.Digest,"A loose DDS and its directory should keep the same resource path and bytes");
            string game=temp.CreateSubdirectory("Game").FullName;
            File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            string renamed=Path.Combine(temp.FullName,"unfamiliar-package"+Path.GetExtension(source));File.Copy(source,renamed);
            bool hasVariants;
            using(var input=new ImportSource(source)){
                var choices=input.Choices.Take(2).ToList();
                using(var report=new OutfitPartsDialog(choices,choices,["missing.dds"],[],"Перевірка звіту")){
                    report.Show();var tabs=WardrobeCheck.Descendants(report).OfType<TabControl>().Single();
                    Check(tabs.SelectedTab.Text=="Звіт імпорту" && report.AcceptButton==report.CancelButton,"Warning opened the parts editor");
                    var body=WardrobeCheck.Descendants(tabs.SelectedTab).OfType<TextBox>().Single();
                    Check(body.SelectionLength==0,"Report opened with a selection");tabs.SelectedIndex=0;tabs.SelectedIndex=1;body.Focus();
                    Check(body.SelectionLength==0,"Switching to the report selected its text");body.Select(0,4);
                    Check(body.SelectedText=="Пере","Manual selection unavailable");
                    tabs.SelectedIndex=0;var list=WardrobeCheck.Descendants(report).OfType<CheckedListBox>().Single();
                    list.SetItemChecked(0,false);
                    Check(report.AcceptButton!=report.CancelButton && report.Chosen.Count==choices.Count-1,"Parts editor lost the change");
                    list.SetItemChecked(0,true);Check(report.AcceptButton==report.CancelButton,"Restored selection still shows Apply");report.Close();
                }
                var charId=input.Choices.Select(c=>c.Slot.Character).Distinct().Single();
                hasVariants=new ImportLooks(input.Title,input.Choices).Current().Options.Any(o=>o.Labels.Length>1);
                var slots=Profile.Current.Targets.Where(s=>s.Character==charId).ToArray();
                var paths=slots.Select(s=>s.File).Concat(slots.Where(s=>s.Binding!=null).Select(s=>Profile.Current.Template(s.Binding.Template).File))
                    .Concat(Profile.Current.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct();
                foreach(string rel in paths){
                    string from=Path.Combine(stock,".skinswitch-native","original",rel),to=Path.Combine(game,"GenshinImpact_Data",rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to));File.Copy(File.Exists(from)?from:Path.Combine(stock,"GenshinImpact_Data",rel),to);
                    File.SetAttributes(to,FileAttributes.Normal);
                }
            }
            var lib=new WardrobeLibrary(temp.CreateSubdirectory("Shelf").FullName);var shelf=new OutfitShelf(lib);var inst=new Installation(game,lib,()=>false);
            using var window=new WardrobeWindow(lib,game);
            int step=0,action=0;Exception error=null;int startIndex=-1;long thumbnailDeadline=0;
            Rectangle galleryFrame=Rectangle.Empty;
            using var timer=new System.Windows.Forms.Timer{Interval=90};
            timer.Tick+=(_,_)=>{
                var dialog=window.Editor;if(dialog==null || !dialog.Visible || !dialog.Enabled)return;
                try{
                    var controls=WardrobeCheck.Descendants(dialog).ToArray();
                    var done=(Button)dialog.AcceptButton;
                    if(!done.Enabled)return;
                    var stage=WardrobeCheck.Descendants(window).OfType<OutfitStage>().Single();Check(ReferenceEquals(stage,dialog.Stage) && !dialog.TopLevel,"Editor must share the wardrobe viewport");Check(!stage.AccessibleDescription.Contains("недоступне"),stage.AccessibleDescription);
                    var cameraBar=WardrobeCheck.Descendants(window).OfType<Button>().Single(b=>b.AccessibleName=="Керування камерою").Parent;
                    Check(cameraBar.Bottom==stage.Parent.DisplayRectangle.Bottom && cameraBar.Top==stage.Bottom,"Empty row below the fitting viewport");
                    if(screenshot!=null){
                        using var bmp=new Bitmap(window.Width,window.Height);
                        window.DrawToBitmap(bmp,new Rectangle(Point.Empty,window.Size));
                        bmp.Save(screenshot,System.Drawing.Imaging.ImageFormat.Png);screenshot=null;
                    }
                    if(!hasVariants){
                        Check(controls.All(c=>c.AccessibleName is not ("Збережені образи" or "Назва образу") && c.Text!="Зберегти образ…"),"Single look offered named looks");
                        Check(stage.Width>dialog.Width,"The model must have the larger pane");
                        done.PerformClick();return;
                    }
                    var axis=controls.OfType<ComboBox>().First(c=>c.Tag is string && c.Items.Count>1);
                    var cards=controls.OfType<FlowLayoutPanel>().Single(c=>c.AccessibleName=="Збережені образи");
                    var current=controls.OfType<Label>().Single(c=>c.AccessibleName=="Поточний образ");
                    var input=controls.OfType<TextBox>().Single(c=>c.AccessibleName=="Назва образу");
                    Button Button(string text)=>controls.OfType<Button>().Single(b=>b.Text==text);
                    void SaveNamed(string name,string commit){
                        Check(!input.Visible,"Name editor was open by default");
                        var save=Button("Зберегти образ…");
                        var heading=controls.OfType<Label>().Single(c=>c.Text=="Збережені образи");
                        Check(save.Visible && (!heading.Visible || save.PointToScreen(new Point(0,save.Height)).Y<=heading.PointToScreen(Point.Empty).Y),"Save must appear above the saved looks");
                        save.PerformClick();Check(input.Visible && !save.Visible,"Name editor did not replace the save action");
                        Button("Назад").PerformClick();Check(save.Visible && !input.Visible,"Cancel did not restore the save button");
                        save.PerformClick();
                        input.Text=name;Button(commit).PerformClick();
                    }
                    if(step==5){
                        var tiles=cards.Controls.OfType<Button>().ToArray();
                        var scroll=(ScrollableControl)cards.Parent.Parent;
                        var sizes=new[]{window.Size,window.MinimumSize,window.Size};
                        int firstColumns=0;
                        foreach(var size in sizes){
                            window.Size=size;scroll.AutoScrollPosition=Point.Empty;
                            var rows=tiles.GroupBy(b=>b.Top).OrderBy(g=>g.Key).ToArray();
                            int columns=rows[0].Count();
                            Check(columns>=2 && rows.Length>1 && tiles.All(b=>cards.ClientRectangle.Contains(b.Bounds)),"Cards do not wrap inside the available width at "+size);
                            Check(!scroll.HorizontalScroll.Visible && !cards.HorizontalScroll.Visible && scroll.VerticalScroll.Visible,"Expected only the sidebar's vertical scrollbar at "+size);
                            int optionsBottom=controls.OfType<ComboBox>().Max(c=>c.PointToScreen(new Point(0,c.Height)).Y);
                            Check(optionsBottom<=cards.PointToScreen(Point.Empty).Y,"Saved looks precede a costume option");
                            if(firstColumns==0)firstColumns=columns;
                            else if(size==window.MinimumSize)Check(columns<firstColumns,"Narrowing the editor did not reflow the grid");
                            else Check(columns==firstColumns,"Widening the editor did not restore columns");
                            scroll.ScrollControlIntoView(tiles[^1]);
                            Check(scroll.RectangleToScreen(scroll.ClientRectangle).Contains(tiles[^1].RectangleToScreen(tiles[^1].ClientRectangle)),"Last row is unreachable");
                        }
                        dialog.Close();return;
                    }
                    if(step==0){
                        if(action++==0){startIndex=axis.SelectedIndex;SaveNamed("My default","Додати й зберегти");return;}
                        Check(current.Text=="My default" && Button("My default").Image!=null,"First save gave no portrait or name");
                        Check(!Button("Зберегти образ…").Visible,"Already-saved recipe can be duplicated");
                        dialog.Close();return;
                    }else if(step==1 && action++==0){
                        Check(stage.RectangleToScreen(stage.ClientRectangle)==galleryFrame,"Opening the editor moved or resized the preview");
                        Check(stage.Camera.Yaw!=0,"Entering fitting lost the gallery camera");
                        int alternate=(axis.SelectedIndex+1)%axis.Items.Count;axis.SelectedIndex=alternate;
                        Check(current.Text=="My default · Змінено" && Button("My default").FlatAppearance.BorderSize==2,"Editing lost the source look");
                        Button("My default").PerformClick();Check(current.Text=="My default" && axis.SelectedIndex==startIndex,"Clicking the current card did not restore it");
                        axis.SelectedIndex=alternate;return;
                    }else if(step==2 && action++==0){
                        Check(axis.SelectedIndex!=startIndex,"Changed selection did not persist");
                        Button("My default").PerformClick();
                        Check(axis.SelectedIndex==startIndex,"Selecting a favorite did not restore settings");return;
                    }
                    if(step==3){
                        if(action==0){axis.SelectedIndex=(axis.SelectedIndex+1)%axis.Items.Count;action++;return;}
                        if(action==1){action++;SaveNamed("Другий образ","Зберегти");return;}
                        Check(cards.Controls.Count==2 && Button("Другий образ").Image!=null && current.Text=="Другий образ","Second look missing a portrait or name");
                        dialog.Close();return;
                    }
                    if(step==4){
                        if(action==0){
                            Check(cards.Controls.Count==2 && current.Text=="My default","Named looks not restored on open");
                            axis.SelectedIndex=(axis.SelectedIndex+1)%axis.Items.Count;
                            Check(current.Text.Contains("My default · Змінено") && current.Text.Contains("Другий образ") && !Button("Зберегти образ…").Visible && !Button("Видалити образ").Visible,"Matching a second saved recipe lost the source or offered an invalid action");
                            Button("Другий образ").PerformClick();Check(axis.SelectedIndex!=startIndex && current.Text=="Другий образ","Second card did not change details or displayed name");
                            thumbnailDeadline=Environment.TickCount64+90000;action++;return;
                        }
                        if(action==1){
                            if(cards.Controls.OfType<Button>().Any(c=>c.Image==null)){Check(Environment.TickCount64<thumbnailDeadline,"Missing thumbnail did not regenerate");return;}
                            Check(!Button("Зберегти образ…").Visible && cards.Controls.Count==2 && current.Text=="Другий образ","Saved selection lost its name or exposed a duplicate save");
                            string Pixels(Button b){using var png=new MemoryStream();b.Image.Save(png,System.Drawing.Imaging.ImageFormat.Png);return Files.Hash(png.ToArray());}
                            Check(Pixels(Button("My default"))!=Pixels(Button("Другий образ")),"Different recipes display the same portrait");
                            if(cardsScreenshot!=null){using var frame=new Bitmap(window.Width,window.Height);window.DrawToBitmap(frame,new Rectangle(Point.Empty,window.Size));frame.Save(cardsScreenshot);}
                            action++;Button("My default").PerformClick();Button("Видалити образ").PerformClick();return;}
                        Check(Button("Зберегти образ…").Visible,"Removed recipe cannot be saved again");
                        Check(cards.Controls.Count==1 && current.Text=="Незбережений образ","Remove left a missing name selected");
                        dialog.Close();return;
                    }
                    done.PerformClick();
                }catch(Exception ex){error=ex;dialog.DialogResult=DialogResult.Cancel;dialog.Close();}
            };
            window.Shown+=async (_,_)=>{
                try{
                    var gallery=WardrobeCheck.Descendants(window).ToArray();
                    Check(gallery.OfType<ListView>().Single().Items.Count==0,"A new wardrobe should be empty");
                    Check(gallery.OfType<CheckBox>().Select(c=>c.Text).ToHashSet().SetEquals(["Обране","Увімкнені"]),"Unexpected wardrobe filter");
                    timer.Start();await window.Import(renamed);if(error!=null)throw error;
                    var first=lib.List().Single();var card=shelf.Read(first.OutfitId);
                    if(!hasVariants){
                        Check(card.Saved.Length==0,"Single look created a preset");
                        shelf.SaveLooks(card,[new("Попереднє збереження",first.Recipe)]);
                        await window.OpenBuilder(null,first);if(error!=null)throw error;
                        Check(shelf.Read(card.Id).Saved.Single().Name=="Попереднє збереження","Editing a single look erased earlier data");
                        return;
                    }
                    Check(card.Saved.Single().Name=="My default" && inst.Current().Enabled.Count==0,"Favorite or activation incorrect");
                    File.Delete(renamed);inst.Apply("enable",first.Id);
                    var galleryStage=WardrobeCheck.Descendants(window).OfType<OutfitStage>().Single();
                    await window.PreviewsReady();galleryStage.RestoreCamera(PreviewCamera.Front.Orbit(40,-18));
                    galleryFrame=galleryStage.RectangleToScreen(galleryStage.ClientRectangle);
                    step=1;action=0;await window.OpenBuilder(null,first);if(error!=null)throw error;
                    Check(galleryStage.RectangleToScreen(galleryStage.ClientRectangle)==galleryFrame,"Returning to the shelf moved or resized the preview");
                    var next=lib.List().Single();
                    Check(first.Id!=next.Id && next.OutfitId==first.OutfitId && inst.Current().Enabled[next.Character]==next.Id,"Active outfit was not switched");
                    Check(next.Textures.Select(t=>t.Sha).Except(first.Textures.Select(t=>t.Sha)).Any(),"Switch changed no native resource");
                    WardrobeCheck.VerifyInstance(game,lib,next);
                    step=2;action=0;await window.Import(source);if(error!=null)throw error;
                    var restored=lib.List().Single();
                    Check(restored.OutfitId==card.Id && restored.Recipe.Same(first.Recipe) &&
                        restored.Textures.Select(t=>t.Sha).SequenceEqual(first.Textures.Select(t=>t.Sha)),"Renamed package or favorite failed to round-trip");
                    step=3;action=0;await window.OpenBuilder(null,restored);if(error!=null)throw error;
                    Check(lib.List().Single().Id==restored.Id,"Cancel replaced look");
                    var remembered=shelf.Read(card.Id).Saved.SingleOrDefault(s=>s.Name=="Другий образ");
                    Check(remembered!=null && remembered.Recipe.Same(next.Recipe),"Remember lost the named look when the editor closed");
                    var files=Directory.GetFiles(shelf.PreviewFolder(card.Id),"*.png");Check(files.Length==2,"Saved recipes have no persistent thumbnail cache");
                    File.Delete(files[0]); // Reopen an older look with no thumbnail and a newer one with its cached portrait.
                    step=4;action=0;await window.OpenBuilder(null,restored);if(error!=null)throw error;
                    var final=shelf.Read(card.Id);
                    Check(final.Saved.Single().Name=="Другий образ" && final.Current==restored.Id && inst.Current().Enabled[restored.Character]==restored.Id,"Favorite changes replaced the active costume");
                    var gridLooks=Enumerable.Range(1,14).Select(i=>new SavedLook("Образ "+i,i%2==0?first.Recipe:next.Recipe)).ToArray();
                    shelf.SaveLooks(final,gridLooks);
                    step=5;await window.OpenBuilder(null,restored);if(error!=null)throw error;
                    await window.PreviewsReady();
                    shelf.Remove(restored,inst,id=>inst.Apply("disable",id));
                    Check(lib.List().Count==0 && inst.Current().Enabled.Count==0 && !File.Exists(shelf.Source(card)),"Removal left outfit or active skin");
                }catch(Exception ex){error=ex;}
                finally{timer.Stop();window.Close();}
            };
            Application.Run(window);if(error!=null)throw error;
            Console.WriteLine(hasVariants?"PASS named looks, reopen, restore, overwrite, delete and active switch.":"PASS single look, full preview, import and preservation of earlier data.");
        }finally{temp.Delete(true);}
    }
}
