using System.Numerics;

namespace SkinSwitchNative;

internal sealed record DrawMaterial(ImportFile Diffuse,ImportFile LightMap,ImportFile NormalMap=null,ImportFile Mask=null){
    internal ImportFile Channel(string kind)=>kind switch {"Diffuse"=>Diffuse,"LightMap"=>LightMap,"NormalMap"=>NormalMap,_=>throw new ArgumentOutOfRangeException(nameof(kind))};
}

// Both channels share one layout so that the mesh needs only one set of UVs.
internal sealed class DrawAtlas {
    readonly Dictionary<DrawMaterial,Rectangle> tiles=[];
    readonly int width,height,levels;
    internal bool Reduced {get;}
    internal static string ResizeNotice=>Locale.Text("drawAtlas.LargeTexturesWereResizedToFitTheShared");
    static int PowerOfTwo(int n)=>(int)BitOperations.RoundUpToPowerOf2((uint)n);
    internal DrawAtlas(DrawMaterial[] materials,Dictionary<DrawMaterial,(bool X,bool Y)> repeat=null){
        // The opacity atlas always stores RGBA, including when the colour maps use BC7.
        bool blockCopy=materials.All(m=>m.Mask==null);
        var sizes=materials.Select(m=>{
            var channels=new[]{m.Diffuse,m.LightMap,m.NormalMap,m.Mask}.Where(f=>f!=null).Select(f=>{
                using var input=f.Open();return NativeTextures.DdsHeader(input);
            }).ToArray();
            int w=channels.Max(c=>c.Width),h=channels.Max(c=>c.Height);
            blockCopy &= w%4==0 && h%4==0 && channels.All(c=>c.Format==25 && c.Width==w && c.Height==h);
            return (Material:m,W:w,H:h);
        }).OrderByDescending(t=>t.H).ThenByDescending(t=>t.W).ToArray();
        int limit=blockCopy?8192:4096;
        int bestMisses=int.MaxValue;
        while(tiles.Count==0){
            long area=sizes.Sum(t=>(long)t.W*t.H);
            for(int candidate=PowerOfTwo(sizes.Max(t=>t.W));area<=(long)limit*limit && candidate<=8192;candidate*=2){
                int x=0,y=0,row=0;
                var placement=new Dictionary<DrawMaterial,Rectangle>();
                foreach(var t in sizes){
                    if(x+t.W>candidate){x=0;y+=row;row=0;}
                    placement[t.Material]=new(x,y,t.W,t.H);x+=t.W;row=Math.Max(row,t.H);
                }
                int rows=y+row;
                if(rows>8192)continue;
                int h=PowerOfTwo(rows),w=candidate;
                if(blockCopy && (long)w*h>4096L*4096){w=placement.Values.Max(r=>r.Right);h=rows;}
                int misses=repeat?.Sum(p=>(p.Value.X && placement[p.Key].Width!=w?1:0)+(p.Value.Y && placement[p.Key].Height!=h?1:0))??0;
                if((long)w*h>(long)limit*limit || misses>bestMisses || misses==bestMisses && w*h>=width*height)continue;
                width=w;height=h;tiles=placement;bestMisses=misses;
            }
            if(tiles.Count>0)break;
            // Keep smaller maps at authored resolution while making room for the
            // largest island. A resampled channel uses the bounded RGBA path.
            blockCopy=false;limit=4096;
            int longest=sizes.Max(t=>Math.Max(t.W,t.H));
            if(longest<8)throw new InvalidDataException(Locale.Text("drawAtlas.TooManyMaterialsForOneAtlas"));
            sizes=sizes.Select(t=>Math.Max(t.W,t.H)==longest?(t.Material,W:Math.Max(1,t.W/2),H:Math.Max(1,t.H/2)):t)
                .OrderByDescending(t=>t.H).ThenByDescending(t=>t.W).ToArray();
            Reduced=true;
        }
        // Stop before adjacent material islands would mix in a mip level.
        levels=1;
        while((1<<levels)<=Math.Min(width,height) && tiles.Values.All(r=>
            r.Width%(1<<levels)==0 && r.Height%(1<<levels)==0 && (Math.Min(r.Width,r.Height)>>levels)>=4))levels++;
    }
    internal void Remap(Span<byte> uv,DrawMaterial material){
        var tile=tiles[material];
        void Write(Span<byte> dest,int start,int extent,int total){
            float value=BitConverter.ToSingle(dest);
            // A tile spanning the whole axis already has the original UV scale and
            // origin. Preserve wrapping and interpolation even across many periods.
            if(start==0 && extent==total && float.IsFinite(value) && (value<0 || value>1))return;
            if(!float.IsFinite(value) || value < -1f/extent || value>1+1f/extent)
                throw new InvalidDataException(Locale.Text("drawAtlas.PartOfTheModelTilesATextureOutside"));
            float pixel=Math.Clamp(value*extent,0.5f,extent-0.5f);
            BitConverter.TryWriteBytes(dest,(start+pixel)/total);
        }
        Write(uv[4..],tile.X,tile.Width,width);Write(uv[8..],tile.Y,tile.Height,height);
    }
    internal Stream Open(bool light)=>OpenRgba(light?"LightMap":"Diffuse");

