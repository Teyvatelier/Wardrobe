using System.Diagnostics;
using System.Drawing;

namespace SkinSwitchNative;

internal sealed partial class WardrobeWindow : Form {
    static readonly Color Ink=Color.FromArgb(24,57,58), Paper=Color.FromArgb(246,247,242), Gold=Color.FromArgb(249,227,181);
    readonly WardrobeLibrary library;
    readonly OutfitShelf outfits;
    readonly Func<bool> gameIsRunning;
    readonly System.Windows.Forms.Timer activityTimer=new(){Interval=4000};
    readonly Button customize=Button(Locale.Text("wardrobeWindow.Customize"));
    readonly CostumeList list=new(){Dock=DockStyle.Fill,View=View.Tile,OwnerDraw=true,MultiSelect=false,HideSelection=false,BorderStyle=BorderStyle.None,AccessibleName=Locale.Text("wardrobeWindow.Outfits")};
    readonly Label details=new(){Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
    readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,ForeColor=Color.White,TextAlign=ContentAlignment.MiddleLeft};
    readonly TableLayoutPanel footerBar=new(){Dock=DockStyle.Fill,ColumnCount=2,Padding=new Padding(17,2,17,2),BackColor=Ink,Margin=Padding.Empty,Visible=false};
    readonly System.Windows.Forms.Timer noticeTimer=new();
    readonly Button toggle=Button(Locale.Text("wardrobeWindow.Enable")), play=Button(Locale.Text("wardrobeWindow.LaunchGame")), import=Button(Locale.Text("wardrobeWindow.ImportOutfit")), choose=Button(Locale.Text("wardrobeWindow.SelectGameFolder")), restore=Button(Locale.Text("wardrobeWindow.DisableAll"));
    readonly ContextMenuStrip importMenu=new();
    readonly ContextMenuStrip languageMenu=new();
    internal bool LanguageChanged {get; private set;}
    readonly ToolTip hints=new();
    readonly ProgressBar progress=new(){Style=ProgressBarStyle.Marquee,MarqueeAnimationSpeed=30,Width=90,Height=6,Anchor=AnchorStyles.Right,Visible=false};
    readonly Button remove=Button(Locale.Text("wardrobeWindow.Delete"));
    readonly Button catalog=Button(Locale.Text("wardrobeWindow.SupportedCharacters"));
    readonly Button importNotes=Button(Locale.Text("importDialog.ImportReport"));
    string game;
    bool busy,gameReady,running;
    internal static WardrobeButton Button(string text) => new() {Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
        FlatStyle=FlatStyle.Flat,BackColor=Color.White,ForeColor=Ink,Padding=new Padding(10,4,10,4),Margin=new Padding(4)};
    internal WardrobeWindow(WardrobeLibrary wardrobe=null,string initialGame=null,Func<string,bool> confirmRemoval=null,Func<bool> gameIsRunning=null) {
        library=wardrobe??new(WardrobeLibrary.DefaultRoot);
        outfits=new(library);
        this.gameIsRunning=gameIsRunning??Installation.Running;
        Text=Locale.Text("wardrobeWindow.GenshinWardrobe"); Font=new Font("Segoe UI",10); BackColor=Paper;ForeColor=Ink;
        importNotes.Click+=(_,_)=>{
            if(Selected is not {ImportNotes.Length:>0} skin)return;
            using var report=new Form{Text=Locale.Text("wardrobeWindow.ImportReport", Selected.Title),StartPosition=FormStartPosition.CenterParent,Size=new Size(640,420),Font=Font,Padding=new Padding(12)};
            var close=Button(Locale.Text("importDialog.Close"));close.DialogResult=DialogResult.Cancel;
            var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};footer.Controls.Add(close);
            report.Controls.Add(OutfitPartsDialog.ReportBody(string.Join(Environment.NewLine+Environment.NewLine,skin.ReportLines())));
            report.Controls.Add(footer);report.CancelButton=close;report.ActiveControl=close;
            report.ShowDialog(this);
        };
        MinimumSize=new Size(850,570); Size=new Size(1180,780);StartPosition=FormStartPosition.CenterScreen;AutoScaleMode=AutoScaleMode.Dpi;
        var shell=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=Padding.Empty,Margin=Padding.Empty};
        shell.RowStyles.Add(new(SizeType.Absolute,74));shell.RowStyles.Add(new(SizeType.Absolute,54));shell.RowStyles.Add(new(SizeType.Percent,100));
        shell.RowStyles.Add(new(SizeType.Absolute,38));Controls.Add(shell);
        var hero=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Ink,Padding=new Padding(19,11,16,8),ColumnCount=3,Margin=Padding.Empty};
        hero.ColumnStyles.Add(new(SizeType.Percent,100));hero.ColumnStyles.Add(new(SizeType.AutoSize));
        hero.ColumnStyles.Add(new(SizeType.AutoSize));
        hero.Controls.Add(new Label{Text=Locale.Text("wardrobeWindow.Wardrobe"),ForeColor=Color.White,Dock=DockStyle.Fill,Font=new Font("Georgia",24),TextAlign=ContentAlignment.MiddleLeft});
        hero.Controls.Add(BuildLanguageMenu());
        play.BackColor=Gold;play.Anchor=AnchorStyles.Right;hero.Controls.Add(play);shell.Controls.Add(hero,0,0);
        catalog.Click+=(_,_)=>{using var dialog=new SupportedCharacters();dialog.ShowDialog(this);};
        var toolbar=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,Margin=Padding.Empty,Padding=new Padding(12,3,12,0)};
        toolbar.ColumnStyles.Add(new(SizeType.Percent,100));toolbar.ColumnStyles.Add(new(SizeType.AutoSize));
        var addGroup=new FlowLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,WrapContents=false};
        import.BackColor=Ink;import.ForeColor=Color.White;addGroup.Controls.Add(import);addGroup.Controls.Add(catalog);
        var settings=new FlowLayoutPanel{AutoSize=true,Margin=Padding.Empty,WrapContents=false};
        settings.Controls.AddRange([choose,restore]);toolbar.Controls.Add(addGroup);toolbar.Controls.Add(settings);shell.Controls.Add(toolbar,0,1);
        shell.Controls.Add(BuildGallery(),0,2);
        footerBar.ColumnStyles.Add(new(SizeType.Percent,100));footerBar.ColumnStyles.Add(new(SizeType.AutoSize));
        status.Margin=Padding.Empty;status.UseMnemonic=false;status.AccessibleRole=AccessibleRole.StatusBar;
        noticeTimer.Tick+=(_,_)=>{noticeTimer.Stop();footerBar.Visible=false;};
        status.MouseEnter+=(_,_)=>noticeTimer.Stop();status.MouseLeave+=(_,_)=>TimeNotice();
        footerBar.Controls.Add(status);footerBar.Controls.Add(progress);shell.Controls.Add(footerBar,0,3);
        Directory.CreateDirectory(library.Root);
        game=initialGame;
        if(game==null && File.Exists(Preference)){
            try{game=Path.GetFullPath(Files.Read<string>(Preference));}
            catch(Exception ex)when(ex is IOException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or NotSupportedException or UnauthorizedAccessException){game="";}
        }
        game??=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"HoYoPlay\games\Genshin Impact game");
        choose.Click+=(_,_)=>Report(()=>ChooseGame());
        hints.SetToolTip(import,Locale.Text("wardrobeWindow.AddAnOutfitFromAnArchiveAnExtracted"));
        hints.SetToolTip(catalog,Locale.Text("wardrobeWindow.CheckWhetherACharacterSOutfitCanBe"));
        hints.SetToolTip(play,Locale.Text("wardrobeWindow.LaunchGenshinImpactWithAllEnabledOutfits"));
        importMenu.Items.Add(Locale.Text("wardrobeWindow.FromArchiveZip7ZRar"),null,async (_,_)=>await PickFile(Locale.FileFilter("wardrobeWindow.OutfitArchives", "*.zip;*.7z;*.rar")));
        importMenu.Items.Add(Locale.Text("wardrobeWindow.FromExtractedFolder"),null,async (_,_)=>{using var dlg=new FolderBrowserDialog{Description=Locale.Text("wardrobeWindow.ChooseTheExtractedOutfitFolder"),UseDescriptionForTitle=true};
            if(dlg.ShowDialog(this)==DialogResult.OK)await Import(dlg.SelectedPath);});
        importMenu.Items.Add(Locale.Text("wardrobeWindow.FromTextureFileDds"),null,async (_,_)=>await PickFile(Locale.FileFilter("wardrobeWindow.DdsTextures", "*.dds")));
        import.ContextMenuStrip=importMenu;import.Click+=(_,_)=>importMenu.Show(import,new Point(0,import.Height));
        AllowDrop=true;
        DragEnter+=(_,e)=>e.Effect=!busy && !pending && DroppedSource(e.Data)!=null ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop+=async (_,e)=>{if(DroppedSource(e.Data) is {} source)await Import(source);};
        customize.Click+=async (_,_)=>{if(Selected is {OutfitId:not null} skin)await OpenBuilder(null,skin);};
        list.SelectedIndexChanged+=(_,_)=>{if(!filtering)Report(Describe);};
        list.ItemActivate+=(_,_)=>{if(!picking && customize.Enabled && customize.Visible)customize.PerformClick();};
        play.Click+=async (_,_)=>await Run(play,Locale.Text("wardrobeWindow.CheckingInstalledOutfits"),()=>{
            var installation=new Installation(game,library);
            if(installation.Current().NeedsRepack)Apply("repack","");
            installation.Play();return Locale.Text("wardrobeWindow.WindowsReceivedTheRequestToLaunchGenshinImpact");
        });
        toggle.Click+=async (_,_)=>{var skin=Selected;if(skin==null)return;
            await Run(toggle,Locale.Text("wardrobeWindow.ApplyingSkinsAndVerifyingFiles"),()=>{var inst=new Installation(game,library);
                using var gate=outfits.Lock();
                bool on=inst.Current().Enabled.GetValueOrDefault(skin.Character)==skin.Id;
                Apply(on?"disable":"enable",skin.Id);return Locale.Text(on?"wardrobeWindow.Disabled":"wardrobeWindow.Enabled", skin.Title);});};
        confirmRemoval??=question=>MessageBox.Show(this,question,Locale.Text("wardrobeWindow.DeleteSkin"),MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
        remove.Click+=async (_,_)=>{if(!picking && Selected is {} skin)await RemoveCards([skin],confirmRemoval,remove);};
        deleteMarked.Click+=async (_,_)=>await RemoveCards(MarkedCards(),confirmRemoval,deleteMarked);
        restore.Click+=async (_,_)=>{
            bool pending;try{pending=new Installation(game,library).Pending;}catch(Exception ex){ShowError(ex);return;}
            if(!pending && MessageBox.Show(this,Locale.Text("wardrobeWindow.DisableAllActiveSkinsAndRestoreTheOriginal"),
                Locale.Text("wardrobeWindow.DisableAllOutfits"),MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            await Run(restore,Locale.Text("wardrobeWindow.VerifyingBackups"),()=>{Apply(pending?"recover":"reset","-");return pending?Locale.Text("wardrobeWindow.TheInterruptedChangeHasBeenCompleted"):Locale.Text("wardrobeWindow.OriginalResourcesRestored");});};
        bool draining=false;
        FormClosing+=async (_,e)=>{
            if(cancelPage!=null && e.CloseReason!=CloseReason.WindowsShutDown){
                e.Cancel=true;closeAfterEditor=true;cancelPage();return;
            }
            if(busy){e.Cancel=true;ShowNotice(Locale.Text("wardrobeWindow.WaitForTheFileOperationToFinish"));return;}
            var jobs=PreviewsReady();
            if(jobs.IsCompleted || e.CloseReason==CloseReason.WindowsShutDown)return;
            e.Cancel=true;
            if(draining)return;
            draining=true;Enabled=false;StopPreviews();
            try{await jobs;}finally{if(!IsDisposed)BeginInvoke(Close);}
        };
        Shown+=(_,_)=>Report(()=>{RefreshSkins();ShowOverview();activityTimer.Start();});
        Activated+=(_,_)=>CheckGameActivity();
        activityTimer.Tick+=(_,_)=>{if(ActiveForm==this)CheckGameActivity();};
    }
    Button BuildLanguageMenu() {
        var button=Button(Locale.Text("language.menu"));
        button.Anchor=AnchorStyles.Right;
        string filter=Locale.FileFilter("language.json", "*.json");
        languageMenu.Items.Add(Locale.Text("language.load"),null,(_,_)=>{
            if(!CanChangeLanguage())return;
            using var dialog=new OpenFileDialog{Filter=filter,Title=Locale.Text("language.load")};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            try {Locale.Install(dialog.FileName,library.Root);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException){
                MessageBox.Show(this,Locale.Text("language.invalid",e.Message),button.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);return;
            }
            LanguageChanged=true;Close();
        });
        languageMenu.Items.Add(Locale.Text("language.template"),null,(_,_)=>Report(()=>{
            using var dialog=new SaveFileDialog{Filter=filter,FileName="en.json",DefaultExt="json",Title=Locale.Text("language.template")};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            Locale.SaveEnglish(dialog.FileName);ShowNotice(Locale.Text("language.saved"));
        }));
        languageMenu.Items.Add(Locale.Text("language.reset"),null,(_,_)=>Report(()=>{
            if(!CanChangeLanguage())return;
            Locale.UseEnglish(library.Root);LanguageChanged=true;Close();
        }));
        button.ContextMenuStrip=languageMenu;
        button.Click+=(_,_)=>languageMenu.Show(button,new Point(0,button.Height));
        return button;
    }
    bool CanChangeLanguage() {
        if(!busy && cancelPage==null && !picking)return true;
        ShowNotice(Locale.Text("language.editor"));return false;
    }
    async Task PickFile(string filter=null){
        using var dlg=new OpenFileDialog{Filter=filter??Locale.FileFilter("wardrobeWindow.OutfitArchivesAndTextures", "*.zip;*.7z;*.rar;*.dds"),Title=Locale.Text("wardrobeWindow.ImportOutfit2")};
        if(dlg.ShowDialog(this)==DialogResult.OK)await Import(dlg.FileName);
    }
    void ShowNotice(string message){
        status.Text=message;hints.SetToolTip(status,message);footerBar.Visible=true;TimeNotice();
    }
    void TimeNotice(){
        noticeTimer.Stop();
        if(busy || !footerBar.Visible)return;
        int words=status.Text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).Length;
        noticeTimer.Interval=Math.Clamp(3000+words*450,6000,30000);noticeTimer.Start();
    }
    void CheckGameActivity(){
        if(!gameReady || busy || !Enabled)return;
        bool now=gameIsRunning();
        if(now==running)return;
        running=now;Describe();ShowOverview();
    }
    string Preference=>Path.Combine(library.Root,"game.json");
    bool ChooseGame(){
        using var dlg=new FolderBrowserDialog{Description=Locale.Text("wardrobeWindow.ChooseTheGameFolderContainingGenshinimpactExe"),UseDescriptionForTitle=true,
            InitialDirectory=Directory.Exists(game)?game:"",ShowNewFolderButton=false};
        if(dlg.ShowDialog(this)!=DialogResult.OK)return false;
        var path=Files.Game(dlg.SelectedPath,false);Files.Save(Preference,path);game=path;
        RefreshSkins();ShowOverview();return true;
    }
    internal static string DroppedSource(IDataObject data){
        if(data?.GetData(DataFormats.FileDrop) is not string[] {Length:1} files)return null;
        string path=files[0];
        return Directory.Exists(path) || File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar" or ".7z" or ".dds" ? path:null;
    }
    void ShowOverview(){
        ShowNotice(pending && running?Locale.Text("wardrobeWindow.CloseTheGameAndSelectRestoreToFinish"):
            pending?Locale.Text("wardrobeWindow.TheOutfitChangeWasInterruptedSelectRestoreTo"):
            !gameReady?Locale.Text("wardrobeWindow.SelectYourGenshinImpactInstallationToImportOutfits"):
            running?Locale.Text("wardrobeWindow.TheGameIsRunningYouCanAddOutfits"):
            installed.Enabled.Count==0?Locale.Text("wardrobeWindow.TheGameWillStartWithTheOriginalOutfits"):Locale.Text("wardrobeWindow.OutfitsEnabledInGame", installed.Enabled.Count));
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key){
        if(picking && !busy && key==Keys.Escape){SetPicking(false);return true;}
        if(!busy && key==(Keys.Control|Keys.F)){search.Focus();search.SelectAll();return true;}
        if(import.Enabled && key==(Keys.Control|Keys.O)){_=PickFile();return true;}
        if(key==Keys.Escape && search.Focused && search.TextLength>0){search.Clear();return true;}
        return base.ProcessCmdKey(ref msg,key);
    }
    Skin Selected {
        get {
            if(list.SelectedItems.Count>0)return (Skin)list.SelectedItems[0].Tag;
            if(!picking || list.Items.Count==0)return null;
            var row=lastSelection!=null?tileRows.GetValueOrDefault(lastSelection):null;
            return (Skin)(row??list.Items[0]).Tag;
        }
    }
    void RefreshSkins(string select=null) {
        var previous=select??Selected?.Id;
        gameReady=!string.IsNullOrWhiteSpace(game) && File.Exists(Path.Combine(game,"GenshinImpact.exe"));
        running=gameReady && gameIsRunning();
        var installation=gameReady?new Installation(game,library):null;
        hints.SetToolTip(choose,gameReady?game:Locale.Text("wardrobeWindow.SelectTheFolderContainingGenshinimpactExe"));
        installed=installation?.Current()??Installed.Empty();pending=installation?.Pending??false;
        skins=outfits.Cards(library.List(),installed);
        favorites=outfits.Favorites();
        filtering=true;
        try {
            var character=(characterFilter.SelectedItem as CharacterFilter)?.Id;
            characterFilter.Items.Clear();characterFilter.Items.Add(new CharacterFilter(null,Locale.Text("wardrobeWindow.AllCharacters")));
            foreach(var id in skins.Select(s=>s.Character).Distinct().OrderBy(Files.Label))characterFilter.Items.Add(new CharacterFilter(id,Files.Label(id)));
            characterFilter.SelectedItem=characterFilter.Items.Cast<CharacterFilter>().FirstOrDefault(f=>f.Id==character)??characterFilter.Items[0];
            if(select!=null && skins.Find(s=>s.Id==select) is {} added && !Matches(added)){
                if(character!=null && character!=added.Character)characterFilter.SelectedIndex=0;
                if(!MatchesSearch(added))search.Clear();
                if(installed.Enabled.GetValueOrDefault(added.Character)!=added.Id)activeOnly.Checked=false;
                if(!IsFavorite(added))favoritesOnly.Checked=false;
            }
        } finally {filtering=false;}
        ApplyFilters(previous);
    }
    void Describe(){
        var skin=Selected;
        bool available=!busy && !pending;
        play.Text=running?Locale.Text("wardrobeWindow.GameRunning"):Locale.Text("wardrobeWindow.LaunchGame");
        play.Enabled=available && gameReady && !running;import.Enabled=available;choose.Enabled=catalog.Enabled=!busy;
        choose.Text=gameReady?Locale.Text("wardrobeWindow.ChangeGameFolder"):Locale.Text("wardrobeWindow.SelectGameFolder");
        restore.Visible=pending || installed.Enabled.Count>0;restore.Enabled=!busy && gameReady && !running;
        restore.Text=pending?Locale.Text("wardrobeWindow.Restore"):Locale.Text("wardrobeWindow.DisableAll");
        hints.SetToolTip(restore,pending?Locale.Text("wardrobeWindow.FinishTheInterruptedChangeToTheGameFiles"):Locale.Text("wardrobeWindow.RestoreTheOriginalOutfitsForAllCharacters"));
        DescribeSelection(skin);
        customize.Visible=!picking && skin?.OutfitId!=null;customize.Enabled=available && gameReady;
        customize.Text=skin?.Recipe?.Options.Count==0 && ModelForms.For(skin.Character)==null?Locale.Text("wardrobeWindow.Properties"):Locale.Text("wardrobeWindow.Customize");
        importNotes.Visible=!picking && skin?.ImportNotes is {Length:>0};
        importNotes.Enabled=!busy;
        toggle.Visible=remove.Visible=!picking && skin!=null;
        title.Text=skin?.Title??"";SelectPreview(skin);
        stage.Parent.Visible=skin!=null;emptyPane.Visible=skin==null;
        if(skin==null){SizeCostumeActions(null);toggle.Enabled=remove.Enabled=false;
            emptyAction.Enabled=!busy && (skins.Count>0 || !pending || !running);
            (emptyTitle.Text,emptyDetail.Text,emptyAction.Text)=list.Items.Count>0?(Locale.Text("outfitStage.ChooseAnOutfit"),Locale.Text("wardrobeWindow.SelectAnOutfitInTheListToSee"),Locale.Text("wardrobeWindow.SelectFromList")):
                skins.Count>0?(Locale.Text("wardrobeWindow.NoOutfitsFound"),"",Locale.Text("wardrobeGallery.ClearFilters")):
                pending?(Locale.Text("wardrobeWindow.TheChangeWasInterrupted"),running?Locale.Text("wardrobeWindow.CloseTheGameToRestoreItsFiles"):Locale.Text("wardrobeWindow.FinishRestoringTheGameFilesToAddOutfits"),Locale.Text("wardrobeWindow.Restore")):
                !gameReady?(Locale.Text("wardrobeWindow.ConnectGenshinImpact"),Locale.Text("wardrobeWindow.SelectTheFolderContainingGenshinimpactExeToAdd"),Locale.Text("wardrobeWindow.SelectGameFolder")):
                (Locale.Text("wardrobeWindow.AddYourFirstOutfit"),Locale.Text("wardrobeWindow.DragAnOutfitArchiveHereOrChooseOne"),Locale.Text("wardrobeWindow.ChooseFile"));
            emptyDetail.Visible=emptyDetail.Text.Length>0;return;}
        lastSelection=skin.Id;hints.SetToolTip(title,skin.Title);
        string active=installed.Enabled.GetValueOrDefault(skin.Character);bool on=active==skin.Id;
        toggle.Text=on?Locale.Text("wardrobeWindow.Disable"):Locale.Text("wardrobeWindow.Enable");toggle.Enabled=available && gameReady && !running;
        SizeCostumeActions(skin);
        remove.Enabled=available && gameReady && !(running && on);
        string current=skins.Find(s=>s.Id==active)?.Title;
        details.Text=Files.Label(skin.Character)+"   ·   "+(on?Locale.Text("wardrobeWindow.EnabledInGame"):current!=null?Locale.Text("wardrobeWindow.CurrentlyInGame", current):Locale.Text("wardrobeWindow.OriginalOutfitInGame"));
        if(pending)details.Text=Locale.Text("wardrobeWindow.ThePreviousChangeWasInterruptedSelectRestore");
        else if(!gameReady)details.Text=Locale.Text("wardrobeWindow.SelectGameFolder2", Files.Label(skin.Character));
        hints.SetToolTip(details,details.Text);
    }
    internal Task Import(string source)=>OpenBuilder(source,null);
    internal async Task EditOutfit(string id){
        try{
            var card=outfits.Read(id)??throw new IOException(Locale.Text("wardrobeWindow.ThisOutfitIsNoLongerInTheWardrobe"));
            await OpenBuilder(null,library.Get(card.Current));
        }catch(Exception ex){ShowError(ex);}
    }
    internal async Task OpenBuilder(string source,Skin selected) {
        if(busy || pending)return;
        try{if(!gameReady && !ChooseGame())return;Files.Game(game);}
        catch(Exception ex){ShowError(ex);return;}
        string select=null;
        var originalSkin=Selected;var originalScene=scene;var originalCamera=stage.Camera;
        bool sameCard=selected!=null && selected.OutfitId==originalSkin?.OutfitId;
        await RunUi(selected==null?import:customize,Locale.Text("wardrobeWindow.ReadingOutfitResources"),async ()=>{
            var scratch=Directory.CreateDirectory(Files.Beneath(library.Root,".builder-"+Guid.NewGuid().ToString("N")));
            try {
                OutfitCard card=null;OutfitPackage package;
                Slot manual=null;string preferred=null;
                if(selected==null){
                    if(File.Exists(source) && Path.GetExtension(source).Equals(".dds",StringComparison.OrdinalIgnoreCase) &&
                        Profile.NamedSlots(Path.GetFileNameWithoutExtension(source)).Length!=1){
                        using var picker=new SlotPicker();if(!await PickOnShelf(picker)){ShowOverview();return;}manual=picker.Chosen;
                    }
                    package=await Task.Run(()=>OutfitPackage.Capture(source,scratch.FullName));
                }else{
                    card=outfits.Read(selected.OutfitId)??throw new IOException(Locale.Text("wardrobeWindow.TheOutfitEditorDataIsMissingImportThe"));
                    if(card.Manual!=null)manual=Profile.ByName[card.Manual];
                    preferred=card.Preferred;package=await Task.Run(()=>outfits.Open(card));
                }
                using var input=await Task.Run(()=>new ImportSource(package.Path,manual,game));
                if(preferred==null && input.Ambiguous.Count>0){
                    using var picker=new CostumePicker(input.Ambiguous);
                    if(!await PickOnShelf(picker)){ShowOverview();return;}
                    preferred=picker.Selected;
                }
                if(preferred!=null)await Task.Run(()=>input.Resolve(preferred));
                if(input.Choices.Count==0)throw new IOException(input.Unavailable());
                var characters=input.Choices.Select(c=>c.Slot.Character).Distinct().Order().ToArray();
                string character=card?.Character??characters[0];
                if(card==null && characters.Length>1){
                    using var picker=new CostumePicker(characters,true);
                    if(!await PickOnShelf(picker)){ShowOverview();return;}character=picker.Selected;
                }
                string id=card?.Id??package.Key(character,preferred,manual?.Name);
                card??=outfits.Read(id);
                var inst=new Installation(game,library);
                if(card!=null && selected==null){
                    string enabled=inst.Current().Enabled.GetValueOrDefault(character);
                    selected=enabled==null?null:library.Get(enabled);
                    if(selected?.OutfitId!=id)selected=outfits.Snapshot(card.Current);
                }
                using var session=new BuilderSession(package,character,preferred,manual,card,selected?.Recipe,game,new(scratch.FullName),outfits.PreviewFolder(id));
                bool savedLooks=false;
                Task<OutfitCard> SaveOutfit(string title,LookRecipe recipe,SavedLook[] saved)=>Task.Run(()=>
                    outfits.Save(card,id,package,preferred,manual?.Name,title,saved,recipe,session.Scratch,session.Prepared,inst,key=>Apply("enable",key)));
                async Task SaveLooks(string title,LookRecipe recipe,SavedLook[] saved){
                    if(card==null){
                        card=await SaveOutfit(title,recipe,saved);
                        session.MarkPublished(library);
                    }else card=await Task.Run(()=>outfits.SaveLooks(card,saved));
                    select=card.Current;savedLooks=true;
                }
                bool editing=card!=null;
                bool active=selected!=null && inst.Current().Enabled.GetValueOrDefault(character)==selected.Id;
                using var review=new ImportDialog(input,session,SaveLooks,active,stage);
                if(!sameCard)stage.ClearScene(Locale.Text("outfitStage.PreparingPreview"));
                title.Text=card?.Title??package.Title;details.Text=Locale.Text("wardrobeWindow.FittingRoom", Files.Label(character));
                if(await ShowOnShelf(review,review.Finished,()=>review.EndEditing(DialogResult.Cancel))!=DialogResult.OK){
                    ShowNotice(savedLooks?(editing?Locale.Text("wardrobeWindow.ChangesToYourSavedLooksHaveBeenSaved"):Locale.Text("wardrobeWindow.OutfitAndItsLookWereSavedSelectEnable", card.Title)):
                        editing?Locale.Text("wardrobeWindow.EditingFinishedWithoutChanges"):Locale.Text("wardrobeWindow.AddingTheOutfitWasCanceled"));return;
                }
                ShowNotice(Locale.Text("wardrobeWindow.SavingLook"));
                var result=await SaveOutfit(review.SkinTitle,review.Recipe,review.Saved);
                select=result.Current;ShowNotice(active?Locale.Text("wardrobeWindow.SavedTheOutfitIsEnabledInGame", result.Title):
                    Locale.Text("wardrobeWindow.SelectEnableToUseItInGame", (editing?Locale.Text("wardrobeWindow.Saved"):Locale.Text("wardrobeWindow.Added")), result.Title));
            }finally{
                if(select==null && originalScene!=null){
                    stage.ClearScene("");stage.RestoreCamera(originalCamera);stage.SetScene(originalScene);
                }else if(select!=null){
                    cameraAfterSave=(select,stage.Camera);previewId=null;
                }else {previewId=null;stage.ClearScene("");}
                if(scratch.Exists)scratch.Delete(true);
            }
        },()=>select,()=>select!=null);
    }
    void Apply(string action,string id){
        var inst=new Installation(game,library);
        try{inst.Apply(action,id);}catch(UnauthorizedAccessException){
            var psi=new ProcessStartInfo(Environment.ProcessPath){Verb="runas",UseShellExecute=true};
            foreach(var a in new[]{"--apply",game,library.Root,action,id})psi.ArgumentList.Add(a);
            using var child=Process.Start(psi);child.WaitForExit();
            if(child.ExitCode!=0)throw new IOException(Locale.Text("wardrobeWindow.ChangeIncompleteCheckTheInstallerSMessage"));
        }
    }
    Task Run(Button action,string message,Func<string> work)=>RunUi(action,message,async ()=>ShowNotice(await Task.Run(work)));
    async Task RunUi(Button action,string message,Func<Task> work,Func<string> selection=null,Func<bool> refresh=null){
        if(busy)return;busy=true;var button=(WardrobeButton)action;button.Loading=true;Describe();progress.Visible=true;ShowNotice(message);
        list.Enabled=search.Enabled=characterFilter.Enabled=activeOnly.Enabled=favoritesOnly.Enabled=clearFilters.Enabled=false;StopPreviews();
        try{await PreviewsReady();await work();}
        catch(System.ComponentModel.Win32Exception ex)when(ex.NativeErrorCode==1223){ShowNotice(Locale.Text("wardrobeWindow.WindowsPermissionWasCanceledCheckTheOutfitS"));}
        catch(Exception ex){ShowError(ex);}
        finally{busy=false;button.Loading=false;progress.Visible=false;list.Enabled=search.Enabled=characterFilter.Enabled=activeOnly.Enabled=favoritesOnly.Enabled=clearFilters.Enabled=true;
            Report(()=>{if(refresh?.Invoke()!=false)RefreshSkins(selection?.Invoke());else {Describe();QueueThumbnails();}if(pending)ShowOverview();});TimeNotice();
            if(closeAfterEditor && !IsDisposed){closeAfterEditor=false;BeginInvoke(Close);}}
    }
    void Report(Action action){try{action();}catch(Exception ex){ShowError(ex);}}
    void ShowError(Exception ex){ShowNotice(ex.Message);MessageBox.Show(this,ex.Message,Locale.Text("program.WardrobeActionIncomplete"),MessageBoxButtons.OK,MessageBoxIcon.Warning);}
}

