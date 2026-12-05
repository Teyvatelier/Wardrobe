using System.Numerics;

namespace SkinSwitchNative;

internal sealed partial class OutfitStage {
    PreviewScene model;
    PreviewBounds? frame;
    internal PreviewCamera Camera {get;private set;}=PreviewCamera.Front;
    internal bool Interactive=>model!=null && model.Atlas==null;
    internal Task<Bitmap> Portrait(Size size,CancellationToken token){
        var source=model;
        return source==null?Task.FromResult<Bitmap>(null):Task.Run(()=>{
            using var front=OutfitRenderer.Render(source,224,256,0,false,token);
            return OutfitRenderer.Thumbnail(front,size);
        },token);
    }
    internal event Action ModelChanged;
    CancellationTokenSource frameStop;
    Task painting=Task.CompletedTask;
    internal Task FrameReady=>painting;
    bool dirty;
    MouseButtons drag;
    Point last;
    Size ViewSize=>new(Math.Max(1,Width-20),Math.Max(1,Height-20));

    internal void ClearScene(string text){
        dirty=false;frameStop?.Cancel();model=null;frame=null;Camera=PreviewCamera.Front;
        Display(null,text);ModelChanged?.Invoke();
    }
    internal void SetScene(PreviewScene scene){
        frameStop?.Cancel();model=scene;
        if(Interactive)frame??=PreviewBounds.Measure(scene);
        ModelChanged?.Invoke();QueueFrame();
    }
    internal void ResetCamera(){Camera=PreviewCamera.Front;if(Interactive){frame=PreviewBounds.Measure(model);QueueFrame();}}
    internal void RestoreCamera(PreviewCamera camera){Camera=camera;if(Interactive)QueueFrame();}
    void QueueFrame(){
        if(model==null || IsDisposed || !IsHandleCreated)return;
        dirty=true;
        if(painting.IsCompleted)painting=PaintFrames();
    }
    async Task PaintFrames(){
        while(dirty && model!=null && !IsDisposed){
            dirty=false;
            var current=model;var view=Camera;var bounds=frame.GetValueOrDefault();
            var viewport=ViewSize;
            // Keep the same pixel grid throughout a drag. Pending input is coalesced above.
            float ratio=Math.Min(1,2048f/Math.Max(viewport.Width,viewport.Height));
            var size=new Size(Math.Max(1,(int)Math.Round(viewport.Width*ratio)),Math.Max(1,(int)Math.Round(viewport.Height*ratio)));
            using var stop=new CancellationTokenSource();frameStop=stop;
            Bitmap next=null;
            try{
                next=await Task.Run(()=>OutfitRenderer.Render(current,size,bounds,view,stop.Token),stop.Token);
                if(stop.IsCancellationRequested || model!=current || IsDisposed)continue;
                if(current.Atlas==null){
                    var feet=Vector3.Transform(new Vector3(0,-bounds.Height*.5f,0)-view.Offset,view.Rotation);
                    float scale=bounds.Fit(size)*view.Zoom;
                    float radius=bounds.Height*.13f*scale;
                    float thickness=radius*(.08f+.45f*Math.Max(0,MathF.Sin(view.Pitch)));
                    shadowArea=new((size.Width*.5f+feet.X*scale-radius)/size.Width,(size.Height*.5f-feet.Y*scale-thickness)/size.Height,
                        2*radius/size.Width,2*thickness/size.Height);
                }
                Display(next,current.Caption,current.Atlas==null && view.Pitch>-.25f);next=null;
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception ex){if(model==current && !IsDisposed && !stop.IsCancellationRequested)ClearScene(Locale.Text("outfitBuilder.PreviewUnavailable", ex.Message));}
            finally{next?.Dispose();frameStop=null;}
        }
    }
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);QueueFrame();}
    protected override void OnResize(EventArgs e){base.OnResize(e);QueueFrame();}
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);
        if(!Interactive || e.Button is not (MouseButtons.Left or MouseButtons.Right))return;
        Focus();drag=e.Button;last=e.Location;Capture=true;Cursor=Cursors.SizeAll;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);if(!Interactive || drag==MouseButtons.None || e.Location==last)return;
        float dx=e.X-last.X,dy=e.Y-last.Y;last=e.Location;
        RestoreCamera(drag==MouseButtons.Left?Camera.Orbit(dx,dy):Camera.Pan(dx,dy,frame.Value,ViewSize));
    }
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);if(e.Button==drag)Capture=false;}
    protected override void OnMouseCaptureChanged(EventArgs e){base.OnMouseCaptureChanged(e);if(!Capture){drag=MouseButtons.None;Cursor=Cursors.Default;}}
    protected override void OnMouseWheel(MouseEventArgs e){
        base.OnMouseWheel(e);if(Interactive)RestoreCamera(Camera.Magnify(e.Delta/120f,e.X-Width*.5f,e.Y-Height*.5f,frame.Value,ViewSize));
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e){base.OnMouseDoubleClick(e);if(e.Button==MouseButtons.Left)ResetCamera();}
    protected override bool IsInputKey(Keys keyData)=>(keyData&Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e){
        base.OnKeyDown(e);if(!Interactive)return;
        int dx=e.KeyCode==Keys.Left?-12:e.KeyCode==Keys.Right?12:0;
        int dy=e.KeyCode==Keys.Up?-12:e.KeyCode==Keys.Down?12:0;
        if(dx!=0 || dy!=0)RestoreCamera(e.Shift?Camera.Pan(dx,dy,frame.Value,ViewSize):Camera.Orbit(dx,dy));
        else if(e.KeyCode==Keys.Home)ResetCamera();
        else if(e.KeyCode is Keys.Add or Keys.Oemplus or Keys.Subtract or Keys.OemMinus)
            RestoreCamera(Camera.Magnify(e.KeyCode is Keys.Add or Keys.Oemplus?1:-1,0,0,frame.Value,ViewSize));
        else return;
        e.SuppressKeyPress=true;
    }
}
