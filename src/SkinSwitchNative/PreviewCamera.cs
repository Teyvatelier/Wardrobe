using System.Numerics;

namespace SkinSwitchNative;

internal readonly record struct PreviewBounds(Vector3 Center,float Width,float Height){
    internal static PreviewBounds Measure(PreviewScene scene){
        var lo=new Vector3(float.PositiveInfinity);var hi=new Vector3(float.NegativeInfinity);
        foreach(var part in scene.Parts)foreach(int i in part.Indices){
            var p=part.Vertices[i].Position;
            if(!float.IsFinite(p.LengthSquared()))throw new InvalidDataException(Locale.Text("outfitRenderer.InvalidModelCoordinate"));
            lo=Vector3.Min(lo,p);hi=Vector3.Max(hi,p);
        }
        return new((hi+lo)*0.5f,Math.Max(.001f,hi.X-lo.X),Math.Max(.001f,hi.Y-lo.Y));
    }
    internal float Fit(Size size)=>Math.Min(size.Width*.95f/Width,size.Height*.94f/Height);
}

internal readonly record struct PreviewCamera(float Yaw,float Pitch,float Zoom,Vector3 Offset){
    internal static PreviewCamera Front=>new(0,0,1,Vector3.Zero);
    internal Quaternion Rotation=>Quaternion.CreateFromAxisAngle(Vector3.UnitX,Pitch)*Quaternion.CreateFromAxisAngle(Vector3.UnitY,Yaw);
    internal PreviewCamera Orbit(float x,float y)=>this with {
        Yaw=MathF.IEEERemainder(Yaw-x*.009f,2*MathF.PI),Pitch=Math.Clamp(Pitch+y*.009f,-1.55f,1.55f)};
    internal PreviewCamera Pan(float x,float y,PreviewBounds bounds,Size size){
        var displacement=new Vector3(x,y,0)/(bounds.Fit(size)*Zoom);
        return this with {Offset=Offset+Vector3.Transform(displacement,Quaternion.Conjugate(Rotation))};
    }
    internal PreviewCamera Magnify(float steps,float x,float y,PreviewBounds bounds,Size size){
        float next=Math.Clamp(Zoom*MathF.Pow(1.18f,steps),.4f,10f);
        float shift=(1/Zoom-1/next)/bounds.Fit(size);
        var anchor=Vector3.Transform(new Vector3(-x,-y,0)*shift,Quaternion.Conjugate(Rotation));
        return this with {Zoom=next,Offset=Offset+anchor};
    }
}