internal sealed class SupportedCharacters : Form {
    internal SupportedCharacters() {
        Text=Locale.Text("wardrobeWindow.SupportedCharacters");Size=new Size(440,520);MinimumSize=new Size(320,300);
        StartPosition=FormStartPosition.CenterParent;Padding=new Padding(12);Font=new Font("Segoe UI",10);
        var filter=new TextBox{PlaceholderText=Locale.Text("wardrobeWindow.SearchByName"),AccessibleName=Locale.Text("wardrobeWindow.SearchCharacters")};
        var search=WardrobeWindow.SearchField(filter);search.Dock=DockStyle.Top;
        var list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false,AccessibleName=Text};
        var footer=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=2};
        footer.ColumnStyles.Add(new(SizeType.Percent,100));footer.ColumnStyles.Add(new(SizeType.AutoSize));
        var count=new Label{AutoSize=true,Anchor=AnchorStyles.Left};var close=WardrobeWindow.Button(Locale.Text("importDialog.Close"));close.DialogResult=DialogResult.Cancel;
        footer.Controls.Add(count);footer.Controls.Add(close);CancelButton=close;
        using var data=typeof(SupportedCharacters).Assembly.GetManifestResourceStream("character-names.json");
        var names=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(data);
        var entries=Profile.Current.Targets.Select(s=>s.Character).Distinct()
            .GroupBy(id=>names.GetValueOrDefault(id)??Files.Label(id),StringComparer.OrdinalIgnoreCase)
            .OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase)
            .Select(g=>(Name:g.Key,Terms:g.Append(g.Key.Replace(" ","")).ToArray())).ToArray();
        void RefreshList(){
            var query=filter.Text.Trim().Replace(" ","");
            list.BeginUpdate();list.Items.Clear();
            list.Items.AddRange(entries.Where(e=>e.Terms.Any(term=>term.Contains(query,StringComparison.OrdinalIgnoreCase))).Select(e=>e.Name).ToArray());
            list.EndUpdate();
            count.Text=list.Items.Count==0?Locale.Text("wardrobeWindow.NoCharactersFound"):Locale.Text("wardrobeWindow.Characters", list.Items.Count);
        }
        Controls.Add(list);Controls.Add(footer);Controls.Add(search);
        filter.TextChanged+=(_,_)=>RefreshList();RefreshList();ActiveControl=filter;
    }
}

