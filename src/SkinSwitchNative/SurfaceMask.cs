using System.Numerics;
namespace SkinSwitchNative;

internal record SurfaceMask(int Group,ImportFile File,string DiffuseSlot,byte? UniformOpacity=null){
    internal IEnumerable<string> Inputs=>File==null?[]:File.Sources??[File.Name];
}
internal record SavedSurface(string Mesh,long ObjectId,int Group,int Extra,string Prefab,long TextureId,bool ExistingGroup=false,long NativeMaterialId=0);
internal sealed partial class ModManifest {
    SurfaceMask ReadSurfaceMask(IEnumerable<string> commands,string diffuse,int group){
        if(diffuse==null)return null;
        ImportFile mask=null;bool applied=false,drawn=false;
        foreach(string line in commands){
            var pair=line.Split('=',2,StringSplitOptions.TrimEntries);if(pair.Length!=2)return null;
            string key=pair[0],value=pair[1];
            if(Ci.Equals(key,"ps-t69")){
                if(applied||drawn)return null;
                mask=resources.GetValueOrDefault(StripRef(value)).File;
            }else if(IsTextureEffect(key,value)){
                if(!SupportedOpacityCommand(value)||mask==null||drawn||applied)return null;
                applied=true;
            }else if(Ci.Equals(key,"drawindexed")||Ci.Equals(key,"draw"))drawn=true;
            else if(key.StartsWith('$') || Ci.Equals(key,"run") && !Ci.Equals(value,@"CommandList\GIMI\SetTextures") &&
                !Ci.Equals(value,@"CommandList\global\ORFix\ORFix") && !Ci.Equals(value,@"CommandList\global\ORFix\NNFix"))return null;
        }
        return applied?new(group,mask,diffuse):null;
    }
}

