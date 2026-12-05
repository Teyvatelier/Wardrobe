namespace SkinSwitchNative;

internal sealed partial class WardrobeWindow {
    sealed class CostumeList : ListView {
        internal event Action ViewportChanged;
        internal CostumeList(){DoubleBuffered=true;}
        protected override void WndProc(ref Message m) {
            base.WndProc(ref m);
            // Native scrolling, wheel, keyboard navigation, and LVM_ENSUREVISIBLE.
            if(m.Msg is 0x114 or 0x115 or 0x20A or 0x20E or 0x100 or 0x1013)ViewportChanged?.Invoke();
        }
    }
    sealed record CharacterFilter(string Id,string Label){public override string ToString()=>Label;}
    readonly TextBox search=new(){Dock=DockStyle.Fill,PlaceholderText=Locale.Text("wardrobeGallery.FindAnOutfit"),AccessibleName=Locale.Text("wardrobeGallery.SearchOutfits")};
    readonly ComboBox characterFilter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=Locale.Text("importLooks.Character")};
    readonly CheckBox activeOnly=new(){Text=Locale.Text("wardrobeGallery.Enabled"),AutoSize=true,Anchor=AnchorStyles.Left};
    readonly LinkLabel clearFilters=new(){Text=Locale.Text("wardrobeGallery.ClearFilters"),AccessibleName=Locale.Text("wardrobeGallery.ClearFilters"),LinkColor=Ink,AutoSize=true,Anchor=AnchorStyles.Left,Visible=false};
    readonly Dictionary<string,int> savedPortraits=[];
    readonly Dictionary<string,ListViewItem> tileRows=[];
    readonly PreviewMaterials materials=new();
    bool tileOrderChanged;
    string tileGame;
    readonly Label total=new(){AutoSize=true,Anchor=AnchorStyles.Left,ForeColor=Ink};
    readonly Label title=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.BottomLeft,AutoEllipsis=true,UseMnemonic=false,Font=new Font("Georgia",18)};
    readonly OutfitStage stage=new();
    readonly ImageList portraits=new(){ImageSize=new Size(70,86),ColorDepth=ColorDepth.Depth32Bit};
    readonly Button resetCamera=Button(Locale.Text("wardrobeGallery.FullBody"));
    readonly Panel libraryPane=new(){Dock=DockStyle.Fill,Margin=new Padding(0,0,10,0)};
    readonly FlowLayoutPanel costumeActions=new(){Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new Padding(0,4,0,0)};
    readonly RowStyle actionRow=new(SizeType.Absolute);
    Control libraryContents;
    internal ImportDialog Editor=>libraryPane.Controls.OfType<ImportDialog>().FirstOrDefault();
    Action cancelPage;
    bool closeAfterEditor;
    (string Id,PreviewCamera Camera)? cameraAfterSave;

    async Task<DialogResult> ShowOnShelf(Form page,Task<DialogResult> result,Action cancel){
        page.TopLevel=false;page.FormBorderStyle=FormBorderStyle.None;page.MinimumSize=Size.Empty;page.Dock=DockStyle.Fill;
        cancelPage=cancel;libraryContents.Visible=false;favorite.Visible=false;
        stage.Parent.Visible=true;emptyPane.Visible=false;
        progress.Visible=false;footerBar.Visible=false;((WardrobeButton)import).Loading=false;
        libraryPane.Controls.Add(page);
        try{page.Show();page.BringToFront();page.Select();return await result;}
        finally{
            cancelPage=null;page.Hide();libraryPane.Controls.Remove(page);
            libraryContents.Visible=true;progress.Visible=true;
        }
    }
    async Task<bool> PickOnShelf(Form page){
        var completion=new TaskCompletionSource<DialogResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        ((Button)page.AcceptButton).Click+=(_,_)=>completion.TrySetResult(DialogResult.OK);
        ((Button)page.CancelButton).Click+=(_,_)=>completion.TrySetResult(DialogResult.Cancel);
        title.Text=page.Text;details.Text=Locale.Text("wardrobeGallery.ImportOutfit");stage.ClearScene(Locale.Text("wardrobeGallery.SelectAnOptionOnTheLeftToTry"));
        return await ShowOnShelf(page,completion.Task,()=>completion.TrySetResult(DialogResult.Cancel))==DialogResult.OK;
    }
    readonly Panel emptyPane=new(){Dock=DockStyle.Fill,BackColor=Color.FromArgb(228,238,231),Margin=Padding.Empty};
    readonly Label emptyTitle=new(){AutoSize=true,Font=new Font("Georgia",19),Margin=new Padding(0,0,0,10)};
    readonly Label emptyDetail=new(){AutoSize=true,Margin=new Padding(0,0,0,16)};
    readonly Button emptyAction=Button(Locale.Text("wardrobeGallery.AddOutfit"));
    List<Skin> skins=[];
    Installed installed=Installed.Empty();
    bool filtering,pending;
    string previewId,previewGame,lastSelection;
    PreviewScene scene;
    CancellationTokenSource displayWork,tileWork;
    readonly HashSet<Task> previewJobs=[];
    internal async Task PreviewsReady(){await Task.WhenAll(previewJobs.ToArray());await stage.FrameReady;}
    async void Track(Task job) {
        previewJobs.Add(job);
        try {await job;}
        catch(Exception ex){if(!IsDisposed)ShowNotice(Locale.Text("wardrobeGallery.ThumbnailError", ex.Message));}
        finally {previewJobs.Remove(job);}
    }
    void StopPreviews(){displayWork?.Cancel();tileWork?.Cancel();}

    internal static TableLayoutPanel SearchField(TextBox input){
        var field=new TableLayoutPanel{ColumnCount=2,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Dock=DockStyle.Fill,Margin=new Padding(3),Padding=new Padding(4,0,0,0),
            BackColor=Color.White,BorderStyle=BorderStyle.FixedSingle};
        field.ColumnStyles.Add(new(SizeType.Percent,100));field.ColumnStyles.Add(new(SizeType.AutoSize));
        input.BorderStyle=BorderStyle.None;input.Dock=DockStyle.None;input.Anchor=AnchorStyles.Left|AnchorStyles.Right;input.Margin=Padding.Empty;
        var clear=new Button{Text="×",AccessibleName=Locale.Text("wardrobeGallery.ClearSearch"),FlatStyle=FlatStyle.Flat,Width=25,Anchor=AnchorStyles.Top|AnchorStyles.Bottom,
            Padding=Padding.Empty,Margin=Padding.Empty,ForeColor=Ink,BackColor=Color.White,Visible=input.TextLength>0};
        clear.FlatAppearance.BorderSize=0;clear.Click+=(_,_)=>{input.Clear();input.Focus();};
        input.TextChanged+=(_,_)=>clear.Visible=input.TextLength>0;input.EnabledChanged+=(_,_)=>clear.Enabled=input.Enabled;
        input.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape && input.TextLength>0){input.Clear();e.SuppressKeyPress=true;}};
        void SetHeight(){field.MinimumSize=field.MaximumSize=new Size(0,input.Font.Height+field.LogicalToDeviceUnits(7));}
        input.FontChanged+=(_,_)=>SetHeight();SetHeight();field.Controls.Add(input);field.Controls.Add(clear);return field;
    }
    Control BuildGallery(){
        var gallery=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new Padding(16,4,16,10),ColumnCount=2,RowCount=1};
        gallery.ColumnStyles.Add(new(SizeType.Percent,38));gallery.ColumnStyles.Add(new(SizeType.Percent,62));
        var shelf=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.White,ColumnCount=1,RowCount=5,Padding=new Padding(12,8,8,6),Margin=Padding.Empty};
        shelf.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<3;i++)shelf.RowStyles.Add(new(SizeType.AutoSize));
        shelf.RowStyles.Add(new(SizeType.Percent,100));
        var shelfHeader=Header(shelfTitle,pickCards);
        shelf.Controls.Add(shelfHeader,0,0);
        var filters=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,Margin=Padding.Empty,ColumnCount=2};
        filters.ColumnStyles.Add(new(SizeType.Percent,56));filters.ColumnStyles.Add(new(SizeType.Percent,44));
        filters.Controls.Add(new Label{Text=Locale.Text("wardrobeGallery.Search"),AutoSize=true},0,0);filters.Controls.Add(new Label{Text=Locale.Text("importLooks.Character"),AutoSize=true},1,0);
        filters.Controls.Add(SearchField(search),0,1);filters.Controls.Add(characterFilter,1,1);shelf.Controls.Add(filters,0,1);
        var counts=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=3,Margin=new Padding(2,2,4,4)};
        counts.ColumnStyles.Add(new(SizeType.Percent,100));counts.ColumnStyles.Add(new(SizeType.AutoSize));counts.ColumnStyles.Add(new(SizeType.AutoSize));
        counts.Controls.Add(total,0,0);counts.Controls.Add(favoritesOnly,1,0);counts.Controls.Add(activeOnly,2,0);
        counts.Controls.Add(clearFilters,0,1);counts.SetColumnSpan(clearFilters,3);shelf.Controls.Add(counts,0,2);
        ConfigureSelection();
        clearFilters.LinkClicked+=(_,_)=>ResetFilters();
        list.Margin=Padding.Empty;list.BackColor=Color.White;list.ForeColor=Ink;
        list.LargeImageList=portraits;list.ShowItemToolTips=true;
        list.DrawItem+=DrawCostume;
        list.ViewportChanged+=()=>tileOrderChanged=true;
        void SizeTiles(){
            int available=Math.Max(1,list.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-list.LogicalToDeviceUnits(18));
            int minimumColumns=available>=list.LogicalToDeviceUnits(208)?2:1;
            int columns=Math.Max(minimumColumns,available/list.LogicalToDeviceUnits(128));
            var size=new Size(Math.Max(list.LogicalToDeviceUnits(64),available/columns),list.LogicalToDeviceUnits(104)+list.Font.Height*2);
            if(list.TileSize!=size)list.TileSize=size;
            tileOrderChanged=true;
        }
        list.ClientSizeChanged+=(_,_)=>SizeTiles();list.FontChanged+=(_,_)=>SizeTiles();SizeTiles();
        using(var blank=new Bitmap(portraits.ImageSize.Width,portraits.ImageSize.Height)){
            using(var g=Graphics.FromImage(blank))g.Clear(Color.FromArgb(232,238,234));
            _=portraits.Handle;portraits.Images.Add("pending",blank);
        }
        shelf.Controls.Add(list,0,3);BuildCostumeActions(shelf);
        libraryContents=shelf;libraryPane.Controls.Add(shelf);gallery.Controls.Add(libraryPane,0,0);
        var pane=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.White,ColumnCount=1,RowCount=4,Margin=Padding.Empty,Padding=Padding.Empty};
        pane.RowStyles.Add(new(SizeType.Absolute,41));pane.RowStyles.Add(new(SizeType.Absolute,29));pane.RowStyles.Add(new(SizeType.Percent,100));pane.RowStyles.Add(new(SizeType.AutoSize));
        title.Margin=new Padding(15,0,6,0);details.Margin=new Padding(16,0,12,0);pane.Controls.Add(Header(title,favorite));pane.Controls.Add(details);pane.Controls.Add(stage);
        var camera=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new Padding(8,0,6,0),BackColor=Color.FromArgb(228,238,231)};
        camera.ColumnStyles.Add(new(SizeType.Percent,100));camera.ColumnStyles.Add(new(SizeType.AutoSize));
        resetCamera.Anchor=AnchorStyles.Left;
        resetCamera.FlatAppearance.BorderSize=0;resetCamera.BackColor=camera.BackColor;resetCamera.Padding=new Padding(5,0,5,0);
        var cameraHelp=new Button{Text="\uE897",Font=new Font("Segoe MDL2 Assets",12),Size=new Size(30,30),Anchor=AnchorStyles.Right,
            FlatStyle=FlatStyle.Flat,BackColor=camera.BackColor,ForeColor=Ink,Margin=new Padding(2),AccessibleName=Locale.Text("wardrobeGallery.CameraControls")};
        cameraHelp.FlatAppearance.BorderSize=0;
        camera.Controls.Add(resetCamera,0,0);camera.Controls.Add(cameraHelp,1,0);pane.Controls.Add(camera);
        AttachCameraHelp(cameraHelp,pane);
        resetCamera.Click+=(_,_)=>stage.ResetCamera();stage.ModelChanged+=()=>{resetCamera.Enabled=cameraHelp.Enabled=stage.Interactive;};
        resetCamera.Enabled=cameraHelp.Enabled=false;
        var host=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};host.Controls.Add(pane);host.Controls.Add(emptyPane);emptyPane.BringToFront();
        var prompt=new TableLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,ColumnCount=1,Margin=Padding.Empty};
        prompt.Controls.Add(emptyTitle);prompt.Controls.Add(emptyDetail);prompt.Controls.Add(emptyAction);emptyPane.Controls.Add(prompt);
        void CenterPrompt(){
            emptyDetail.MaximumSize=new Size(Math.Max(120,emptyPane.ClientSize.Width-60),0);
            prompt.Location=new Point(Math.Max(12,(emptyPane.ClientSize.Width-prompt.Width)/2),Math.Max(8,(emptyPane.ClientSize.Height-prompt.Height)/2));
        }
        emptyPane.Resize+=(_,_)=>CenterPrompt();prompt.SizeChanged+=(_,_)=>CenterPrompt();
        emptyAction.BackColor=Ink;emptyAction.ForeColor=Color.White;emptyAction.Margin=Padding.Empty;
        emptyAction.Click+=async (_,_)=>{
            if(list.Items.Count>0){list.Items[0].Selected=true;list.Focus();}
            else if(skins.Count>0)ResetFilters();
            else if(pending)restore.PerformClick();
            else if(!gameReady)choose.PerformClick();
            else await PickFile();
        };
        gallery.Controls.Add(host,1,0);
        search.TextChanged+=(_,_)=>ApplyFilters(Selected?.Id);characterFilter.SelectedIndexChanged+=(_,_)=>ApplyFilters(Selected?.Id);
        activeOnly.CheckedChanged+=(_,_)=>ApplyFilters(Selected?.Id);
        return gallery;
    }
    void AttachCameraHelp(Button icon,Control pane){
        string instructions=Locale.Text("wardrobeGallery.DragWithTheLeftMouseButtonToRotate");
        icon.AccessibleDescription=instructions;
        var tip=new Label{Text=instructions,AccessibleRole=AccessibleRole.ToolTip,UseMnemonic=false,
            BackColor=Ink,ForeColor=Color.White,Padding=new Padding(12,9,12,9),Visible=false};
        Controls.Add(tip);
        int HeightFor(int width){
            using var graphics=tip.CreateGraphics();
            var available=new Size(Math.Max(1,width-tip.Padding.Horizontal),int.MaxValue);
            return TextRenderer.MeasureText(graphics,instructions,tip.Font,available,TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height+tip.Padding.Vertical;
        }
        void Place(){
            int gap=LogicalToDeviceUnits(6);
            var area=Rectangle.Inflate(ClientRectangle,-gap,-gap);
            if(area.Width<1 || area.Height<1){tip.Hide();return;}
            var anchor=RectangleToClient(icon.RectangleToScreen(icon.ClientRectangle));
            int width=Math.Min(area.Width,LogicalToDeviceUnits(350));
            int height=HeightFor(width);
            if(height>area.Height){
                width=area.Width;
                height=HeightFor(width);
            }
            int x=Math.Clamp(anchor.Right-width,area.Left,area.Right-width);
            int y=anchor.Top-gap-height;
            if(y<area.Top && anchor.Bottom+gap+height<=area.Bottom)y=anchor.Bottom+gap;
            tip.Bounds=new Rectangle(x,Math.Clamp(y,area.Top,Math.Max(area.Top,area.Bottom-height)),width,height);
        }
        void ShowTip(object sender,EventArgs e){Place();tip.BringToFront();tip.Show();}
        void HideTip(object sender,EventArgs e)=>tip.Hide();
        icon.MouseEnter+=ShowTip;icon.Click+=ShowTip;
        icon.MouseLeave+=HideTip;icon.Leave+=HideTip;Deactivate+=HideTip;
        icon.VisibleChanged+=(_,_)=>{if(!icon.Visible)tip.Hide();};
        icon.EnabledChanged+=(_,_)=>{if(!icon.Enabled)tip.Hide();};
        pane.Layout+=(_,_)=>{if(tip.Visible)Place();};
        icon.LocationChanged+=(_,_)=>{if(tip.Visible)Place();};
        ClientSizeChanged+=(_,_)=>{if(tip.Visible)Place();};
    }
    void BuildCostumeActions(TableLayoutPanel shelf){
        toggle.BackColor=Ink;toggle.ForeColor=Color.White;importNotes.FlatAppearance.BorderSize=remove.FlatAppearance.BorderSize=0;
        remove.ForeColor=Color.FromArgb(135,59,48);
        Button[] single=[toggle,customize,importNotes,remove];
        foreach(var button in single){button.Padding=new Padding(4,4,4,4);button.Margin=new Padding(3,4,3,4);}
        costumeActions.Controls.AddRange(single);costumeActions.Controls.AddRange([markFavorites,deleteMarked]);
        shelf.RowStyles.Add(actionRow);shelf.Controls.Add(costumeActions,0,4);
        shelf.ClientSizeChanged+=(_,_)=>SizeCostumeActions(Selected);
        markFavorites.TextChanged+=(_,_)=>SizeCostumeActions(Selected);
        costumeActions.FontChanged+=(_,_)=>SizeCostumeActions(Selected);
        costumeActions.DpiChangedAfterParent+=(_,_)=>SizeCostumeActions(Selected);
    }
    void SizeCostumeActions(Skin skin){
        if(costumeActions.Parent is not {} shelf)return;
        int width=shelf.DisplayRectangle.Width-costumeActions.Padding.Horizontal;
        if(width<=0)return;
        int RowsHeight(params Button[] buttons){
            int used=0,rowHeight=0,totalHeight=0;
            foreach(var button in buttons){
                if(button==null)continue;
                var size=button.GetPreferredSize(Size.Empty)+button.Margin.Size;
                if(used>0 && used+size.Width>width){totalHeight+=rowHeight;used=0;rowHeight=0;}
                used+=size.Width;rowHeight=Math.Max(rowHeight,size.Height);
            }
            return totalHeight+rowHeight;
        }
        int single=RowsHeight(toggle,skin?.OutfitId!=null?customize:null,skin?.ImportNotes is {Length:>0}?importNotes:null,remove);
        int height=skin==null?0:costumeActions.Padding.Vertical+Math.Max(single,RowsHeight(markFavorites,deleteMarked));
        if(actionRow.Height!=height)actionRow.Height=height;
    }
    void DrawCostume(object sender,DrawListViewItemEventArgs e){
        if(e.Item.Tag is not Skin skin)return;
        var g=e.Graphics;
        bool worn=installed.Enabled.GetValueOrDefault(skin.Character)==skin.Id,selected=e.Item.Selected;
        int scale(int n)=>list.LogicalToDeviceUnits(n);
        using var paper=new SolidBrush(Color.White);g.FillRectangle(paper,e.Bounds);
        var card=Rectangle.Inflate(e.Bounds,-scale(4),-scale(4));
        if(card.Width<=0 || card.Height<=0)return;
        Color fill=worn?Color.FromArgb(231,241,233):selected?Color.FromArgb(252,244,225):Paper;
        using var back=new SolidBrush(fill);g.FillRectangle(back,card);
        using var outline=new Pen(Color.FromArgb(216,224,217));
        g.DrawRectangle(outline,card.X,card.Y,card.Width-1,card.Height-1);
        if(worn){
            using var stripe=new SolidBrush(Color.FromArgb(40,106,79));g.FillRectangle(stripe,card.X,card.Y,scale(4),card.Height);
        }
        if(picking?marked.Contains(OutfitShelf.CardKey(skin)):selected){
            using var edge=new Pen(Color.FromArgb(162,115,44),scale(2)){Alignment=System.Drawing.Drawing2D.PenAlignment.Inset};
            g.DrawRectangle(edge,card.X,card.Y,card.Width-1,card.Height-1);
        }
        int height=Math.Min(card.Height-list.Font.Height*2-scale(12),scale(86));
        if(height<1)return;
        int width=height*portraits.ImageSize.Width/portraits.ImageSize.Height;
        int top=card.Top+scale(5);
        if(e.Item.ImageIndex>=0)portraits.Draw(g,card.Left+(card.Width-width)/2,top,width,height,e.Item.ImageIndex);
        DrawMark(g,card,skin);
        if(worn){
            string state=Locale.Text("wardrobeGallery.InGame");
            var size=TextRenderer.MeasureText(g,state,list.Font,Size.Empty,TextFormatFlags.NoPadding);
            var badge=new Rectangle(card.Right-scale(5)-size.Width-scale(12),card.Top+scale(5),size.Width+scale(12),size.Height+scale(6));
            using var green=new SolidBrush(Color.FromArgb(34,95,72));g.FillRectangle(green,badge);
            TextRenderer.DrawText(g,state,list.Font,badge,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
        }
        var caption=Rectangle.FromLTRB(card.Left+scale(6),top+height+scale(2),card.Right-scale(6),card.Bottom-scale(4));
        TextRenderer.DrawText(g,skin.Title,list.Font,caption,Ink,TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis|
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
    }
    void ResetFilters(){
        var keep=Selected?.Id??lastSelection;filtering=true;
        try{search.Clear();characterFilter.SelectedIndex=0;activeOnly.Checked=false;favoritesOnly.Checked=false;}
        finally{filtering=false;}
        ApplyFilters(keep);search.Focus();
    }
    bool MatchesSearch(Skin skin)=>(skin.Title+" "+skin.Character+" "+Files.Label(skin.Character)).Contains(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase);
    bool Matches(Skin skin){
        var character=(characterFilter.SelectedItem as CharacterFilter)?.Id;
        return (character==null || character==skin.Character) && (!activeOnly.Checked || installed.Enabled.GetValueOrDefault(skin.Character)==skin.Id)
            && (!favoritesOnly.Checked || IsFavorite(skin)) && MatchesSearch(skin);
    }
    void ApplyFilters(string keep){
        if(filtering)return;
        keep??=lastSelection;
        filtering=true;list.BeginUpdate();
        try{
            list.Items.Clear();list.Groups.Clear();tileRows.Clear();ListViewItem selected=null;
            foreach(var character in skins.Where(Matches).GroupBy(s=>s.Character).OrderBy(g=>Files.Label(g.Key))){
                var group=list.Groups.Add(character.Key,Files.Label(character.Key));
                string active=installed.Enabled.GetValueOrDefault(character.Key);
                foreach(var skin in character.OrderByDescending(s=>s.Id==active)){
                    var row=new ListViewItem(skin.Title,group){Tag=skin,ToolTipText=CostumeTip(skin),ImageIndex=savedPortraits.GetValueOrDefault(skin.Id)};
                    row.SubItems.Add(group.Header);row.SubItems.Add(skin.Id==active?Locale.Text("wardrobeGallery.Enabled2"):Locale.Text("wardrobeGallery.Disabled"));
                    list.Items.Add(row);tileRows.Add(skin.Id,row);if(skin.Id==keep)selected=row;
                }
            }
            selected??=list.Items.Count>0?list.Items[0]:null;
            if(selected!=null){selected.Selected=true;selected.Focused=true;selected.EnsureVisible();}
            marked.IntersectWith(list.Items.Cast<ListViewItem>().Select(i=>OutfitShelf.CardKey((Skin)i.Tag)));
            if(list.Items.Count==0)picking=false;
            bool filtered=search.Text.Trim().Length>0 || characterFilter.SelectedIndex>0 || activeOnly.Checked || favoritesOnly.Checked;
            clearFilters.Visible=filtered;
            total.Text=filtered?Locale.Text("wardrobeGallery.ShowingOf", list.Items.Count, skins.Count):Locale.Text("wardrobeGallery.TotalOutfits", skins.Count);
        } finally{list.EndUpdate();filtering=false;}
        list.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.EnsureVisible();
        Describe();QueueThumbnails();
    }
    void SelectPreview(Skin skin) {
        if(busy)return;
        if(previewId==skin?.Id && previewGame==game && (scene!=null || displayWork!=null || skin==null))return;
        displayWork?.Cancel();previewId=skin?.Id;previewGame=game;scene=null;
        stage.ClearScene(skin==null?"":Locale.Text("wardrobeGallery.PreparingOutfitImage"));
        if(cameraAfterSave is {} saved && skin?.Id==saved.Id)stage.RestoreCamera(saved.Camera);
        cameraAfterSave=null;
        if(skin==null)return;
        var stop=new CancellationTokenSource();displayWork=stop;Track(DisplayAsync(skin,game,stop));
    }
    async Task DisplayAsync(Skin skin,string source,CancellationTokenSource stop){
        try{
            await Task.Delay(60,stop.Token);
            var loaded=await Task.Run(()=>PreviewScene.Load(library,skin,source,stop.Token,materials),stop.Token);
            if(!stop.IsCancellationRequested && !IsDisposed){scene=loaded;stage.SetScene(loaded);}
        }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception ex){if(!stop.IsCancellationRequested && !IsDisposed)stage.ClearScene(Locale.Text("outfitBuilder.PreviewUnavailable", ex.Message));}
        finally{if(displayWork==stop)displayWork=null;stop.Dispose();}
    }
    Bitmap RenderThumbnail(Skin skin,string source,Size size,CancellationToken token){
        string folder=library.Folder(skin.Id),file=Path.Combine(folder,OutfitRenderer.Version(skin.Character)+".png");
        var model=PreviewScene.Load(library,skin,source,token,materials);
        using var illustration=OutfitRenderer.Render(model,224,256,0,false,token);
        var thumb=OutfitRenderer.Thumbnail(illustration,size);
        if(!token.IsCancellationRequested && OutfitRenderer.CacheThumbnail(thumb,file)){
            try{File.Delete(Path.Combine(folder,"preview-v1.png"));}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return thumb;
    }
    Bitmap LoadPortrait(Skin skin,string source,Size size,bool render,CancellationToken token){
        try {
            token.ThrowIfCancellationRequested();
            return render?RenderThumbnail(skin,source,size,token):
                OutfitRenderer.ReadThumbnail(Path.Combine(library.Folder(skin.Id),OutfitRenderer.Version(skin.Character)+".png"),size);
        } catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException){return null;}
    }
    void QueueThumbnails(){
        tileOrderChanged=true;
        if(tileWork!=null && tileGame!=game)tileWork.Cancel();
        if(busy || (tileWork!=null && !tileWork.IsCancellationRequested) || tileRows.Values.All(r=>r.ImageIndex>0))return;
        var stop=new CancellationTokenSource();tileWork=stop;tileGame=game;
        Track(FillThumbnails(game,portraits.ImageSize,stop));
    }
    async Task FillThumbnails(string source,Size size,CancellationTokenSource stop){
        var disk=new Queue<Skin>();var render=new Queue<Skin>();
        var missing=new HashSet<string>();var failed=new HashSet<string>();
        try {
            var token=stop.Token;
            await Task.Yield();
            while(true){
                token.ThrowIfCancellationRequested();
                if(tileOrderChanged){
                    tileOrderChanged=false;disk.Clear();render.Clear();
                    var viewport=list.ClientRectangle;
                    foreach(var row in list.Items.Cast<ListViewItem>().Where(r=>r.ImageIndex==0)
                        .OrderByDescending(r=>viewport.IntersectsWith(r.Bounds))){
                        var skin=(Skin)row.Tag;
                        if(!failed.Contains(skin.Id))(missing.Contains(skin.Id)?render:disk).Enqueue(skin);
                    }
                }
                bool generate=disk.Count==0;
                if(generate && render.Count==0)break;
                // Read cached files in batches. Yield between new renders so a scroll can reprioritize the next one.
                var queue=generate?render:disk;
                var batch=new Skin[generate?1:Math.Min(16,queue.Count)];
                for(int i=0;i<batch.Length;i++)batch[i]=queue.Dequeue();
                var loaded=new List<Bitmap>(batch.Length);
                try {
                    await Task.Run(()=>{
                        foreach(var skin in batch)loaded.Add(LoadPortrait(skin,source,size,generate,token));
                    },token);
                    token.ThrowIfCancellationRequested();
                    if(IsDisposed)return;
                    list.BeginUpdate();
                    try{
                        for(int i=0;i<batch.Length;i++){
                            var skin=batch[i];var portrait=loaded[i];
                            if(portrait==null){
                                if(generate)failed.Add(skin.Id);
                                else{missing.Add(skin.Id);render.Enqueue(skin);}
                                continue;
                            }
                            int index=portraits.Images.Count;
                            portraits.Images.Add(portrait);
                            savedPortraits[skin.Id]=index;
                            if(tileRows.TryGetValue(skin.Id,out var row))row.ImageIndex=index;
                        }
                    }finally{list.EndUpdate();}
                }finally{foreach(var portrait in loaded)portrait?.Dispose();}
            }
        } catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        finally{if(tileWork==stop)tileWork=null;stop.Dispose();}
    }
    protected override void Dispose(bool disposing){
        if(disposing){noticeTimer.Dispose();activityTimer.Dispose();importMenu.Dispose();languageMenu.Dispose();displayWork?.Cancel();tileWork?.Cancel();list.LargeImageList=null;portraits.Dispose();hints.Dispose();}
        base.Dispose(disposing);
    }
}