internal sealed class SlotPicker : Form {
    static string TargetLabel(Slot slot){
        string s=slot.Name.Split("_Tex_")[^1];
        if(slot.Binding is {} binding){
            string group=binding.Material.Split("_Mat_")[^1];
            string role=binding.Property switch {"_MainTex"=>"Diffuse","_LightMapTex"=>"Lightmap",_=>"Normalmap"};
            s=group+"_"+role;
        }
        string part=s.Split('_')[0],kind=s[(s.IndexOf('_')+1)..];
        part=part.ToLowerInvariant() switch {"body"=>Locale.Text("wardrobeWindow.Clothing"),"dress"=>Locale.Text("wardrobeWindow.Outfit"),"hair"=>Locale.Text("wardrobeWindow.Hair"),"effecthair"=>Locale.Text("wardrobeWindow.HairStrands"),"face"=>Locale.Text("wardrobeWindow.Face"),_=>part};
        kind=kind.ToLowerInvariant() switch {"diffuse"=>Locale.Text("wardrobeWindow.Color"),"lightmap"=>Locale.Text("wardrobeWindow.Lighting"),"normalmap"=>Locale.Text("wardrobeWindow.SurfaceDetail"),_=>kind};
        return part+" · "+kind;
    }
    readonly ComboBox slots=new(){Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=Locale.Text("wardrobeWindow.OutfitPart")};
    internal Slot Chosen => slots.SelectedItem as Slot;
    internal SlotPicker() {
        Text=Locale.Text("wardrobeWindow.WhereShouldThisTextureBeApplied");ClientSize=new Size(490,245);MinimumSize=Size;StartPosition=FormStartPosition.CenterParent;Padding=new Padding(14);Font=new Font("Segoe UI",10);
        var targets=Profile.Current.Targets.Where(t=>t.Aliases.Length>0).ToLookup(t=>t.Character);
        var characters=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=Locale.Text("importLooks.Character"),FormattingEnabled=true,
            AutoCompleteSource=AutoCompleteSource.ListItems,AutoCompleteMode=AutoCompleteMode.SuggestAppend};
        characters.Format+=(_,e)=>e.Value=Files.Label((string)e.ListItem);
        characters.Items.AddRange(targets.Select(g=>g.Key).OrderBy(Files.Label).ToArray());
        var fields=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1};fields.ColumnStyles.Add(new(SizeType.Percent,100));
        fields.Controls.Add(new Label{Text=Locale.Text("wardrobeWindow.TheFilenameDoesNotIdentifyWhichTextureIt"),AutoSize=true,Margin=new Padding(2,0,2,12)});
        fields.Controls.Add(new Label{Text=Locale.Text("importLooks.Character"),AutoSize=true});fields.Controls.Add(characters);
        fields.Controls.Add(new Label{Text=Locale.Text("wardrobeWindow.OutfitPartAndTextureType"),AutoSize=true});fields.Controls.Add(slots);
        var ok=WardrobeWindow.Button(Locale.Text("wardrobeWindow.Select"));ok.DialogResult=DialogResult.OK;ok.Enabled=false;
        var cancel=WardrobeWindow.Button(Locale.Text("importDialog.Cancel"));cancel.DialogResult=DialogResult.Cancel;
        var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};footer.Controls.AddRange([ok,cancel]);
        slots.Enabled=false;slots.FormattingEnabled=true;
        slots.Format+=(_,e)=>{var slot=(Slot)e.ListItem;var label=TargetLabel(slot);
            e.Value=targets[slot.Character].Count(s=>TargetLabel(s)==label)>1?label+" · "+slot.Name:label;};
        characters.SelectedIndexChanged+=(_,_)=>{
            slots.Items.Clear();ok.Enabled=false;
            slots.Items.AddRange(targets[(string)characters.SelectedItem].OrderBy(TargetLabel).ToArray());slots.Enabled=slots.Items.Count>0;
        };
        slots.SelectedIndexChanged+=(_,_)=>ok.Enabled=Chosen!=null;
        Controls.Add(fields);Controls.Add(footer);AcceptButton=ok;CancelButton=cancel;ActiveControl=characters;
    }
}

