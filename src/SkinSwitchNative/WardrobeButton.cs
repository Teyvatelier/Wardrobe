namespace SkinSwitchNative;

internal sealed class WardrobeButton : Button {
    System.Windows.Forms.Timer animation;
    bool loading;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Loading {
        get=>loading;
        set{
            if(loading==value)return;
            loading=value;
            if(value && animation==null){
                animation=new(){Interval=40};
                animation.Tick+=(_,_)=>Invalidate();
            }
            if(animation!=null)animation.Enabled=value && Visible;
            Invalidate();
        }
    }
    protected override void OnVisibleChanged(EventArgs e){
        base.OnVisibleChanged(e);
        if(animation!=null)animation.Enabled=loading && Visible;
    }
    protected override void OnPaint(PaintEventArgs e){
        if(Enabled && !loading){base.OnPaint(e);return;}
        bool dark=BackColor.GetBrightness()<0.4f;
        var fill=dark?Color.FromArgb(79,102,100):Color.FromArgb(238,241,237);
        var ink=dark?Color.White:Color.FromArgb(83,99,96);
        if(SystemInformation.HighContrast){fill=SystemColors.Control;ink=SystemColors.GrayText;}
        var bounds=ClientRectangle;
        e.Graphics.Clear(fill);
        if(FlatAppearance.BorderSize>0)ControlPaint.DrawBorder(e.Graphics,bounds,dark?fill:Color.FromArgb(193,204,198),ButtonBorderStyle.Solid);
        TextRenderer.DrawText(e.Graphics,Text,Font,bounds,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|
            TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        if(!loading || bounds.Width<2)return;
        int height=LogicalToDeviceUnits(3),span=Math.Max(1,bounds.Width/3);
        int left=(int)(Environment.TickCount64%1100*(bounds.Width+span)/1100)-span;
        using var brush=new SolidBrush(SystemInformation.HighContrast?SystemColors.Highlight:dark?Color.FromArgb(252,218,153):Color.FromArgb(49,108,91));
        e.Graphics.FillRectangle(brush,left,bounds.Bottom-height,span,height);
    }
    protected override void Dispose(bool disposing){
        if(disposing){animation?.Dispose();animation=null;}
        base.Dispose(disposing);
    }
}
