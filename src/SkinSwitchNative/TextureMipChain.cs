namespace SkinSwitchNative;

internal static class TextureMipChain {
    static readonly float[] Linear=Enumerable.Range(0,256).Select(i=>{
        float s=i/255f;return s<=0.04045f?s/12.92f:MathF.Pow((s+0.055f)/1.055f,2.4f);
    }).ToArray();
    static byte Channel(double value,bool srgb){
        if(srgb)value=255*(value<=0.0031308?12.92*value:1.055*Math.Pow(value,1/2.4)-0.055);
        return (byte)Math.Clamp((int)Math.Round(value),0,255);
    }
    // Filter straight RGB even where alpha is zero. On character textures alpha
    // may control a shader parameter independently of the visible color.
    static byte[] ResizeAxis(byte[] pixels,int offset,int width,int height,int length,bool horizontal,bool srgb){
        int src=horizontal?width:height;
        int w=horizontal?length:width,h=horizontal?height:length;
        var resized=new byte[checked(4*w*h)];
        double scale=(double)src/length;
        Parallel.For(0,h,y=>{
            Span<double> sum=stackalloc double[4];
            for(int x=0;x<w;x++){
                int i=horizontal?x:y;
                double begin=scale>=1?i*scale:Math.Clamp((i+0.5)*scale-0.5,0,src-1);
                double end=Math.Min(src,begin+Math.Max(scale,1));
                sum.Clear();
                for(int j=(int)begin;j<(int)Math.Ceiling(end);j++){
                    double weight=Math.Min(j+1,end)-Math.Max(j,begin);
                    int at=offset+4*(horizontal?y*width+j:j*width+x);
                    for(int c=0;c<4;c++){byte v=pixels[at+c];sum[c]+=weight*(srgb && c<3?Linear[v]:v);}
                }
                int dest=4*(y*w+x);
                for(int c=0;c<4;c++)resized[dest+c]=Channel(sum[c]/(end-begin),srgb && c<3);
            }
        });
        return resized;
    }
    static byte[] Resize(byte[] pixels,int offset,int width,int height,int w,int h,bool srgb){
        bool horizontalFirst=(long)w*height<=(long)width*h;
        for(int pass=0;pass<2;pass++){
            bool horizontal=pass==0?horizontalFirst:!horizontalFirst;
            if(horizontal?width==w:height==h)continue;
            pixels=ResizeAxis(pixels,offset,width,height,horizontal?w:h,horizontal,srgb);offset=0;
            if(horizontal)width=w;else height=h;
        }
        return pixels;
    }
    internal static int Bc7Size(int width,int height,int levels){
        int size=0;
        for(int i=0;i<levels;i++)size=checked(size+16*((Math.Max(1,width>>i)+3)/4)*((Math.Max(1,height>>i)+3)/4));
        return size;
    }
    static byte[] DecodeBc7(byte[] source,int offset,int width,int height){
        int columns=(width+3)/4;
        var rgba=new byte[checked(4*width*height)];
        Parallel.For(0,(height+3)/4,row=>{
            Span<int> block=stackalloc int[16];
            for(int col=0;col<columns;col++){
                PreviewTexture.Block(source.AsSpan(offset+16*(row*columns+col),16),block);
                for(int y=0;y<4 && row*4+y<height;y++)for(int x=0;x<4 && col*4+x<width;x++){
                    int pixel=block[4*y+x],at=4*((row*4+y)*width+col*4+x);
                    rgba[at]=(byte)(pixel>>16);rgba[at+1]=(byte)(pixel>>8);
                    rgba[at+2]=(byte)pixel;rgba[at+3]=(byte)(pixel>>24);
                }
            }
        });
        return rgba;
    }
    internal static byte[] Fit(byte[] source,int width,int height,int levels,int targetW,int targetH,int targetLevels,bool srgb,int format){
        var output=new byte[Bc7Size(targetW,targetH,targetLevels)];
        int at=0,srcAt=0,srcLevel=0,oldW=0,oldH=0,oldAt=0;
        byte[] previous=null;
        for(int i=0;i<targetLevels;i++){
            int w=Math.Max(1,targetW>>i),h=Math.Max(1,targetH>>i);
            // Keep authored mips whenever they have sufficient resolution on both axes.
            while(srcLevel+1<levels && Math.Max(1,width/2)>=w && Math.Max(1,height/2)>=h){
                srcAt+=format==25?Bc7Size(width,height,1):4*width*height;
                srcLevel++;width=Math.Max(1,width/2);height=Math.Max(1,height/2);
            }
            if(format==25 && width==w && height==h){
                int length=Bc7Size(w,h,1);
                source.AsSpan(srcAt,length).CopyTo(output.AsSpan(at));
                at+=length;previous=null;continue;
            }
            bool usePrevious=previous!=null && width>=oldW && height>=oldH;
            var input=usePrevious?previous:source;int start=usePrevious?oldAt:srcAt;
            int fromW=usePrevious?oldW:width,fromH=usePrevious?oldH:height;
            if(format==25 && !usePrevious){input=DecodeBc7(source,srcAt,width,height);start=0;}
            if(fromW!=w || fromH!=h){input=Resize(input,start,fromW,fromH,w,h,srgb);start=0;}
            TextureBc7.Encode(input,start,w,h,output,at);
            at+=Bc7Size(w,h,1);previous=input;oldAt=start;oldW=w;oldH=h;
        }
        return output;
    }
}