internal sealed record TransparentLayer(string Mesh,long ObjectId,int Group,int Extra,SurfaceMask Rule,PreviewTexture Mask);
internal static class SurfaceMasks {
    internal static PreviewTexture Decode(Stream stream,CancellationToken stop){
        var bytes=NativeTextures.ReadDds(stream,out int w,out int h,out _,out int format);
        return PreviewTexture.Decode(bytes,0,bytes.Length,w,h,1,stop,format,8192);
    }
    // Prefix sums of occupied tiles give a conservative triangle/texture test. A triangle
    // crossing a boundary keeps the exact per-pixel mask in the transparent pass.
    internal static Func<Vector2,Vector2,Vector2,bool> Coverage(PreviewTexture mask){
        const int tile=8;
        int w=(mask.Width+7)/8,h=(mask.Height+7)/8,pitch=w+1;
        var sum=new int[(w+1)*(h+1)];
        for(int y=0;y<mask.Height;y++)for(int x=0;x<mask.Width;x++)
            if((mask.Pixels[y*mask.Width+x]&0xff0000)!=0)sum[(y/tile+1)*pitch+x/tile+1]=1;
        for(int y=1;y<=h;y++)for(int x=1;x<=w;x++){int k=y*pitch+x;sum[k]+=sum[k-1]+sum[k-pitch]-sum[k-pitch-1];}
        bool Occupied(int x,int y,int r,int b)=>sum[b*pitch+r]-sum[b*pitch+x]-sum[y*pitch+r]+sum[y*pitch+x]>0;
        bool RedPixel(int x,int y,int r,int b){
            for(int row=y;row<b;row++)
                for(int i=row*mask.Width+x,end=row*mask.Width+r;i<end;i++)
                    if((mask.Pixels[i]&0xff0000)!=0)return true;
            return false;
        }
        bool Hits(int x,int y,int r,int b){
            if(!Occupied(x/tile,y/tile,(r+tile-1)/tile,(b+tile-1)/tile))return false;
            // Whole interior tiles can be queried in constant time. In a partially
            // covered border tile, only red texels inside the padded UV box count.
            int left=Math.Min(r,(x+tile-1)/tile*tile),right=Math.Max(left,r/tile*tile);
            int top=Math.Min(b,(y+tile-1)/tile*tile),bottom=Math.Max(top,b/tile*tile);
            if(left<right && top<bottom && Occupied(left/tile,top/tile,right/tile,bottom/tile))return true;
            return RedPixel(x,y,r,top) || RedPixel(x,bottom,r,b) ||
                RedPixel(x,top,left,bottom) || RedPixel(right,top,r,bottom);
        }
        static (int,int)[] Span(float lo,float hi,int size){
            if(!float.IsFinite(lo)||!float.IsFinite(hi))throw new InvalidDataException(Locale.Text("surfaceMask.InvalidUvCoordinatesOnTransparentFabric"));
            if(hi-lo>=1)return [(0,size)];
            double l=(lo-(double)MathF.Floor(lo))*size-1,r=l+(hi-lo)*size+2;
            int a=(int)Math.Floor(l),b=(int)Math.Ceiling(r)+1;
            if(b-a>=size)return [(0,size)];
            if(a<0)return [(size+a,size),(0,b)];
            return b<=size?[(a,b)]:[(a,size),(0,b-size)];
        }
        return (a,b,c)=>{
            foreach(var (x,r) in Span(Math.Min(a.X,Math.Min(b.X,c.X)),Math.Max(a.X,Math.Max(b.X,c.X)),mask.Width))
                foreach(var (y,s) in Span(Math.Min(a.Y,Math.Min(b.Y,c.Y)),Math.Max(a.Y,Math.Max(b.Y,c.Y)),mask.Height))
                    if(Hits(x,y,r,s))return true;
            return false;
        };
    }
    internal static PartFiles Split(string mesh,PartFiles part,List<TransparentLayer> layers,List<string> notes,CancellationToken stop){
        if(part.Hidden||part.Masks==null)return part;
        var indices=part.Indices.ToArray();
        var reserved=part.Masks.Select(m=>m.Group).ToHashSet();
        var uv=part.Masks.Any(m=>m.File!=null)?part.Uvs.Bytes(40*1024*1024):[];int stride=part.Layout.UvStride;
        Vector2 UV(int i){
            if(i<0||i>=uv.Length/stride)throw new InvalidDataException(Locale.Text("surfaceMask.InvalidIndexOnATransparentPart"));
            return new(BitConverter.ToSingle(uv,i*stride+4),BitConverter.ToSingle(uv,i*stride+8));
        }
        foreach(var rule in part.Masks){
            stop.ThrowIfCancellationRequested();
            if(rule.UniformOpacity is byte alpha){
                if(alpha<255 && !indices[rule.Group].File.IsEmpty())
                    layers.Add(new(mesh,part.Layout.ObjectId,rule.Group,rule.Group,rule,new(1,1,[unchecked((int)0xff000000)|((255-alpha)<<16)])));
                continue;
            }
            using var source=rule.File.Open();PreviewTexture mask;
            try{mask=Decode(source,stop);}catch(InvalidDataException e){notes.Add(Locale.Text("surfaceMask.TransparencySkipped", rule.File.Name, e.Message));continue;}
            var test=Coverage(mask);var (file,width)=indices[rule.Group];var raw=file.Bytes(16*1024*1024);
            if(width is not (2 or 4)||raw.Length%(3*width)!=0)throw new InvalidDataException(Locale.Text("surfaceMask.InvalidTrianglesOnATransparentPart"));
            int Index(int i)=>width==2?BitConverter.ToUInt16(raw,i):BitConverter.ToInt32(raw,i);
            using var solid=new MemoryStream();using var sheer=new MemoryStream();
            for(int i=0;i<raw.Length;i+=3*width){
                if((i&4095)==0)stop.ThrowIfCancellationRequested();
                var dst=test(UV(Index(i)),UV(Index(i+width)),UV(Index(i+2*width)))?sheer:solid;dst.Write(raw,i,3*width);
            }
            if(sheer.Length==0)continue;
            ImportFile Buffer(byte[] bytes)=>new(file.Name,()=>new MemoryStream(bytes,false));
            // The player may submit only the original number of material draws for this mesh.
            // If all slots are occupied, the same draw can carry opaque and sheer pixels:
            // Color writes full alpha outside the mask, and the original index list stays intact.
            int target=solid.Length==0?rule.Group:
                Enumerable.Range(0,indices.Length).FirstOrDefault(i=>!reserved.Contains(i) && indices[i].File.IsEmpty(),rule.Group);
            reserved.Add(target);
            layers.Add(new(mesh,part.Layout.ObjectId,rule.Group,target,rule,mask));
            if(target!=rule.Group){
                indices[rule.Group]=(Buffer(solid.ToArray()),width);
                indices[target]=(Buffer(sheer.ToArray()),width);
            }
            if(mask.Pixels.Any(p=>(p&0xffff)!=0 || ((uint)p>>24) is >0 and <255))
                notes.Add(Locale.Text("surfaceMask.AdditionalTexfxColorEffectsAreNotReproduced", string.Join(", ",rule.File.Sources??[rule.File.Name])));
        }
        return part with {Indices=indices};
    }
}
