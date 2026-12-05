namespace SkinSwitchNative;

internal sealed partial class ImportDialog {
    static readonly Size CardImageSize=new(84,88);
    readonly FlowLayoutPanel favorites=new(){Dock=DockStyle.Top,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=true,
        AccessibleName=Locale.Text("outfitBuilder.SavedLooks"),Margin=Padding.Empty};
    readonly Dictionary<SavedLook,Bitmap> cardImages=new();
    readonly CancellationTokenSource thumbnailStop=new();
    Task thumbnailJob=Task.CompletedTask;
    SavedLook selectedFavorite;

    void BuildFavoriteCards(){
        favorites.SuspendLayout();
        try{
            foreach(var old in favorites.Controls.Cast<Control>().ToArray())old.Dispose();
            foreach(var unused in cardImages.Keys.Except(saved).ToArray()){
                cardImages[unused].Dispose();cardImages.Remove(unused);
            }
            int width=LogicalToDeviceUnits(108),height=LogicalToDeviceUnits(100)+Font.Height*2;
            foreach(var item in saved){
                var card=new Button{Text=item.Name,AccessibleName=item.Name,Tag=item,FlatStyle=FlatStyle.Flat,
                    AutoEllipsis=true,UseMnemonic=false,Size=new Size(width,height),Margin=new Padding(0,0,LogicalToDeviceUnits(6),LogicalToDeviceUnits(6)),
                    UseVisualStyleBackColor=false,TextImageRelation=TextImageRelation.ImageAboveText,
                    Image=cardImages.GetValueOrDefault(item),ForeColor=Color.FromArgb(24,57,58)};
                card.Click+=(_,_)=>{
                    selectedFavorite=item;naming.Visible=false;
                    looks.Restore(item.Recipe.Options);omitted=item.Recipe.Omitted;RefreshLook();
                };
                favorites.Controls.Add(card);
            }
            savedHeading.Visible=favorites.Visible=saved.Count>0;
            HighlightFavorite();
        }finally{favorites.ResumeLayout(true);}
    }
    void HighlightFavorite(){
        foreach(Button card in favorites.Controls){
            bool selected=Equals(card.Tag,selectedFavorite);
            card.BackColor=selected?Color.FromArgb(252,244,225):Color.FromArgb(246,247,242);
            card.FlatAppearance.BorderColor=selected?Color.FromArgb(162,115,44):Color.FromArgb(216,224,217);
            card.FlatAppearance.BorderSize=selected?2:1;
            card.AccessibleDescription=selected?Locale.Text("savedLookCards.SelectedLook"):null;
        }
    }
    void SetFavoriteThumbnail(SavedLook item,Bitmap image,bool cache){
        if(closing || IsDisposed || !saved.Contains(item)){image?.Dispose();return;}
        var card=favorites.Controls.OfType<Button>().FirstOrDefault(c=>Equals(c.Tag,item));
        if(image==null){
            if(cache && card is {Image:null})card.Text=Locale.Text("savedLookCards.NoPreview", item.Name+Environment.NewLine);
            return;
        }
        if(!cardImages.TryAdd(item,image)){image.Dispose();return;}
        if(cache)OutfitRenderer.CacheThumbnail(image,builder.PreviewFile(item.Recipe));
        if(card!=null){card.Text=item.Name;card.Image=image;}
    }
    async Task RefreshFavoriteThumbnail(Task previous,SavedLook item){
        await previous;
        if(!closing && !IsDisposed && saved.Contains(item))await LoadFavoriteThumbnails([item]);
    }
    async Task LoadFavoriteThumbnails(SavedLook[] requested=null){
        var token=thumbnailStop.Token;
        var entries=requested??saved.ToArray();
        try{
            foreach(var item in entries){
                token.ThrowIfCancellationRequested();
                var image=await Task.Run(()=>OutfitRenderer.ReadThumbnail(builder.PreviewFile(item.Recipe),CardImageSize),token);
                SetFavoriteThumbnail(item,image,false);
            }
            // Older outfits have a saved recipe but no picture. Build them separately from the editable preview.
            using var worker=builder.ThumbnailSession();
            foreach(var item in entries){
                token.ThrowIfCancellationRequested();
                if(cardImages.ContainsKey(item) || !saved.Contains(item))continue;
                try{
                    var image=await Task.Run(()=>{
                        using var picture=worker.Prepare(item.Recipe,token,new Size(224,256)).Picture;
                        return picture==null?null:OutfitRenderer.Thumbnail(picture,CardImageSize);
                    },token);
                    SetFavoriteThumbnail(item,image,true);
                }catch(Exception ex)when(ex is not OperationCanceledException){SetFavoriteThumbnail(item,null,true);}
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
}
