using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SkinSwitchNative;

internal static class PngTexture {
    internal static bool IsTexture(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".png" or ".dds";

    // Keep the author's path for INI lookup. Present a straight-alpha BGRA DDS
    // stream to the same preview, atlas and conversion paths as native textures.
    internal static Stream Open(ImportFile file){
        byte[] input=file.Bytes(90*1024*1024);
        if(input.Length<33 || !input.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
            !input.AsSpan(12,4).SequenceEqual("IHDR"u8))throw new InvalidDataException(Locale.Text("pngTexture.InvalidPng", file.Name));
        int w=BinaryPrimitives.ReadInt32BigEndian(input.AsSpan(16)),h=BinaryPrimitives.ReadInt32BigEndian(input.AsSpan(20));
        if(w is <1 or >8192 || h is <1 or >8192 || 4L*w*h+148>90*1024*1024)
            throw new InvalidDataException(Locale.Text("pngTexture.PngDimensionsExceedTheSupportedTextureSize", file.Name));
        using var stream=new MemoryStream(input,false);
        using var bitmap=new Bitmap(stream);
        if(bitmap.Width!=w || bitmap.Height!=h)throw new InvalidDataException(Locale.Text("pngTexture.PngDimensionsDoNotMatch", file.Name));
        var data=new byte[148+w*h*4];
        void Put(int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),value);
        "DDS "u8.CopyTo(data);Put(4,124);Put(8,0x100f);Put(12,h);Put(16,w);Put(20,w*4);
        Put(28,1);Put(76,32);Put(80,4);"DX10"u8.CopyTo(data.AsSpan(84));Put(108,0x1000);
        Put(128,87);Put(132,3);Put(140,1);
        var bits=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        try{for(int y=0;y<h;y++)Marshal.Copy(bits.Scan0+y*bits.Stride,data,148+y*w*4,w*4);}
        finally{bitmap.UnlockBits(bits);}
        return new MemoryStream(data,false);
    }
}
