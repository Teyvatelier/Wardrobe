using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SkinSwitchNative;

internal static class OutfitRenderer {
    internal const string PreviewVersion="preview-v9";
    internal const string ThumbnailFile=PreviewVersion+".png";
    internal static string Version(string character)=>ModelForms.For(character)==null?PreviewVersion:PreviewVersion+"-forms1";
    static Bitmap BitmapOf(int w,int h,int[] pixels) {
        var image=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        var data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,image.PixelFormat);
        try {Marshal.Copy(pixels,0,data.Scan0,pixels.Length);}
        finally {image.UnlockBits(data);}
        return image;
    }
    static int Sample(PreviewTexture texture,Vector2 uv) {
        if(texture.Tile is {} tile)uv=Vector2.Clamp(uv*tile.Divisor-new Vector2(tile.X,tile.Y),Vector2.Zero,Vector2.One);
        int x=Math.Min(texture.Width-1,(int)(uv.X*texture.Width));
        int y=Math.Min(texture.Height-1,(int)(uv.Y*texture.Height));
        return texture.Pixels[y*texture.Width+x];
    }
    internal static Bitmap Render(PreviewScene scene,int w,int h,int angle,bool zoom,CancellationToken stop) {
        if(scene.Atlas is {} t)return BitmapOf(t.Width,t.Height,t.Pixels);
        float a=angle*MathF.PI/180,cs=MathF.Cos(a),sn=MathF.Sin(a);
        Vector3 Rotate(Vector3 v)=>new(v.X*cs-v.Z*sn,v.Y,v.Z*cs+v.X*sn);
        var lo=new Vector3(float.PositiveInfinity);var hi=new Vector3(float.NegativeInfinity);
        // Unused vertices in outfit toggles and hidden geometry must not move the camera.
        foreach(var part in scene.Parts)foreach(var index in part.Indices){
            var p=Rotate(part.Vertices[index].Position);
            if(!float.IsFinite(p.LengthSquared()))throw new InvalidDataException(Locale.Text("outfitRenderer.InvalidModelCoordinate"));
            lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);
        }
        var center=(lo+hi)*0.5f;
        float scale=Math.Min(w*0.95f/Math.Max(0.001f,hi.X-lo.X),h*0.94f/Math.Max(0.001f,hi.Y-lo.Y));
        if(zoom){scale*=1.72f;center.Y=hi.Y-h*0.45f/scale;}
        return Raster(scene,w,h,Rotate,center,scale,stop);
    }
    internal static Bitmap Render(PreviewScene scene,Size size,PreviewBounds frame,PreviewCamera camera,CancellationToken stop){
        if(scene.Atlas is {} t)return BitmapOf(t.Width,t.Height,t.Pixels);
        var rotation=Matrix4x4.CreateFromQuaternion(camera.Rotation);
        Vector3 Rotate(Vector3 v)=>Vector3.TransformNormal(v,rotation);
        return Raster(scene,size.Width,size.Height,Rotate,Rotate(frame.Center+camera.Offset),frame.Fit(size)*camera.Zoom,stop);
    }
    static Bitmap Raster(PreviewScene scene,int w,int h,Func<Vector3,Vector3> Rotate,Vector3 center,float scale,CancellationToken stop){
        var arrays=scene.Parts.Select(p=>p.Vertices).Distinct().ToArray();
        var pixels=new int[w*h];var depth=new float[w*h];Array.Fill(depth,float.NegativeInfinity);
        var projected=new Dictionary<PreviewVertex[],Vector4[]>();
        var light=Vector3.Normalize(new Vector3(0.35f,0.6f,0.75f));
        foreach(var verts in arrays) {
            var screen=new Vector4[verts.Length];
            for(int i=0;i<verts.Length;i++) {
                var v=verts[i];var p=Rotate(v.Position)-center;
                var normal=Rotate(v.Normal);
                float shade=0.78f+0.22f*Math.Clamp(Vector3.Dot(normal,light),0,1);
                // Facing a Unity character from +Z places its negative X on the viewer's right.
                screen[i]=new(w*0.5f-scale*p.X,h*0.5f-scale*p.Y,p.Z,shade);
            }
            projected.Add(verts,screen);
        }
        const int bandHeight=32;
        int bands=(h+bandHeight-1)/bandHeight;
        var draws=scene.Parts.OrderBy(p=>p.Transparent).Select(part=>{
            var points=projected[part.Vertices];var rows=new List<int>[bands];
            for(int i=0;i<part.Indices.Length;i+=3){
                if((i&1023)==0)stop.ThrowIfCancellationRequested();
                float a=points[part.Indices[i]].Y,b=points[part.Indices[i+1]].Y,c=points[part.Indices[i+2]].Y;
                int first=Math.Max(0,(int)MathF.Floor(Math.Min(a,Math.Min(b,c))));
                int last=Math.Min(h-1,(int)MathF.Ceiling(Math.Max(a,Math.Max(b,c))));
                if(first>last)continue;
                for(int row=first/bandHeight;row<=last/bandHeight;row++)(rows[row]??=[]).Add(i);
            }
            return (part,points,rows);
        }).ToArray();
        // Each worker owns its rows of color and depth. Only transparent fragments
        // in the same band participate in its back-to-front composition.
        void DrawBand(int row){
            var fragments=new List<(int Pixel,float Depth,int Color)>();
            int top=row*bandHeight,bottom=Math.Min(h,top+bandHeight)-1;
            foreach(var (part,points,rows) in draws){
                if(rows[row] is not {} triangles)continue;
                var tex=part.Texture;
                foreach(int i in triangles){
                    int ia=part.Indices[i],ib=part.Indices[i+1],ic=part.Indices[i+2];
                    var p=points[ia];var b=points[ib]-p;var c=points[ic]-p;
                    float det=b.X*c.Y-c.X*b.Y;if(MathF.Abs(det)<0.0001f)continue;
                    var uv=part.Vertices[ia].Uv;var ub=part.Vertices[ib].Uv-uv;var uc=part.Vertices[ic].Uv-uv;
                    int x0=Math.Max(0,(int)MathF.Floor(p.X+Math.Min(0,Math.Min(b.X,c.X))));
                    int x1=Math.Min(w-1,(int)MathF.Ceiling(p.X+Math.Max(0,Math.Max(b.X,c.X))));
                    int y0=Math.Max(top,(int)MathF.Floor(p.Y+Math.Min(0,Math.Min(b.Y,c.Y))));
                    int y1=Math.Min(bottom,(int)MathF.Ceiling(p.Y+Math.Max(0,Math.Max(b.Y,c.Y))));
                    for(int y=y0;y<=y1;y++){
                        float dy=y+0.5f-p.Y;
                        for(int x=x0;x<=x1;x++){
                            float dx=x+0.5f-p.X,u=(c.Y*dx-c.X*dy)/det,v=(b.X*dy-b.Y*dx)/det;
                            if(u<0 || v<0 || u+v>1)continue;
                            int at=y*w+x;float z=p.Z+u*b.Z+v*c.Z;
                            if(z<=depth[at])continue;
                            int color=unchecked((int)0xffc1bdb4);
                            Vector2 coord=uv+u*ub+v*uc;
                            coord-=new Vector2(MathF.Floor(coord.X),MathF.Floor(coord.Y));
                            if(tex!=null)color=Sample(tex,coord);
                            float s=p.W+u*b.W+v*c.W;
                            float highlight=0;
                            if(part.LightMap!=null){
                                int packed=Sample(part.LightMap,coord);
                                float occlusion=((packed>>8)&255)/255f, intensity=((packed>>16)&255)/255f,gloss=(packed&255)/255f;
                                float lit=Math.Clamp((s-0.78f)/0.22f,0,1);
                                highlight=32*intensity*gloss*lit*lit*lit*lit;
                                s*=0.68f+0.32f*Math.Min(1,occlusion*2);
                            }
                            int Channel(int value)=>Math.Min(255,(int)(value*s+highlight));
                            int rgb=(Channel((color>>16)&255)<<16)|(Channel((color>>8)&255)<<8)|Channel(color&255);
                            if(part.Transparent){
                                if((uint)color>>24!=0)fragments.Add((at,z,(color&unchecked((int)0xff000000))|rgb));
                            }else{pixels[at]=unchecked((int)0xff000000)|rgb;depth[at]=z;}
                        }
                    }
                }
            }
            Composite(fragments,pixels);
        }
        Parallel.For(0,bands,new ParallelOptions{CancellationToken=stop,MaxDegreeOfParallelism=Math.Min(6,Environment.ProcessorCount)},DrawBand);
        return BitmapOf(w,h,pixels);
    }
    static void Composite(List<(int Pixel,float Depth,int Color)> fragments,int[] pixels){
        fragments.Sort((a,b)=>a.Pixel!=b.Pixel?a.Pixel.CompareTo(b.Pixel):a.Depth.CompareTo(b.Depth));
        int previousPixel=-1;float previousDepth=0;
        foreach(var (at,z,src) in fragments){
            if(previousPixel==at && previousDepth==z)continue;
            previousPixel=at;previousDepth=z;
            int dst=pixels[at],opacity=(int)((uint)src>>24),da=(int)((uint)dst>>24),back=da*(255-opacity),alpha=255*opacity+back;
            int Mix(int shift)=>(((src>>shift)&255)*255*opacity+((dst>>shift)&255)*back+alpha/2)/alpha;
            pixels[at]=((alpha+127)/255<<24)|(Mix(16)<<16)|(Mix(8)<<8)|Mix(0);
        }
    }
    internal static Bitmap ReadThumbnail(string file,Size size){
        try{
            using var stream=File.OpenRead(file);
            if(stream.Length<256*1024){
                using var bmp=new Bitmap(stream);
                if(bmp.Size==size)return new Bitmap(bmp);
            }
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException){}
        return null;
    }
    internal static bool CacheThumbnail(Bitmap image,string file){
        string staging=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            image.Save(staging,System.Drawing.Imaging.ImageFormat.Png);File.Move(staging,file,true);return true;
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException){return false;}
        finally{try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    internal static Bitmap Thumbnail(Image image,Size size) {
        var result=new Bitmap(size.Width,size.Height);
        using var g=Graphics.FromImage(result);
        g.Clear(Color.FromArgb(228,235,229));g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        float scale=Math.Min((size.Width-4f)/image.Width,(size.Height-4f)/image.Height);
        float w=image.Width*scale,h=image.Height*scale;
        g.DrawImage(image,(size.Width-w)/2,(size.Height-h)/2,w,h);
        return result;
    }
}
