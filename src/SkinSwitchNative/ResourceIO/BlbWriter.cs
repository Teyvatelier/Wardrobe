// Inverse of the BLB3 reader's prefix transform. Research implementation.
// Used with the local MIT-licensed AnimeStudio sources.
using System;
using System.IO;
using AnimeStudio;
public static class BlbWriter {
    static void LengthBytes(MemoryStream output,int n){while(n>=255){output.WriteByte(255);n-=255;}output.WriteByte((byte)n);}
    public static byte[] CompressLz4(byte[] raw){
        var table=new int[65536];Array.Fill(table,-1);using var output=new MemoryStream();int anchor=0,p=0;
        while(p<=raw.Length-12){
            uint v=BitConverter.ToUInt32(raw,p);int hash=(int)(unchecked(v*2654435761U)>>16),previous=table[hash];table[hash]=p;
            if(previous<0 || p-previous>65535 || BitConverter.ToUInt32(raw,previous)!=v){p++;continue;}
            int end=p+4;while(end<raw.Length-5 && raw[previous+end-p]==raw[end])end++;
            int literal=p-anchor,match=end-p-4;output.WriteByte((byte)((Math.Min(literal,15)<<4)|Math.Min(match,15)));
            if(literal>=15)LengthBytes(output,literal-15);output.Write(raw,anchor,literal);
            int offset=p-previous;output.WriteByte((byte)offset);output.WriteByte((byte)(offset>>8));if(match>=15)LengthBytes(output,match-15);
            for(int q=p+1;q<end && q<=raw.Length-4;q++){int h=(int)(unchecked(BitConverter.ToUInt32(raw,q)*2654435761U)>>16);table[h]=q;}
            p=end;anchor=p;
        }
        int tail=raw.Length-anchor;output.WriteByte((byte)(Math.Min(tail,15)<<4));if(tail>=15)LengthBytes(output,tail-15);output.Write(raw,anchor,tail);return output.ToArray();
    }
    static byte[] LiteralLz4(byte[] raw) {
        using var output=new MemoryStream();output.WriteByte((byte)(Math.Min(raw.Length,15)<<4));
        if(raw.Length>=15){int remaining=raw.Length-15;while(remaining>=255){output.WriteByte(255);remaining-=255;}output.WriteByte((byte)remaining);}
        output.Write(raw);return output.ToArray();
    }
    public static byte[] RepackPreservingBlocks(ProbeBundle bundle,byte[] before,byte[] after) {
        return RepackPreservingBlocks(bundle,before,after,bundle.Compression);
    }
    // An explicit codec change recompresses every block; Oodle input can be emitted as LZ4.
    public static byte[] RepackPreservingBlocks(ProbeBundle bundle,byte[] before,byte[] after,int outputCompression) {
        if(bundle.Nodes.Length!=1 || bundle.Nodes[0].Offset!=0 || bundle.Nodes[0].Size!=before.Length)throw new NotSupportedException("Single full-payload node required");
        if(outputCompression!=0 && outputCompression!=2 && outputCompression!=3)throw new NotSupportedException("Unsupported output compression for this writer");
        var original=File.ReadAllBytes(bundle.File);int hs=BitConverter.ToInt32(original,4);
        var header=Decode(bundle.KeyHeader,original.AsSpan(28,hs).ToArray());
        header[20]=(byte)outputCompression;
        int capacity=1<<header[21],count=checked((int)(((long)after.Length+capacity-1)/capacity));
        if(count<1 || count>100000)throw new NotSupportedException("Invalid resized block count");
        int last=checked(after.Length-(count-1)*capacity);
        long replacementTable=-1;
        if(count!=bundle.RawSizes.Length){
            if(BitConverter.ToInt32(header,12)!=0 || BitConverter.ToUInt32(header,16)!=0)throw new NotSupportedException("Resizing a container with auxiliary blob data is unsupported");
            int oldFlags=checked((int)(48+BitConverter.ToInt64(header,48)));uint flags=BitConverter.ToUInt32(header,oldFlags);
            replacementTable=(header.Length+7L)&~7L;
            int newFlags=checked((int)replacementTable+count*4);
            Array.Resize(ref header,checked(newFlags+4));
            BitConverter.GetBytes(flags).CopyTo(header,newFlags);BitConverter.GetBytes((long)newFlags-48).CopyTo(header,48);
        }
        using var body=new MemoryStream();var ends=new uint[count];int sourcePosition=(int)bundle.PayloadOffset,rawPosition=0;
        for(int i=0;i<count;i++){
            int size=i==count-1?last:capacity;
            if(outputCompression==bundle.Compression && i<bundle.RawSizes.Length && size==bundle.RawSizes[i] && before.AsSpan(rawPosition,size).SequenceEqual(after.AsSpan(rawPosition,size)))body.Write(original,sourcePosition,bundle.CompressedSizes[i]);
            else {var bytes=after.AsSpan(rawPosition,size).ToArray();if(outputCompression!=0){var compressed=CompressLz4(bytes);if(compressed.Length<size)bytes=compressed;else if(i==0)throw new NotSupportedException("First block cannot be emitted larger than its raw size");}body.Write(Encode(bundle.KeyHeader,bytes));}
            ends[i]=(uint)body.Length;if(i<bundle.CompressedSizes.Length)sourcePosition+=bundle.CompressedSizes[i];rawPosition+=size;
        }
        using(var stream=new MemoryStream(header))using(var r=new BinaryReader(stream))using(var w=new BinaryWriter(stream)){
            w.Write(checked((uint)(28L+header.Length+body.Length)));w.Write(last);
            stream.Position=32;long blockTable=stream.Position+r.ReadInt64();long nodeTable=stream.Position+r.ReadInt64();
            if(replacementTable>=0){blockTable=replacementTable;stream.Position=24;w.Write(count);stream.Position=32;w.Write(blockTable-32);}
            stream.Position=blockTable;foreach(uint end in ends)w.Write(end);
            stream.Position=nodeTable+4;w.Write(after.Length);
        }
        using var output=new MemoryStream();var prefix=original.AsSpan(0,28).ToArray();BitConverter.GetBytes(header.Length).CopyTo(prefix,4);output.Write(prefix);output.Write(Encode(bundle.KeyHeader,header));body.Position=0;body.CopyTo(output);return output.ToArray();
    }
    public static byte[] PatchChangedBlocks(ProbeBundle bundle,byte[] before,byte[] after) {
        if(before.Length!=after.Length)throw new NotSupportedException("Payload size must stay unchanged");
        var original=File.ReadAllBytes(bundle.File);int hs=BitConverter.ToInt32(original,4);
        var header=Decode(bundle.KeyHeader,original.AsSpan(28,hs).ToArray());
        if(BitConverter.ToUInt32(header,0)!=original.Length)throw new InvalidDataException("Unexpected container size");
        using var body=new MemoryStream();int rawPosition=0,filePosition=checked((int)bundle.PayloadOffset);
        var ends=new uint[bundle.RawSizes.Length];
        for(int i=0;i<bundle.RawSizes.Length;i++){
            int rs=bundle.RawSizes[i],cs=bundle.CompressedSizes[i];
            var source=before.AsSpan(rawPosition,rs);var changed=after.AsSpan(rawPosition,rs);
            if(source.SequenceEqual(changed))body.Write(original,filePosition,cs);
            else{
                if(i==0 && bundle.Compression!=0)throw new NotSupportedException("Changing the first block needs an explicit compression change");
                // Equal compressed/raw sizes mark this block uncompressed in the BLB3 reader.
                body.Write(Encode(bundle.KeyHeader,changed.ToArray()));
            }
            ends[i]=checked((uint)body.Length);rawPosition+=rs;filePosition+=cs;
        }
        if(rawPosition!=before.Length || filePosition!=original.Length)throw new InvalidDataException("Block ranges mismatch");
        using(var stream=new MemoryStream(header))using(var r=new BinaryReader(stream))using(var w=new BinaryWriter(stream)){
            w.Write(checked((uint)(bundle.PayloadOffset+body.Length)));stream.Position=32;long bo=stream.Position+r.ReadInt64();stream.Position=bo;foreach(uint end in ends)w.Write(end);
        }
        using var output=new MemoryStream();output.Write(original,0,28);output.Write(Encode(bundle.KeyHeader,header));body.Position=0;body.CopyTo(output);return output.ToArray();
    }
    public static byte[] RepackSingleNode(ProbeBundle bundle,byte[] payload) { throw new NotSupportedException("Withdrawn: single-block repack produced an invalid block-capacity header. Use RepackPreservingBlocks."); }
    static byte Mul(int a,int b) {int result=0;while(b!=0){if((b&1)!=0)result^=a;a<<=1;if((a&256)!=0)a^=0x11b;b>>=1;}return (byte)result;}
    static void Round(byte[] s,byte[] keys,int round){for(int i=0;i<4;i++)for(int j=0;j<4;j++)s[i*4+j]^=keys[i+j*4+round*16];}
    static void ShiftInverse(byte[] s){int[] p={0,5,10,15,4,9,14,3,8,13,2,7,12,1,6,11};var t=(byte[])s.Clone();for(int i=0;i<16;i++)s[p[i]]=t[i];}
    static void SubInverse(byte[] s){var inverse=new byte[256];var seen=new bool[256];for(int i=0;i<256;i++){int n=i^CryptoHelper.Blb3AESSBox[i];if(seen[n])throw new InvalidDataException("Noninvertible AES substitution");seen[n]=true;inverse[n]=(byte)i;}for(int i=0;i<16;i++)s[i]=inverse[s[i]];}
    static void MixInverse(byte[] s){for(int o=0;o<16;o+=4){byte a=s[o],b=s[o+1],c=s[o+2],d=s[o+3];s[o]=(byte)(Mul(a,14)^Mul(b,11)^Mul(c,13)^Mul(d,9));s[o+1]=(byte)(Mul(a,9)^Mul(b,14)^Mul(c,11)^Mul(d,13));s[o+2]=(byte)(Mul(a,13)^Mul(b,9)^Mul(c,14)^Mul(d,11));s[o+3]=(byte)(Mul(a,11)^Mul(b,13)^Mul(c,9)^Mul(d,14));}}
    static void AesInverse(Span<byte> block,byte[] key){var s=block.ToArray();var keys=BlbAES.Expand(key);Round(s,keys,10);ShiftInverse(s);SubInverse(s);for(int round=9;round>=1;round--){Round(s,keys,round);MixInverse(s);ShiftInverse(s);SubInverse(s);}Round(s,keys,0);s.CopyTo(block);}
    static byte GMul(int a,int b)=>a==0||b==0?(byte)0:CryptoHelper.GF256Exp[(CryptoHelper.GF256Log[a]+CryptoHelper.GF256Log[b])%255];
    static void ScrambleInverse(Span<byte> block){
        for(int round=2;round>=0;round--){var previous=new byte[16];var used=new bool[16];
            for(int j=0;j<16;j++){
                int k=CryptoHelper.Blb3ShiftRow[(2-round)*16+j],ix=j%8;bool found=false;
                for(int x=0;x<256;x++)if((byte)(CryptoHelper.Blb3Key[ix]^CryptoHelper.Blb3SBox[(j%4*256)|GMul(CryptoHelper.Blb3Mul[ix],x)])==block[j]){if(found)throw new InvalidDataException("Ambiguous scramble inverse");previous[k]=(byte)x;found=true;}
                if(!found||used[k])throw new InvalidDataException("Invalid scramble inverse");used[k]=true;
            } previous.CopyTo(block);
        }
    }
    static void Rc4Inverse(Span<byte> data){
        var s=(byte[])CryptoHelper.Blb3RC4Key.Clone();int j=0;
        for(int i=0;i<256;i++){int t=data[i%8];j=(j+s[i]+t)%256;(s[i],s[j])=(s[j],s[i]);}
        int a=0;j=0;
        for(int pos=16;pos<data.Length;pos++){a=(a+1)%256;j=(j+s[a])%256;(s[a],s[j])=(s[j],s[a]);byte k=s[(s[j]+s[a])%256];int mode=data[(a%8)+8]%3;data[pos]=mode==0?(byte)(data[pos]^k):mode==1?unchecked((byte)(data[pos]+k)):unchecked((byte)(data[pos]-k));}
    }
    public static byte[] Encode(byte[] key,byte[] decoded){
        if(key.Length!=16)throw new ArgumentException("Header must be 16 bytes");
        var result=(byte[])decoded.Clone();var prefix=result.AsSpan(0,Math.Min(128,result.Length));
        if(prefix.Length>=16){ScrambleInverse(prefix[..16]);if(prefix.Length>16)Rc4Inverse(prefix);AesInverse(prefix[..16],key);}
        for(int i=0;i<Math.Min(prefix.Length,16);i++)prefix[i]^=key[i];
        return result;
    }
    public static byte[] Decode(byte[] key,byte[] encoded){var b=(byte[])encoded.Clone();BlbUtils.Decrypt(key,b);return b;}
    public static byte[] RepackSamePayloadSize(ProbeBundle bundle,byte[] payload){
        // Preserve header layout and directory offsets; emit uncompressed blocks.
        // Variable-sized serialized assets require a separate metadata rebuild.
        long sum=0;foreach(int size in bundle.RawSizes)sum+=size;
        if(payload.LongLength!=sum)throw new NotSupportedException("Payload length must be preserved");
        var original=File.ReadAllBytes(bundle.File);int hs=BitConverter.ToInt32(original,4);var header=Decode(bundle.KeyHeader,original.AsSpan(28,hs).ToArray());
        using var stream=new MemoryStream(header);using var reader=new BinaryReader(stream);using var writer=new BinaryWriter(stream);
        stream.Position=0;uint stated=reader.ReadUInt32();
        if(stated!=original.Length)throw new NotSupportedException("Unexpected bundle size convention");
        stream.Position=0;writer.Write(checked((uint)(28+hs+payload.Length)));
        stream.Position=20;writer.Write((byte)0);
        stream.Position=32;long blockOffset=stream.Position+reader.ReadInt64();
        stream.Position=blockOffset;uint cumulative=0;foreach(int size in bundle.RawSizes){cumulative=checked(cumulative+(uint)size);writer.Write(cumulative);}
        using var output=new MemoryStream();output.Write(original,0,28);output.Write(Encode(bundle.KeyHeader,header));
        int position=0;foreach(int size in bundle.RawSizes){output.Write(Encode(bundle.KeyHeader,payload.AsSpan(position,size).ToArray()));position+=size;}
        return output.ToArray();
    }
}

