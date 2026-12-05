using System.Numerics;

namespace SkinSwitchNative;

// A compact UV island can occupy only a sixteenth of a packed material. Decode
// its own tile at preview resolution without retaining the full-size atlas.
internal readonly record struct PreviewTile(int Divisor,int X,int Y){
    internal static PreviewTile? For(PreviewVertex[] vertices,int[] indices){
        Vector2 lo=new(1),hi=Vector2.Zero;
        foreach(int index in indices){
            var uv=vertices[index].Uv;
            if(!(uv.X>=0 && uv.X<1 && uv.Y>=0 && uv.Y<1))return null;
            lo=Vector2.Min(lo,uv);hi=Vector2.Max(hi,uv);
        }
        foreach(int n in new[]{4,2}){
            int x=(int)(n*lo.X),y=(int)(n*lo.Y);
            if(x==(int)(n*hi.X) && y==(int)(n*hi.Y))return new(n,x,y);
        }
        return null;
    }
}
// The two BC7 partition families and their shortened-index texels are format constants.
// Reference tables: https://github.com/iOrange/bcdec (Sergii Kudlai, public-domain option).
internal sealed record PreviewTexture(int Width,int Height,int[] Pixels,PreviewTile? Tile=null) {
    static readonly uint[] Subsets=[
        0x50505050, 0x40404040, 0x54545454, 0x54505040, 0x50404000, 0x55545450, 0x55545040, 0x54504000,
        0x50400000, 0x55555450, 0x55544000, 0x54400000, 0x55555440, 0x55550000, 0x55555500, 0x55000000,
        0x55150100, 0x00004054, 0x15010000, 0x00405054, 0x00004050, 0x15050100, 0x05010000, 0x40505054,
        0x00404050, 0x05010100, 0x14141414, 0x05141450, 0x01155440, 0x00555500, 0x15014054, 0x05414150,
        0x44444444, 0x55005500, 0x11441144, 0x05055050, 0x05500550, 0x11114444, 0x41144114, 0x44111144,
        0x15055054, 0x01055040, 0x05041050, 0x05455150, 0x14414114, 0x50050550, 0x41411414, 0x00141400,
        0x00041504, 0x00105410, 0x10541000, 0x04150400, 0x50410514, 0x41051450, 0x05415014, 0x14054150,
        0x41050514, 0x41505014, 0x40011554, 0x54150140, 0x50505500, 0x00555050, 0x15151010, 0x54540404,
        0xaa685050, 0x6a5a5040, 0x5a5a4200, 0x5450a0a8, 0xa5a50000, 0xa0a05050, 0x5555a0a0, 0x5a5a5050,
        0xaa550000, 0xaa555500, 0xaaaa5500, 0x90909090, 0x94949494, 0xa4a4a4a4, 0xa9a59450, 0x2a0a4250,
        0xa5945040, 0x0a425054, 0xa5a5a500, 0x55a0a0a0, 0xa8a85454, 0x6a6a4040, 0xa4a45000, 0x1a1a0500,
        0x0050a4a4, 0xaaa59090, 0x14696914, 0x69691400, 0xa08585a0, 0xaa821414, 0x50a4a450, 0x6a5a0200,
        0xa9a58000, 0x5090a0a8, 0xa8a09050, 0x24242424, 0x00aa5500, 0x24924924, 0x24499224, 0x50a50a50,
        0x500aa550, 0xaaaa4444, 0x66660000, 0xa5a0a5a0, 0x50a050a0, 0x69286928, 0x44aaaa44, 0x66666600,
        0xaa444444, 0x54a854a8, 0x95809580, 0x96969600, 0xa85454a8, 0x80959580, 0xaa141414, 0x96960000,
        0xaaaa1414, 0xa05050a0, 0xa0a5a5a0, 0x96000000, 0x40804080, 0xa9a8a9a8, 0xaaaaaa44, 0x2a4a5254
    ];
    static readonly ushort[] Anchors=[
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001,
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x8001,
        0x8001, 0x0005, 0x0101, 0x0005, 0x0005, 0x0101, 0x0101, 0x8001,
        0x0005, 0x0101, 0x0005, 0x0005, 0x0101, 0x0101, 0x0005, 0x0005,
        0x8001, 0x8001, 0x0041, 0x0101, 0x0005, 0x0101, 0x8001, 0x8001,
        0x0005, 0x0101, 0x0005, 0x0005, 0x0005, 0x8001, 0x8001, 0x0041,
        0x0041, 0x0005, 0x0041, 0x0101, 0x8001, 0x8001, 0x0005, 0x0005,
        0x8001, 0x8001, 0x8001, 0x8001, 0x8001, 0x0005, 0x0005, 0x8001,
        0x8009, 0x0109, 0x8101, 0x8009, 0x8101, 0x8009, 0x8009, 0x8101,
        0x8101, 0x8101, 0x8041, 0x8041, 0x8041, 0x8021, 0x8009, 0x0109,
        0x8009, 0x0109, 0x8101, 0x8009, 0x8009, 0x0109, 0x8041, 0x0501,
        0x0029, 0x8101, 0x0141, 0x0441, 0x8101, 0x8021, 0x8401, 0x8101,
        0x8101, 0x8009, 0x8009, 0x0421, 0x0441, 0x0501, 0x0301, 0x8401,
        0x8041, 0x8009, 0x8101, 0x8021, 0x8009, 0x8041, 0x8041, 0x8101,
        0x8009, 0x8009, 0x8021, 0x8021, 0x8021, 0x8101, 0x8021, 0x8401,
        0x8021, 0x8401, 0x8101, 0xa001, 0x8009, 0x9001, 0x8009, 0x0109
    ];
    static readonly int[] Colors=[4,6,5,7,5,7,7,5], Alpha=[0,0,0,0,6,8,7,5];
    static readonly int[][] Weights=[[],[],[0,21,43,64],[0,9,18,27,37,46,55,64],[0,4,9,13,17,21,26,30,34,38,43,47,51,55,60,64]];
    static int Bits(ref UInt128 bits,int count) {
        int value=(int)(bits & (uint)((1<<count)-1));
        bits>>=count;
        return value;
    }
    internal static void Block(ReadOnlySpan<byte> bytes,Span<int> pixels) {
        UInt128 bits=(UInt128)BitConverter.ToUInt64(bytes[8..])<<64 | BitConverter.ToUInt64(bytes);
        int mode=BitOperations.TrailingZeroCount((uint)(byte)bits);
        if(mode>7){pixels.Clear();return;}
        bits>>=mode+1;
        int sets=mode switch {0 or 2=>3,1 or 3 or 7=>2,_=>1};
        int partition=sets==1?0:Bits(ref bits,mode==0?4:6)+(sets==3?64:0);
        int rotation=mode is 4 or 5?Bits(ref bits,2):0;
        bool swap=mode==4 && Bits(ref bits,1)!=0;
        int count=sets*2;
        Span<int> endpoints=stackalloc int[24], extra=stackalloc int[6];
        bool hasP=mode is 0 or 1 or 3 or 6 or 7;
        for(int ch=0;ch<4;ch++)for(int e=0;e<count;e++)
            endpoints[4*e+ch]=Bits(ref bits,ch==3?Alpha[mode]:Colors[mode]);
        if(hasP)for(int e=0;e<count;e++)extra[e]=mode==1 && (e&1)!=0?extra[e-1]:Bits(ref bits,1);
        for(int e=0;e<count;e++)for(int ch=0;ch<4;ch++) {
            int at=4*e+ch,n=ch==3?Alpha[mode]:Colors[mode];
            if(n==0){endpoints[at]=255;continue;}
            int value=endpoints[at];
            if(hasP){value=(value<<1)|extra[e];n++;}
            value<<=8-n;
            endpoints[at]=value|(value>>n);
        }
        int indexBits=mode switch {0 or 1=>3,6=>4,_=>2}, second=mode switch {4=>3,5=>2,_=>0};
        Span<int> indices=stackalloc int[16], color=stackalloc int[4];
        int anchor=sets==1?1:Anchors[partition];
        for(int i=0;i<16;i++)indices[i]=Weights[indexBits][Bits(ref bits,indexBits-((anchor>>i)&1))];
        for(int i=0;i<16;i++){
            int offset=sets==1?0:8*(int)((Subsets[partition]>>(2*i))&3);
            int rgb=indices[i],alpha=second==0?rgb:Weights[second][Bits(ref bits,second-(i==0?1:0))];
            if(swap)(rgb,alpha)=(alpha,rgb);
            for(int ch=0;ch<4;ch++){
                int w=ch==3?alpha:rgb;
                color[ch]=((64-w)*endpoints[offset+ch]+w*endpoints[offset+ch+4]+32)>>6;
            }
            if(rotation!=0)(color[rotation-1],color[3])=(color[3],color[rotation-1]);
            pixels[i]=color[3]<<24|color[0]<<16|color[1]<<8|color[2];
        }
    }
    internal static PreviewTexture Decode(byte[] raw,int offset,int size,int w,int h,int levels,CancellationToken stop,int format=25,int limit=1024,PreviewTile? tile=null) {
        if(w is <1 or >16384 || h is <1 or >16384 || levels<1 || offset<0 || size<0 || (long)offset+size>raw.Length)
            throw new InvalidDataException(Locale.Text("previewTexture.InvalidPreviewTextureSize"));
        if(!BitOperations.IsPow2(w) || !BitOperations.IsPow2(h) || Math.Max(w,h)<=limit)tile=null;
        int divisor=tile?.Divisor??1;
        int Length()=>format==4?w*h*4:((w+3)/4)*((h+3)/4)*16;
        int length=Length();
        while(Math.Max(w,h)>limit*divisor && levels>1){
            offset+=length;size-=length;levels--;w=Math.Max(1,w/2);h=Math.Max(1,h/2);
            length=Length();
        }
        if(length>size)throw new InvalidDataException(Locale.Text("previewTexture.IncompletePreviewTexture"));
        // Some exports only contain the top mip. Limit the decoded working set as well.
        if(tile!=null && (w%(divisor*4)!=0 || h%(divisor*4)!=0)){
            // Very thin textures can run out of whole BC7 blocks on one axis.
            return Decode(raw,offset,size,w,h,levels,stop,format,limit);
        }
        int tileW=w/divisor,tileH=h/divisor,left=(tile?.X??0)*tileW,top=(tile?.Y??0)*tileH;
        int step=1;while(Math.Max(tileW,tileH)/step>limit)step*=2;
        int width=(tileW+step-1)/step,height=(tileH+step-1)/step;
        var result=new int[width*height];Span<int> block=stackalloc int[16];
        if(format==4){
            for(int y=0;y<height;y++){
                stop.ThrowIfCancellationRequested();
                for(int x=0;x<width;x++){
                    int at=offset+((top+y*step)*w+left+x*step)*4;
                    result[y*width+x]=raw[at+3]<<24|raw[at]<<16|raw[at+1]<<8|raw[at+2];
                }
            }
            return new(width,height,result,tile);
        }
        for(int y=0;y<tileH;y+=Math.Max(4,step)){
            stop.ThrowIfCancellationRequested();
            for(int x=0;x<tileW;x+=Math.Max(4,step)){
                int at=offset+(((top+y)/4)*((w+3)/4)+(left+x)/4)*16;
                Block(raw.AsSpan(at,16),block);
                for(int dy=0;dy<4 && y+dy<tileH;dy+=step)for(int dx=0;dx<4 && x+dx<tileW;dx+=step)
                    result[((y+dy)/step)*width+(x+dx)/step]=block[dy*4+dx];
            }
        }
        return new(width,height,result,tile);
    }
}
