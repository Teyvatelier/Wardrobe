using System.Reflection;
using System.Numerics;
using SkinSwitchNative;

internal static class FittingCheck {
    static void CheckModelOrientation(){
        var size=new Size(201,201);
        var scene=new PreviewScene();
        void Triangle(Vector3 a,Vector3 b,Vector3 c,int color){
            PreviewVertex Vertex(Vector3 p)=>new(p,Vector3.UnitZ,Vector2.Zero);
            scene.Parts.Add(new([Vertex(a),Vertex(b),Vertex(c)],[0,1,2],new(1,1,[color]),"Body"));
        }
        Triangle(new(-1,-1,-.3f),new(1,-1,-.3f),new(0,1,-.3f),Color.Gray.ToArgb());
        // A red embroidery sample on the character's own left, protruding past the backing triangle at the back view.
        Triangle(new(-.80f,.50f,.3f),new(-.60f,.50f,.3f),new(-.70f,.68f,.3f),Color.Red.ToArgb());
        var bounds=PreviewBounds.Measure(scene);
        Vector2 Marker(Bitmap image){
            Vector2 sum=default;int n=0;
            for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++){
                var c=image.GetPixel(x,y);
                if(c.R>100 && c.G==0 && c.B==0){sum+=new Vector2(x+.5f,y+.5f);n++;}
            }
            if(n==0)throw new IOException("Missing asymmetric test detail");
            return sum/n;
        }
        Vector2 At(PreviewCamera camera){
            using var frame=OutfitRenderer.Render(scene,size,bounds,camera,default);
            return Marker(frame);
        }
        using var portrait=OutfitRenderer.Render(scene,size.Width,size.Height,0,false,default);
        using var back=OutfitRenderer.Render(scene,size.Width,size.Height,180,false,default);
        var center=new Vector2(size.Width,size.Height)*.5f;
        var front=PreviewCamera.Front;
        var marker=At(front);
        if(marker.X<=center.X || Marker(back).X>=center.X || Vector2.Distance(marker,Marker(portrait))>1)
            throw new IOException("Model left was mirrored in the fitting room or the portrait");
        var orbital=front.Orbit(20,0);
        var shifted=At(orbital);
        if(shifted.X<=marker.X+1 || Vector2.Distance(At(orbital.Pan(7,3,bounds,size)),shifted+new Vector2(7,3))>1)
            throw new IOException("The feature moved against the drag");
        var cursor=shifted-center;
        if(Vector2.Distance(At(orbital.Magnify(1,cursor.X,cursor.Y,bounds,size)),shifted)>1)
            throw new IOException("Cursor-anchored zoom displaced the feature");
    }
    static void CheckCameraHelp(WardrobeWindow window,OutfitStage stage){
        var icon=WardrobeCheck.Descendants(window).OfType<Button>().Single(b=>b.AccessibleName=="Керування камерою");
        var tip=window.Controls.OfType<Label>().Single(l=>l.AccessibleRole==AccessibleRole.ToolTip);
        void Verify(){
            var iconBounds=window.RectangleToClient(icon.RectangleToScreen(icon.ClientRectangle));
            int textHeight=TextRenderer.MeasureText(tip.Text,tip.Font,new Size(tip.Width-tip.Padding.Horizontal,int.MaxValue),
                TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix).Height;
            if(!tip.Visible || !window.ClientRectangle.Contains(tip.Bounds) || tip.Bottom>iconBounds.Top ||
                tip.Height-tip.Padding.Vertical<textHeight)throw new IOException($"Camera help layout in {window.WindowState} {window.ClientSize}: visible={tip.Visible}, help={tip.Bounds}, icon={iconBounds}, text needs {textHeight} px plus {tip.Padding.Vertical} px padding.");
        }
        void Mouse(Control target,string method)=>typeof(Control).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(target,[EventArgs.Empty]);
        var original=window.Size;
        Mouse(icon,"OnMouseEnter");Verify();
        window.Size=window.MinimumSize;icon.PerformClick();Verify();
        window.WindowState=FormWindowState.Maximized;Application.DoEvents();icon.PerformClick();Verify();
        window.WindowState=FormWindowState.Normal;window.Size=original;Application.DoEvents();
        Mouse(icon,"OnMouseLeave");Mouse(stage,"OnMouseEnter");
        if(tip.Visible)throw new IOException("Hovering the model reopened camera help.");
    }
    internal static void Run(string game,string archive,string screenshot){
        CheckModelOrientation();
        var scratch=Directory.CreateTempSubdirectory("wardrobe-fitting-");
        var library=new WardrobeLibrary(scratch.FullName);
        using var window=new WardrobeWindow(library,game);
        Exception failure=null;
        window.Shown+=async (_,_)=>{
            var importing=window.Import(archive);
            try{
                async Task Wait(Func<bool> condition){
                    long until=Environment.TickCount64+90000;
                    while(!condition()){
                        if(Environment.TickCount64>until || importing.IsCompleted)throw new IOException("The fitting step did not become ready");
                        await Task.Delay(30);
                    }
                }
                await Wait(()=>window.Editor!=null || WardrobeCheck.Descendants(window).OfType<CostumePicker>().Any());
                if(WardrobeCheck.Descendants(window).OfType<CostumePicker>().FirstOrDefault() is {} picker){
                    if(picker.TopLevel)throw new IOException("Outfit selection opened a second window");
                    ((Button)picker.AcceptButton).PerformClick();
                }
                await Wait(()=>window.Editor?.AcceptButton is Button {Enabled:true});
                var editor=window.Editor;
                var stage=WardrobeCheck.Descendants(window).OfType<OutfitStage>().Single();
                if(editor.TopLevel || editor.Stage!=stage || !stage.Interactive)throw new IOException("Interactive model not mounted in the gallery");
                CheckCameraHelp(window,stage);
                void Input(string name,MouseButtons button,int x,int y,int delta=0){
                    typeof(OutfitStage).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic).Invoke(stage,[new MouseEventArgs(button,1,x,y,delta)]);
                }
                async Task<string> Pixels(){
                    await stage.FrameReady;
                    using var bmp=stage.Thumbnail(new Size(210,210));using var png=new MemoryStream();
                    bmp.Save(png,System.Drawing.Imaging.ImageFormat.Png);return Files.Hash(png.ToArray());
                }
                int x=stage.Width/2,y=stage.Height/2;
                string front=await Pixels();
                void Drag(MouseButtons button,int dx,int dy){
                    Input("OnMouseDown",button,x,y);Input("OnMouseMove",button,x+dx,y+dy);Input("OnMouseUp",button,x+dx,y+dy);
                }
                Drag(MouseButtons.Left,102,-18);
                string rotated=await Pixels();
                if(stage.Camera.Yaw==0 || stage.Camera.Pitch==0 || rotated==front)throw new IOException("Drag did not orbit the model");
                stage.RestoreCamera(stage.Camera);
                if(await Pixels()!=rotated)throw new IOException("Camera drag changed the resolution of the model");
                Drag(MouseButtons.Right,-15,46);Input("OnMouseWheel",MouseButtons.None,x-30,y-20,240);
                if(stage.Camera.Zoom<=1 || stage.Camera.Offset.Length()==0)throw new IOException("Pan or wheel zoom failed");
                var changed=stage.Camera;
                var axis=WardrobeCheck.Descendants(editor).OfType<ComboBox>().FirstOrDefault(c=>c.Tag!=null && c.Items.Count>1);
                var alternate=WardrobeCheck.Descendants(editor).OfType<RadioButton>().FirstOrDefault(b=>!b.Checked);
                if(alternate!=null)alternate.PerformClick();
                else if(axis!=null)axis.SelectedIndex=(axis.SelectedIndex+1)%axis.Items.Count;
                await Wait(()=>((Button)editor.AcceptButton).Enabled);
                if(stage.Camera!=changed)throw new IOException("Changing the look reset the camera");
                await Pixels();
                if(screenshot!=null){
                    using var shot=new Bitmap(window.Width,window.Height);window.DrawToBitmap(shot,new Rectangle(Point.Empty,window.Size));
                    shot.Save(screenshot,System.Drawing.Imaging.ImageFormat.Png);
                }
                Input("OnMouseDoubleClick",MouseButtons.Left,x,y);await Pixels();
                if(stage.Camera!=PreviewCamera.Front)throw new IOException("Double click did not reset framing");
                ((Button)editor.CancelButton).PerformClick();await importing;
                if(window.Editor!=null || library.List().Count!=0)throw new IOException("Back published the draft");
                Console.WriteLine($"PASS {Path.GetFileName(archive)}: inline fitting, drag, tilt, pan, zoom, reset, camera retention and cancel.");
            }catch(Exception ex){failure=ex;window.Editor?.EndEditing(DialogResult.Cancel);}
            finally{if(window.Editor!=null)await importing;window.Close();}
        };
        try{Application.Run(window);if(failure!=null)throw failure;}
        finally{scratch.Delete(true);}
    }
}
