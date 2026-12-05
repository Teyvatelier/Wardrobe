namespace SkinSwitchNative;

internal sealed class BuilderSession(OutfitPackage package,string character,string preferred,Slot manual,
    OutfitCard card,LookRecipe initial,string game,WardrobeLibrary scratch,string previewFolder=null):IDisposable {
    internal readonly OutfitPackage Package=package;
    internal readonly OutfitCard Card=card;
    internal readonly LookRecipe Initial=initial;
    internal readonly WardrobeLibrary Scratch=scratch;
    internal Skin Prepared {get;private set;}
    internal LookRecipe PreparedRecipe {get;private set;}
    WardrobeLibrary published;
    internal void MarkPublished(WardrobeLibrary library)=>published=library;
    ImportSource worker;
    ImportLooks workerLooks;
    BuilderSession alternateView;
    readonly PreviewMaterials materials=new();
    internal string PreviewFile(LookRecipe recipe){
        var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{RecipeVersion=8,Renderer=OutfitRenderer.Version(character),Options=recipe.Options.OrderBy(p=>p.Key,StringComparer.Ordinal),recipe.Omitted});
        return Path.Combine(previewFolder??Path.Combine(Scratch.Root,"look-previews"),Files.Hash(bytes)+".png");
    }
    internal BuilderSession ThumbnailSession()=>new(Package,character,preferred,manual,null,null,game,new(Path.Combine(Scratch.Root,"card-render")));
    internal ImportLooks Selector(ImportSource input)=>new(Package.Title,input.Choices.Where(c=>c.Slot.Character==character));
    internal (Bitmap Picture,string Caption,bool Model) Prepare(LookRecipe recipe,CancellationToken token,Size? size=null,ModelForm form=ModelForm.Human){
        var (scene,caption)=PrepareScene(recipe,token,form);
        if(scene==null)return(null,caption,false);
        var image=OutfitRenderer.Render(scene,size?.Width??500,size?.Height??590,0,false,token);
        return(image,caption,scene.Atlas==null);
    }
    internal (PreviewScene Scene,string Caption) PrepareScene(LookRecipe recipe,CancellationToken token,ModelForm form){
        token.ThrowIfCancellationRequested();
        if(!recipe.Same(PreparedRecipe)){
            if(worker==null){
                worker=new(Package.Path,manual,game);
                if(preferred!=null)worker.Resolve(preferred);
                workerLooks=Selector(worker);
            }
            var look=recipe.Resolve(workerLooks);
            if(look.Error!=null)throw new InvalidDataException(look.Error);
            var imported=Scratch.Import(game,look.Title,look.Items,worker.Geometry||worker.Scripts||worker.Other.Count>0||look.Items.Count!=worker.Choices.Count,
                worker.Report(look.Items),token);
            var old=Prepared;Prepared=imported.skin;PreparedRecipe=recipe;
            if(old!=null && published==null)Scratch.Remove(old.Id);
            published=null;
        }
        token.ThrowIfCancellationRequested();
        try{
            if(ModelForms.For(character)!=null){
                var markers=workerLooks.ForForm(form).Options.Where(o=>o.Model?.Switch!=null).ToArray();
                if(markers.Any(m=>recipe.Options.GetValueOrDefault(m.Key)!=m.Index)){
                    var values=new Dictionary<string,int>(recipe.Options);
                    foreach(var m in markers)values[m.Key]=m.Index;
                    alternateView??=new(Package,character,preferred,manual,null,null,game,new(Path.Combine(Scratch.Root,"alternate-form")));
                    return alternateView.PrepareScene(new(values,recipe.Omitted),token,form);
                }
            }
            var model=PreviewScene.Load(published??Scratch,Prepared,game,token,materials,form);
            return(model,model.Caption);
        }catch(Exception ex) when(ex is not OperationCanceledException){
            return(null,Locale.Text("outfitBuilder.PreviewUnavailable", ex.Message));
        }
    }
    public void Dispose(){worker?.Dispose();alternateView?.Dispose();}
}

