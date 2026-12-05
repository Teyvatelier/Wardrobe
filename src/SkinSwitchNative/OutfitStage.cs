using System.Drawing.Drawing2D;

namespace SkinSwitchNative;

internal sealed partial class OutfitStage : Control {
    Bitmap image;
    string caption=Locale.Text("outfitStage.ChooseAnOutfit");
    bool ground;
    RectangleF shadowArea;
    internal OutfitStage(){
        DoubleBuffered=true;ResizeRedraw=true;Dock=DockStyle.Fill;Margin=Padding.Empty;
        AccessibleRole=AccessibleRole.Graphic;AccessibleName=Locale.Text("outfitStage.SelectedOutfitPreview");
        SetStyle(ControlStyles.Selectable|ControlStyles.StandardDoubleClick,true);TabStop=true;
    }
    internal void Display(Bitmap next,string text,bool showShadow=false) {
        image?.Dispose();image=next;caption=text;ground=showShadow;AccessibleDescription=text;Invalidate();
    }
    internal void Loading(){
        caption=image==null?Locale.Text("outfitStage.PreparingPreview"):Locale.Text("outfitStage.UpdatingPreview");AccessibleDescription=caption;Invalidate();
    }
    internal Bitmap Thumbnail(Size size)=>image==null?null:OutfitRenderer.Thumbnail(image,size);
    protected override void Dispose(bool disposing){if(disposing){frameStop?.Cancel();model=null;image?.Dispose();}base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e) {
        int w=Width,h=Height;if(w<2 || h<2)return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        using var wash=new LinearGradientBrush(ClientRectangle,Color.FromArgb(213,231,225),Color.FromArgb(138,173,167),72);
        g.FillRectangle(wash,ClientRectangle);
        var focus=new PointF(w*0.5f,h*0.43f);
        using var haloPath=new GraphicsPath();haloPath.AddEllipse(focus.X-w*0.64f,focus.Y-h*0.7f,w*1.28f,h*1.4f);
        using var halo=new PathGradientBrush(haloPath){CenterColor=Color.FromArgb(120,255,251,227),SurroundColors=[Color.Transparent]};
        g.FillPath(halo,haloPath);
        if(image!=null && w>20 && h>20){
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            float scale=Math.Min((w-20f)/image.Width,(h-20f)/image.Height);
            float dw=image.Width*scale,dh=image.Height*scale,left=(w-dw)/2,top=(h-dh)/2;
            if(ground){
                using var path=new GraphicsPath();path.AddEllipse(left+dw*shadowArea.X,top+dh*shadowArea.Y,
                    Math.Max(1,dw*shadowArea.Width),Math.Max(1,dh*shadowArea.Height));
                using var shadow=new PathGradientBrush(path){CenterColor=Color.FromArgb(60,43,73,68),SurroundColors=[Color.Transparent]};
                g.FillPath(shadow,path);
            }
            g.DrawImage(image,left,top,dw,dh);
        }
        if(!string.IsNullOrEmpty(caption)){
            var rect=image==null?Rectangle.Inflate(ClientRectangle,-22,-12):new Rectangle(12,h-30,w-24,24);
            TextRenderer.DrawText(g,caption,Font,rect,Color.FromArgb(37,67,64),TextFormatFlags.HorizontalCenter|
                TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);
        }
    }
}