internal sealed class CostumePicker : Form {
    readonly ListBox items=new(){Dock=DockStyle.Fill};
    internal string Selected=>(string)items.SelectedItem;
    internal CostumePicker(IEnumerable<string> candidates,bool character=false) {
        Text=character?Locale.Text("wardrobeWindow.ChooseCharacter"):Locale.Text("wardrobeWindow.WhichOutfitShouldBeReplaced");Width=490;Height=300;Padding=new Padding(12);StartPosition=FormStartPosition.CenterParent;
        var label=new Label{Text=character?Locale.Text("wardrobeWindow.ChooseACharacterForThisCard"):Locale.Text("wardrobeWindow.ChooseTheOutfitTheCharacterWearsInThe"),Dock=DockStyle.Top,Height=44};
        items.FormattingEnabled=true;
        items.Format+=(_,e)=>e.Value=character?Files.Label((string)e.ListItem):OutfitLabel((string)e.ListItem);
        items.Items.AddRange(candidates.OrderBy(Files.Label).ToArray());items.SelectedIndex=0;
        var ok=WardrobeWindow.Button(Locale.Text("wardrobeWindow.Select"));ok.DialogResult=DialogResult.OK;
        var cancel=WardrobeWindow.Button(Locale.Text("importDialog.Cancel"));cancel.DialogResult=DialogResult.Cancel;
        var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};footer.Controls.AddRange([ok,cancel]);
        Controls.Add(items);Controls.Add(label);Controls.Add(footer);AcceptButton=ok;CancelButton=cancel;
    }
    static string OutfitLabel(string id)=>id switch {
        "Jean"=>Locale.Text("wardrobeWindow.JeanFavonianDevotion"),"JeanCN"=>Locale.Text("wardrobeWindow.JeanGunnhildrSLegacy"),
        "Amber"=>Locale.Text("wardrobeWindow.Amber5StarOutrider"),"AmberCN"=>Locale.Text("wardrobeWindow.Amber100Outrider"),
        "Mona"=>Locale.Text("wardrobeWindow.MonaFlowingFate"),"MonaCN"=>Locale.Text("wardrobeWindow.MonaPactOfStarsAndMoon"),
        "Rosaria"=>Locale.Text("wardrobeWindow.RosariaExecutorSThorns"),"RosariaCN"=>Locale.Text("wardrobeWindow.RosariaToTheChurchSFreeSpirit"),
        _=>Files.Label(id)};
}

