using System.Buffers.Binary;
using System.Numerics;

namespace SkinSwitchNative;

// One-subset BC7. Mode 6 has sixteen RGBA interpolation steps; mode 5 can
// preserve a material mask independently of the RGB endpoints.
internal static class TextureBc7 {
    static readonly int[] Steps4=[0,21,43,64],Steps16=[0,4,9,13,17,21,26,30,34,38,43,47,51,55,60,64];
    static Vector4 Channels(uint p)=>new((byte)p,(byte)(p>>8),(byte)(p>>16),(byte)(p>>24));
    static int Quantized(int n,int bits,int parity){
        if(bits==8)return n;
        if(parity>=0)return (n&254)|parity;
        int q=n>>1;return (q<<1)|(q>>6);
    }
    static Vector4 Endpoint(Vector4 v,bool independent){
        v=Vector4.Clamp(Vector4.Round(v),Vector4.Zero,new Vector4(255));
        int p=independent?-1:(int)v.W&1;
        return new(Quantized((int)v.X,7,p),Quantized((int)v.Y,7,p),Quantized((int)v.Z,7,p),
            Quantized((int)v.W,independent?8:7,p));
    }
    static int Farthest(ReadOnlySpan<Vector4> colors,Vector4 origin,bool rgbOnly){
        int best=0;float max=-1;
        for(int i=0;i<colors.Length;i++){
            var d=colors[i]-origin;if(rgbOnly)d.W=0;
            float distance=d.LengthSquared();
            if(distance>max){max=distance;best=i;}
        }
        return best;
    }
    static int Index(float fraction,int[] steps){
        fraction=Math.Clamp(fraction,0,1);
        int index=(int)MathF.Round(fraction*(steps.Length-1));
        float target=fraction*64;
        if(index>0 && target*2<steps[index]+steps[index-1])index--;
        else if(index+1<steps.Length && target*2>steps[index]+steps[index+1])index++;
        return index;
    }
    struct Bits {
        internal UInt128 Value;
        int count;
        internal void Put(int value,int width){Value|=(UInt128)(uint)value<<count;count+=width;}
    }
    static (UInt128 Data,float Error) Fit(ReadOnlySpan<Vector4> colors,bool independent,int rotation=0){
        int a=Farthest(colors,colors[0],independent),b=Farthest(colors,colors[a],independent);
        var lo=Endpoint(colors[a],independent);var hi=Endpoint(colors[b],independent);
        if(independent){
            lo.W=255;hi.W=0;
            foreach(var v in colors){lo.W=Math.Min(lo.W,v.W);hi.W=Math.Max(hi.W,v.W);}
        }
        Span<int> rgb=stackalloc int[16],alpha=stackalloc int[16];
        var steps=independent?Steps4:Steps16;
        (UInt128 Data,float Error) best=(0,float.MaxValue);
        for(int iteration=0;iteration<3;iteration++){
            var axis=hi-lo;if(independent)axis.W=0;
            float invLength=1/Math.Max(1,axis.LengthSquared());
            float error=0,aa=0,ab=0,bb=0;Vector4 va=default,vb=default;
            for(int i=0;i<16;i++){
                var v=colors[i];rgb[i]=Index(Vector4.Dot(v-lo,axis)*invLength,steps);
                float t=steps[rgb[i]]/64f,s=1-t;
                var delta=v-(lo+(hi-lo)*t);
                if(independent){
                    alpha[i]=Index((v.W-lo.W)/Math.Max(1,hi.W-lo.W),Steps4);
                    delta.W=v.W-(lo.W+(hi.W-lo.W)*Steps4[alpha[i]]/64);
                }
                error+=delta.LengthSquared();
                aa+=s*s;ab+=s*t;bb+=t*t;va+=v*s;vb+=v*t;
            }
            if(error>=best.Error)break;
            best=(Pack(lo,hi,independent,rotation,rgb,alpha),error);
            float det=aa*bb-ab*ab;
            if(error<1 || det<=0.0001f)break;
            var nextLo=(bb*va-ab*vb)/det;var nextHi=(aa*vb-ab*va)/det;
            if(independent){nextLo.W=lo.W;nextHi.W=hi.W;}
            lo=Endpoint(nextLo,independent);hi=Endpoint(nextHi,independent);
        }
        return best;
    }
    static UInt128 Pack(Vector4 lo,Vector4 hi,bool independent,int rotation,Span<int> rgb,Span<int> alpha){
        int maxIndex=independent?3:15;
        // The first texel has an implicit zero high bit in each index plane.
        if(rgb[0]>maxIndex/2){
            (lo,hi)=(hi,lo);
            if(independent)(lo.W,hi.W)=(hi.W,lo.W);
            for(int i=0;i<16;i++)rgb[i]=maxIndex-rgb[i];
        }
        if(independent && alpha[0]>=2){
            (lo.W,hi.W)=(hi.W,lo.W);for(int i=0;i<16;i++)alpha[i]=3-alpha[i];
        }
        var bits=new Bits();bits.Put(independent?32:64,independent?6:7);
        if(independent)bits.Put(rotation,2);
        for(int c=0;c<4;c++){
            int shift=independent && c==3?0:1;
            bits.Put((int)lo[c]>>shift,8-shift);bits.Put((int)hi[c]>>shift,8-shift);
        }
        if(!independent){bits.Put((int)lo.W&1,1);bits.Put((int)hi.W&1,1);}
        for(int i=0;i<16;i++)bits.Put(rgb[i],(independent?2:4)-(i==0?1:0));
        if(independent)for(int i=0;i<16;i++)bits.Put(alpha[i],i==0?1:2);
        return bits.Value;
    }
    internal static void Encode(byte[] rgba,int start,int width,int height,byte[] output,int offset){
        int blocks=(width+3)/4;
        Parallel.For(0,(height+3)/4,by=>{
            Span<Vector4> colors=stackalloc Vector4[16],rotated=stackalloc Vector4[16];
            for(int bx=0;bx<blocks;bx++){
                for(int y=0;y<4;y++)for(int x=0;x<4;x++){
                    int pixel=width*Math.Min(height-1,4*by+y)+Math.Min(width-1,4*bx+x);
                    colors[4*y+x]=Channels(BinaryPrimitives.ReadUInt32LittleEndian(rgba.AsSpan(start+4*pixel)));
                }
                var best=Fit(colors,false);
                if(best.Error!=0){
                    var split=Fit(colors,true);
                    if(split.Error<best.Error)best=split;
                }
                // One independent channel is useful for packed light maps and color edges.
                for(int c=0;c<3 && best.Error>16*4*4;c++){
                    for(int i=0;i<16;i++){
                        var v=colors[i];(v[c],v.W)=(v.W,v[c]);rotated[i]=v;
                    }
                    var split=Fit(rotated,true,c+1);
                    if(split.Error<best.Error)best=split;
                }
                BinaryPrimitives.WriteUInt128LittleEndian(output.AsSpan(offset+16*(by*blocks+bx)),best.Data);
            }
        });
    }
}