    // If every tile uses BC7 at the same scale within this channel, copy the
    // author's compressed blocks directly, including every available aligned mip.
    internal Stream OpenChannel(string kind){
        var images=tiles.Select(pair=>{
            var file=pair.Key.Channel(kind);
            using var stream=file.Open();
            return (File:file,Tile:pair.Value,Header:NativeTextures.DdsHeader(stream));
        }).ToArray();
        var first=images[0];
        int sx=first.Tile.Width/first.Header.Width,sy=first.Tile.Height/first.Header.Height;
        if(sx<1 || sy<1 || width%sx!=0 || height%sy!=0 || images.Any(i=>i.Header.Format!=25 ||
            i.Tile.Width!=sx*i.Header.Width || i.Tile.Height!=sy*i.Header.Height || i.Tile.X%sx!=0 || i.Tile.Y%sy!=0))
            return OpenRgba(kind);
        int w=width/sx,h=height/sy,count=0,limit=images.Min(i=>i.Header.Levels);
        while(count<limit){
            int align=4<<count;
            if(images.Any(i=>i.Tile.X/sx%align!=0 || i.Tile.Y/sy%align!=0 || i.Header.Width%align!=0 || i.Header.Height%align!=0))break;
            count++;
        }
        if(count==0)return OpenRgba(kind);
        var bytes=new byte[148+TextureMipChain.Bc7Size(w,h,count)];
        void Put(int at,int value)=>BitConverter.TryWriteBytes(bytes.AsSpan(at,4),value);
        "DDS "u8.CopyTo(bytes);Put(4,124);Put(8,0xA1007);Put(12,h);Put(16,w);Put(20,TextureMipChain.Bc7Size(w,h,1));
        Put(28,count);Put(76,32);Put(80,4);"DX10"u8.CopyTo(bytes.AsSpan(84));Put(108,count==1?0x1000:0x401008);
        Put(128,kind=="Diffuse"?99:98);Put(132,3);Put(140,1);
        foreach(var image in images){
            using var stream=image.File.Open();
            var input=NativeTextures.ReadDds(stream,out _,out _,out _,out _);
            int source=0,level=148;
            for(int i=0;i<count;i++){
                int row=(w>>i)/4*16,tileRow=(image.Header.Width>>i)/4*16,rows=(image.Header.Height>>i)/4;
                int dest=level+((image.Tile.Y/sy>>i)/4)*row+((image.Tile.X/sx>>i)/4)*16;
                for(int y=0;y<rows;y++,source+=tileRow,dest+=row)Buffer.BlockCopy(input,source,bytes,dest,tileRow);
                level+=row*((h>>i)/4);
            }
        }
        return new MemoryStream(bytes,false);
    }
    internal Stream MaskTile(DrawMaterial material,ImportFile mask)=>OpenRgba("Mask",m=>m==material?mask:null);
    internal Stream OpenMasks()=>OpenRgba("Mask",m=>m.Mask);
    Stream OpenRgba(string kind,Func<DrawMaterial,ImportFile> select=null){
        const int header=148;
        int size=0;for(int i=0;i<levels;i++)size+=4*(width>>i)*(height>>i);
        var bytes=new byte[header+size];
        void Put(int offset,int n)=>BitConverter.TryWriteBytes(bytes.AsSpan(offset,4),n);
        "DDS "u8.CopyTo(bytes);Put(4,124);Put(8,0x2100f);Put(12,height);Put(16,width);Put(20,4*width);
        Put(28,levels);Put(76,32);Put(80,4);"DX10"u8.CopyTo(bytes.AsSpan(84));Put(108,0x401008);
        Put(128,kind=="Diffuse"?29:28);Put(132,3);Put(140,1);
        foreach(var (material,tile) in tiles){
            var file=select==null?material.Channel(kind):select(material);
            if(file==null)continue;
            using var stream=file.Open();
            var raw=NativeTextures.ReadDds(stream,out int w,out int h,out int mips,out int format);
            int offset=0;
            while(mips>1 && w/2>=tile.Width && h/2>=tile.Height){
                offset+=format==25?TextureMipChain.Bc7Size(w,h,1):4*w*h;
                w=Math.Max(1,w/2);h=Math.Max(1,h/2);mips--;
            }
            var decoded=PreviewTexture.Decode(raw,offset,raw.Length-offset,w,h,1,default,format,8192);
            w=decoded.Width;h=decoded.Height;
            for(int y=0;y<tile.Height;y++){
                int src=(int)((y+0.5)*h/tile.Height)*w;
                int dst=header+4*((tile.Y+y)*width+tile.X);
                for(int x=0;x<tile.Width;x++,dst+=4){
                    int color=decoded.Pixels[src+(int)((x+0.5)*w/tile.Width)];
                    if(w>tile.Width || h>tile.Height){
                        int x0=x*w/tile.Width,x1=Math.Max(x0+1,(x+1)*w/tile.Width);
                        int y0=y*h/tile.Height,y1=Math.Max(y0+1,(y+1)*h/tile.Height);
                        long r=0,g=0,b=0,a=0;int n=(x1-x0)*(y1-y0);
                        for(int yy=y0;yy<y1;yy++)for(int xx=x0;xx<x1;xx++){
                            int sample=decoded.Pixels[yy*w+xx];
                            a+=(uint)sample>>24;r+=sample>>16&255;g+=sample>>8&255;b+=sample&255;
                        }
                        color=(int)((a/n)<<24|(r/n)<<16|(g/n)<<8|(b/n));
                    }
                    bytes[dst]=(byte)(color>>16);bytes[dst+1]=(byte)(color>>8);bytes[dst+2]=(byte)color;bytes[dst+3]=(byte)(color>>24);
                }
            }
        }
        int from=header,span=width,rows=height;
        for(int mip=1;mip<levels;mip++){
            int next=from+span*rows*4,at=next;
            for(int y=0;y<rows;y+=2)for(int x=0;x<span;x+=2){
                int p=from+4*(span*y+x),q=p+span*4;
                for(int c=0;c<4;c++)bytes[at++]=(byte)((bytes[p+c]+bytes[p+4+c]+bytes[q+c]+bytes[q+4+c]+2)/4);
            }
            from=next;span/=2;rows/=2;
        }
        return new MemoryStream(bytes,false);
    }
}
