namespace SkinSwitchNative;

internal sealed partial class WardrobeWindow {
    readonly CheckBox favoritesOnly=new(){Text=Locale.Text("wardrobeSelection.Favorites"),AutoSize=true,Anchor=AnchorStyles.Left};
    readonly Label shelfTitle=new(){Text=Locale.Text("wardrobeSelection.MyOutfits"),Font=new Font("Georgia",16),AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(2,0,2,0)};
    readonly WardrobeButton pickCards=Button(Locale.Text("wardrobeSelection.SelectMultiple")),favorite=Button("☆");
    readonly WardrobeButton markFavorites=Button(Locale.Text("wardrobeSelection.Favorite")),deleteMarked=Button(Locale.Text("wardrobeSelection.Delete"));
    HashSet<string> favorites=[];
    readonly HashSet<string> marked=[];
    bool picking;

    static TableLayoutPanel Header(Control label,Control action){
        var header=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
        header.ColumnStyles.Add(new(SizeType.Percent,100));header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(label,0,0);header.Controls.Add(action,1,0);return header;
    }
    bool IsFavorite(Skin skin)=>favorites.Contains(OutfitShelf.CardKey(skin));
    string CostumeTip(Skin skin)=>skin.Title+(installed.Enabled.GetValueOrDefault(skin.Character)==skin.Id?Locale.Text("wardrobeSelection.InGame"):"")+(IsFavorite(skin)?Locale.Text("wardrobeSelection.InFavorites"):"");
    Skin[] MarkedCards()=>skins.Where(s=>marked.Contains(OutfitShelf.CardKey(s))).ToArray();
    void ConfigureSelection(){
        pickCards.Padding=new Padding(6,1,6,1);pickCards.Anchor=AnchorStyles.Right;
        pickCards.Click+=(_,_)=>SetPicking(!picking);
        favorite.AutoSize=false;favorite.Size=new Size(35,32);favorite.Padding=Padding.Empty;
        favorite.Anchor=AnchorStyles.Right;favorite.Margin=new Padding(3,2,12,1);
        favorite.FlatAppearance.BorderSize=0;favorite.Font=new Font("Segoe UI Symbol",16);
        favorite.Click+=(_,_)=>{if(Selected is {} skin)ChangeFavorites([skin],!IsFavorite(skin));};
        favoritesOnly.CheckedChanged+=(_,_)=>ApplyFilters(Selected?.Id);
        markFavorites.Padding=deleteMarked.Padding=new Padding(7,4,7,4);
        deleteMarked.ForeColor=Color.FromArgb(135,59,48);
        deleteMarked.AccessibleName=Locale.Text("wardrobeSelection.DeleteSelectedOutfits");
        hints.SetToolTip(deleteMarked,deleteMarked.AccessibleName);
        markFavorites.Click+=(_,_)=>{
            var cards=MarkedCards();
            if(cards.Length>0)ChangeFavorites(cards,!cards.All(IsFavorite));
        };
        list.MouseDown+=(_,e)=>{
            if(!picking || busy || e.Button!=MouseButtons.Left || e.Clicks!=1)return;
            var row=list.GetItemAt(e.X,e.Y)??tileRows.Values.FirstOrDefault(item=>item.Bounds.Contains(e.Location));
            if(row!=null)ToggleMark(row);
        };
        list.KeyDown+=(_,e)=>{
            if(!picking || busy)return;
            if(e.KeyData==Keys.Space && list.FocusedItem is {} row)ToggleMark(row);
            else if(e.KeyData==(Keys.Control|Keys.A)){
                marked.UnionWith(list.Items.Cast<ListViewItem>().Select(r=>OutfitShelf.CardKey((Skin)r.Tag)));
                DescribeSelection(Selected);list.Invalidate();
            }else return;
            e.Handled=e.SuppressKeyPress=true;
        };
    }
    void SetPicking(bool value){
        if(busy)return;
        picking=value;marked.Clear();Describe();list.Invalidate();
        if(picking && list.FocusedItem is {} row && list.ClientRectangle.Contains(row.Bounds))list.Focus();
    }
    void ToggleMark(ListViewItem row){
        string key=OutfitShelf.CardKey((Skin)row.Tag);
        if(!marked.Add(key))marked.Remove(key);
        DescribeSelection(Selected);list.Invalidate(row.Bounds);
    }
    void DescribeSelection(Skin skin){
        pickCards.Enabled=!busy && list.Items.Count>0;
        if(picking && pickCards.Text!=Locale.Text("wardrobeSelection.Done"))pickCards.MinimumSize=new Size(pickCards.Width,0);
        pickCards.Text=picking?Locale.Text("wardrobeSelection.Done"):Locale.Text("wardrobeSelection.SelectMultiple");
        if(!picking)pickCards.MinimumSize=Size.Empty;
        shelfTitle.Text=picking?Locale.Text("wardrobeSelection.Selected", marked.Count):Locale.Text("wardrobeSelection.MyOutfits");
        markFavorites.Visible=deleteMarked.Visible=picking;
        var cards=picking?MarkedCards():[];
        bool removeStar=cards.Length>0 && cards.All(IsFavorite);
        markFavorites.Text=removeStar?Locale.Text("wardrobeSelection.RemoveFromFavorites"):Locale.Text("wardrobeSelection.Favorite");
        markFavorites.Enabled=!busy && cards.Length>0;
        deleteMarked.Enabled=!busy && !pending && gameReady && cards.Length>0 &&
            !(running && cards.Any(s=>installed.Enabled.GetValueOrDefault(s.Character)==s.Id));
        favorite.Visible=skin!=null;favorite.Enabled=!busy && !picking;
        bool starred=skin!=null && IsFavorite(skin);
        favorite.Text=starred?"★":"☆";favorite.ForeColor=starred?Color.FromArgb(136,88,23):Ink;
        favorite.AccessibleName=starred?Locale.Text("wardrobeSelection.RemoveFromFavorites"):Locale.Text("wardrobeSelection.AddToFavorites");
        hints.SetToolTip(favorite,favorite.AccessibleName);
    }
    void ChangeFavorites(Skin[] cards,bool value){
        if(busy || cards.Length==0)return;
        Report(()=>{
            favorites=outfits.SetFavorites(cards,value);
            picking=false;marked.Clear();
            if(favoritesOnly.Checked && !value)ApplyFilters(Selected?.Id);
            else{
                foreach(var card in cards)
                    if(tileRows.TryGetValue(card.Id,out var row))row.ToolTipText=CostumeTip(card);
                Describe();list.Invalidate();
            }
            string key=cards.Length==1
                ? (value?"wardrobeSelection.favoriteAdded":"wardrobeSelection.favoriteRemoved")
                : (value?"wardrobeSelection.favoritesAdded":"wardrobeSelection.favoritesRemoved");
            ShowNotice(cards.Length==1?Locale.Text(key,cards[0].Title):Locale.Text(key,cards.Length));
        });
    }
    async Task RemoveCards(Skin[] cards,Func<string,bool> confirm,Button action){
        if(busy || pending || !gameReady || cards.Length==0)return;
        bool hasActive=cards.Any(s=>installed.Enabled.GetValueOrDefault(s.Character)==s.Id);
        if(running && hasActive)return;
        string question=cards.Length==1?Locale.Text("wardrobeSelection.RemoveFromTheWardrobe", cards[0].Title):
            Locale.Text("wardrobeSelection.RemoveTheSelectedOutfitsFromTheWardrobe", cards.Length, string.Join("\n",cards.Take(6).Select(s=>Files.Label(s.Character)+" · "+s.Title)), (cards.Length>6?Locale.Text("wardrobeSelection.AndMore", cards.Length-6):""));
        if(hasActive)question+=cards.Length==1?Locale.Text("wardrobeSelection.WardrobeWillDisableThisOutfitInTheGame"):Locale.Text("wardrobeSelection.EnabledOutfitsWillBeDisabledBeforeRemoval");
        if(!confirm(question))return;
        await RunUi(action,Locale.Text("wardrobeSelection.DeletingOutfits"),async ()=>{
            await Task.Run(()=>{
                var install=new Installation(game,library);
                for(int i=0;i<cards.Length;i++){
                    try{outfits.Remove(cards[i],install,id=>Apply("disable",id));}
                    catch(Exception ex)when(cards.Length>1){throw new IOException(Locale.Text("wardrobeSelection.DeletedOfCouldNotDelete", i, cards.Length, cards[i].Title, ex.Message),ex);}
                }
            });
            picking=false;marked.Clear();
            ShowNotice(cards.Length==1?Locale.Text("wardrobeSelection.Deleted", cards[0].Title):Locale.Text("wardrobeSelection.OutfitsDeleted", cards.Length));
        });
    }
    void DrawMark(Graphics g,Rectangle card,Skin skin){
        if(!picking && !IsFavorite(skin))return;
        int side=list.LogicalToDeviceUnits(21),gap=list.LogicalToDeviceUnits(5);
        var bounds=new Rectangle(card.Left+gap,card.Top+gap,side,side);
        bool check=picking && marked.Contains(OutfitShelf.CardKey(skin));
        using var fill=new SolidBrush(check?Ink:Color.White);g.FillRectangle(fill,bounds);
        ControlPaint.DrawBorder(g,bounds,picking?Ink:Color.FromArgb(221,204,167),ButtonBorderStyle.Solid);
        string glyph=picking?(check?"✓":""):"★";
        TextRenderer.DrawText(g,glyph,list.Font,bounds,check?Color.White:Color.FromArgb(136,88,23),
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
    }
}