internal sealed partial class ImportDialog {
    readonly BuilderSession builder;
    readonly OutfitStage preview;
    internal OutfitStage Stage=>preview;
    readonly TaskCompletionSource<DialogResult> finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task<DialogResult> Finished=>finished.Task;
    bool embedded;
    readonly TextBox favoriteName=new(){Dock=DockStyle.Top,PlaceholderText=Locale.Text("outfitBuilder.LookName"),AccessibleName=Locale.Text("outfitBuilder.LookName")};
    readonly WardrobeButton remember=WardrobeWindow.Button(Locale.Text("outfitBuilder.SaveLook")),forget=WardrobeWindow.Button(Locale.Text("outfitBuilder.DeleteLook"));
    readonly Button startSave=WardrobeWindow.Button(Locale.Text("outfitBuilder.SaveLook2"));
    readonly TableLayoutPanel naming=Column();
    readonly Label savedHeading=SectionTitle(Locale.Text("outfitBuilder.SavedLooks"));
    readonly Label favoriteStatus=Caption("");
    readonly Label currentLook=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,Margin=new Padding(12,5,12,5),AccessibleName=Locale.Text("outfitBuilder.CurrentLook")};
    readonly Func<string,LookRecipe,SavedLook[],Task> persistLooks;
    readonly List<SavedLook> saved=[];
    string[] omitted=[];
    CancellationTokenSource request;
    Task previewJob=Task.CompletedTask;
    bool ready,closing,saving,imported,leaveAfterSave;
    internal SavedLook[] Saved=>saved.ToArray();
    internal LookRecipe Recipe=>LookRecipe.From(look,chosen);
    int Named(string text)=>saved.FindIndex(s=>string.Equals(s.Name,text.Trim(),StringComparison.OrdinalIgnoreCase));
    int SavedIndex(){
        if(look==null || saved.Count==0)return -1;
        var recipe=Recipe;return saved.FindIndex(item=>recipe.Same(item.Recipe));
    }
    void EnableSave(){
        add.Enabled=SkinTitle.Length>0 && chosen?.Count>0 && (builder==null || ready) && !saving;
        if(builder==null || !hasVariants)return;
        bool alreadySaved=SavedIndex()>=0;
        if(alreadySaved)naming.Visible=false;
        startSave.Visible=!alreadySaved && !naming.Visible;
        remember.Enabled=!alreadySaved && ready && (imported || SkinTitle.Length>0) && !saving;
        startSave.Enabled=remember.Enabled;
        remember.Text=!imported?Locale.Text("outfitBuilder.AddAndSave"):Named(favoriteName.Text)>=0?Locale.Text("outfitBuilder.Update"):Locale.Text("outfitBuilder.Save");
        forget.Enabled=alreadySaved && !saving;
        forget.Visible=selectedFavorite!=null && look!=null && Recipe.Same(selectedFavorite.Recipe) && !naming.Visible;
    }
    void SelectMatchingFavorite(){
        var recipe=Recipe;
        var matching=saved.FirstOrDefault(s=>recipe.Same(s.Recipe));
        selectedFavorite??=matching;
        bool edited=selectedFavorite!=null && !recipe.Same(selectedFavorite.Recipe);
        currentLook.Text=selectedFavorite==null?Locale.Text("outfitBuilder.UnsavedLook"):selectedFavorite.Name+(edited?Locale.Text("outfitBuilder.Modified"):"");
        if(edited && matching!=null)currentLook.Text+=Locale.Text("outfitBuilder.Matches", matching.Name);
        HighlightFavorite();
    }
    void AddSavedLooks(TableLayoutPanel fields){
        foreach(var button in new[]{startSave,remember}){
            button.BackColor=Color.FromArgb(32,86,79);button.ForeColor=Color.White;
            button.FlatAppearance.BorderColor=button.BackColor;
            button.FlatAppearance.MouseOverBackColor=Color.FromArgb(25,69,64);
            button.Margin=new Padding(0,3,4,3);
        }
        fields.Controls.Add(startSave);
        naming.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));naming.Visible=false;
        naming.Controls.Add(Caption(Locale.Text("outfitBuilder.LookName")));naming.Controls.Add(favoriteName);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,Margin=Padding.Empty};
        var back=TextButton(Locale.Text("outfitBuilder.Back"));buttons.Controls.AddRange([remember,back]);naming.Controls.Add(buttons);
        fields.Controls.Add(naming);
        savedHeading.Margin=new Padding(0,16,0,8);fields.Controls.Add(savedHeading);
        forget.BackColor=Color.FromArgb(252,246,244);forget.ForeColor=Color.FromArgb(135,59,48);
        forget.FlatAppearance.BorderColor=Color.FromArgb(184,132,122);
        forget.FlatAppearance.MouseOverBackColor=Color.FromArgb(248,232,226);
        forget.Margin=new Padding(0,0,0,8);fields.Controls.Add(forget);
        favoriteStatus.Visible=false;favoriteStatus.ForeColor=Color.FromArgb(27,98,82);fields.Controls.Add(favoriteStatus);
        fields.Controls.Add(favorites);BuildFavoriteCards();
        void EditName(bool open){
            naming.Visible=open;favoriteStatus.Visible=false;EnableSave();
            if(open){
                favoriteName.Text="";favoriteName.Focus();
            }else startSave.Focus();
        }
        startSave.Click+=(_,_)=>EditName(true);back.Click+=(_,_)=>EditName(false);
        favoriteName.TextChanged+=(_,_)=>EnableSave();
        favoriteName.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;if(remember.Enabled)remember.PerformClick();}
            if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;EditName(false);}
        };
        remember.Click+=async (_,_)=>await ChangeFavorites(false);
        forget.Click+=async (_,_)=>await ChangeFavorites(true);
    }
    async Task ChangeFavorites(bool remove){
        if(saving || closing || (!remove && (!ready || SavedIndex()>=0)))return;
        var next=saved.ToList();
        string label;
        if(remove){
            if(selectedFavorite==null || !Recipe.Same(selectedFavorite.Recipe))return;
            label=selectedFavorite.Name;next.Remove(selectedFavorite);
        }else{
            label=favoriteName.Text.Trim();
            if(label.Length==0){int n=1;do{label=Locale.Text("outfitBuilder.Look", n++);}while(Named(label)>=0);}
            int selectedIndex=Named(label);
            var item=new SavedLook(label,Recipe);
            if(selectedIndex>=0)next[selectedIndex]=item;
            else next.Add(item);
        }
        var action=remove?forget:remember;
        saving=true;action.Loading=true;Enabled=false;
        try{
            bool first=!imported;
            await persistLooks(SkinTitle,Recipe,next.ToArray());
            imported=true;
            if(first)add.Text=Locale.Text("importDialog.SaveChanges");
            if(!embedded && CancelButton is Button close)close.Text=Locale.Text("importDialog.Close");
            saved.Clear();saved.AddRange(next);
            selectedFavorite=remove?null:saved[Named(label)];
            BuildFavoriteCards();
            if(!remove && previewForm==ModelForm.Human)
                SetFavoriteThumbnail(selectedFavorite,await preview.Portrait(CardImageSize,thumbnailStop.Token),true);
            else if(!remove)thumbnailJob=RefreshFavoriteThumbnail(thumbnailJob,selectedFavorite);
            favoriteName.Clear();naming.Visible=false;
            SelectMatchingFavorite();
            favoriteStatus.ForeColor=Color.FromArgb(27,98,82);
            favoriteStatus.Text=remove?Locale.Text("outfitBuilder.Deleted", label):Locale.Text("outfitBuilder.Saved", (first?Locale.Text("outfitBuilder.OutfitAdded"):""), label);
        }catch(Exception ex){favoriteStatus.ForeColor=Color.FromArgb(145,52,39);favoriteStatus.Text=Locale.Text("outfitBuilder.ChangesWereNotSaved", ex.Message);}
        finally{favoriteStatus.Visible=true;saving=false;action.Loading=false;Enabled=true;EnableSave();if(leaveAfterSave)EndEditing(DialogResult.Cancel);}
    }
    static Button TextButton(string text){
        var button=WardrobeWindow.Button(text);button.FlatAppearance.BorderSize=0;
        button.Padding=new Padding(4,2,4,2);button.Margin=new Padding(0,2,3,2);return button;
    }
    static Label SectionTitle(string text)=>new(){Text=text,AutoSize=true,Font=new Font("Georgia",17),
        ForeColor=Color.FromArgb(24,57,58),Margin=new Padding(0,0,0,12)};
    FlowLayoutPanel FormPicker(){
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,Margin=Padding.Empty,Padding=new Padding(10,5,6,5),AccessibleName=Locale.Text("outfitBuilder.PreviewForm")};
        bar.Controls.Add(new Label{Text=Locale.Text("outfitBuilder.Form"),AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(0,0,8,0)});
        foreach(var (form,label) in new[]{(ModelForm.Human,Locale.Text("outfitBuilder.Standard")),(ModelForm.Water,Locale.Text("outfitBuilder.Aquatic"))}){
            var button=new RadioButton{Text=label,AccessibleName=label,AutoSize=true,Checked=previewForm==form,Margin=new Padding(4,4,12,4)};
            button.CheckedChanged+=(_,_)=>{
                if(!button.Checked || previewForm==form)return;
                previewForm=form;RefreshLook(selection:look);
            };
            bar.Controls.Add(button);
        }
        return bar;
    }
    void BuildEditor(Button cancel){
        Text=Locale.Text("outfitBuilder.FittingRoom");BackColor=Color.White;ForeColor=Color.FromArgb(24,57,58);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Margin=Padding.Empty,Padding=new Padding(12,8,12,8)};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.AutoSize));
        cancel.Text=Locale.Text("outfitBuilder.BackToOutfits");cancel.AccessibleName=Locale.Text("outfitBuilder.BackToOutfits2");cancel.FlatAppearance.BorderSize=0;
        cancel.Anchor=AnchorStyles.Left;cancel.Margin=Padding.Empty;layout.Controls.Add(cancel,0,0);
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
        var fields=Column();fields.ColumnStyles.Add(new(SizeType.Percent,100));
        fields.Controls.Add(SectionTitle(Locale.Text("outfitBuilder.FittingRoom")));
        fields.Controls.Add(Caption(Locale.Text("outfitBuilder.OutfitName")));fields.Controls.Add(name);
        if(modelForms!=null)fields.Controls.Add(FormPicker());
        if(hasVariants){
            var heading=SectionTitle(Locale.Text("outfitBuilder.OutfitDetails"));heading.Margin=new Padding(0,16,0,6);
            fields.Controls.Add(heading);fields.Controls.Add(variants);
            if(modelForms!=null)fields.Controls.Add(sharedFormNote);
            currentLook.AutoSize=true;currentLook.Margin=new Padding(0,6,0,5);fields.Controls.Add(currentLook);
            AddSavedLooks(fields);
        }
        edit.Margin=new Padding(0,14,0,8);fields.Controls.Add(edit);scroll.Controls.Add(fields);layout.Controls.Add(scroll,0,1);
        add.Anchor=AnchorStyles.Left;add.BackColor=ForeColor;add.ForeColor=Color.White;add.Margin=new Padding(0,6,0,0);layout.Controls.Add(add,0,2);
        if(embedded){
            FormBorderStyle=FormBorderStyle.None;TopLevel=false;MinimumSize=Size.Empty;Dock=DockStyle.Fill;Controls.Add(layout);
            cancel.DialogResult=add.DialogResult=DialogResult.None;
            cancel.Click+=(_,_)=>EndEditing(DialogResult.Cancel);add.Click+=(_,_)=>EndEditing(DialogResult.OK);
        }else{
            var split=new SplitContainer{Dock=DockStyle.Fill,SplitterDistance=330,Size=new Size(800,590)};
            ClientSize=split.Size;split.Panel1.Controls.Add(layout);split.Panel2.Controls.Add(preview);Controls.Add(split);
        }
        Shown+=(_,_)=>{QueuePreview();if(saved.Count>0 && hasVariants)thumbnailJob=LoadFavoriteThumbnails();};
        Disposed+=(_,_)=>{thumbnailStop.Cancel();thumbnailStop.Dispose();foreach(var bitmap in cardImages.Values)bitmap.Dispose();};
        FormClosing+=async (_,e)=>{
            if(embedded){e.Cancel=true;EndEditing(DialogResult.Cancel);return;}
            if(saving){e.Cancel=true;return;}
            if(previewJob.IsCompleted && thumbnailJob.IsCompleted)return;
            var result=DialogResult;e.Cancel=true;if(closing)return;
            closing=true;Enabled=false;request?.Cancel();thumbnailStop.Cancel();
            await Task.WhenAll(previewJob,thumbnailJob);
            BeginInvoke(()=>{DialogResult=result==DialogResult.None?DialogResult.Cancel:result;Close();});
        };
    }
    internal async void EndEditing(DialogResult result){
        if(saving){if(result==DialogResult.Cancel)leaveAfterSave=true;return;}
        if(closing || result==DialogResult.OK && !add.Enabled)return;
        closing=true;Enabled=false;request?.Cancel();thumbnailStop.Cancel();
        try{await Task.WhenAll(previewJob,thumbnailJob);finished.TrySetResult(result);}
        catch(Exception ex){finished.TrySetException(ex);}
    }
    void QueuePreview(){
        if(closing)return;
        request?.Cancel();ready=false;EnableSave();
        var previous=previewJob;
        var stop=new CancellationTokenSource();request=stop;
        var recipe=Recipe;
        var form=previewForm;
        add.Loading=chosen.Count>0;
        if(chosen.Count>0)preview.Loading();else preview.ClearScene(look.Error??Locale.Text("outfitBuilder.ChooseThePartsForThisOutfit"));
        previewJob=Render(previous,stop,recipe,chosen.Count>0,form);
    }
    async Task Render(Task previous,CancellationTokenSource stop,LookRecipe recipe,bool valid,ModelForm form){
        try{
            await previous;
            if(!valid)return;
            await Task.Delay(180,stop.Token);
            var result=await Task.Run(()=>builder.PrepareScene(recipe,stop.Token,form),stop.Token);
            if(stop.IsCancellationRequested)return;
            if(result.Scene!=null){preview.SetScene(result.Scene);await preview.FrameReady;}
            else preview.ClearScene(result.Caption);
            if(stop.IsCancellationRequested)return;
            ready=true;EnableSave();
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception ex){if(!stop.IsCancellationRequested)preview.ClearScene(Locale.Text("outfitBuilder.CouldNotBuildThisLook", ex.Message));}
        finally{if(request==stop){request=null;add.Loading=false;}stop.Dispose();}
    }
}
