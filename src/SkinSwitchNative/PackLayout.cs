namespace SkinSwitchNative;

internal record PackedReplacement(Slot Slot,int Offset,int Length,int Extent);

internal static class PackLayout {
    internal static void CopyUntil(FileStream source,FileStream dest,long end,byte[] buffer){
        if(end<source.Position || end>source.Length)throw new InvalidDataException(Locale.Text("packLayout.ResourceRangesOverlapInTheGamePackage"));
        while(source.Position<end){
            int count=(int)Math.Min(end-source.Position,buffer.Length);
            source.ReadExactly(buffer.AsSpan(0,count));dest.Write(buffer,0,count);
        }
    }

    // Class 1208 stores one location table per physical block. Each row carries
    // the metadata extent. The streamed payload can extend to the following row.
    internal static void RepointIndex(string stock,string output,bool persistent,List<PackedReplacement> replacements){
        var bundle=BlbProbe.Inspect(stock);var before=BlbProbe.Extract(bundle);
        var after=(byte[])before.Clone();
        var byBlock=replacements.GroupBy(r=>int.Parse(Path.GetFileNameWithoutExtension(r.Slot.File),System.Globalization.CultureInfo.InvariantCulture))
            .ToDictionary(g=>g.Key,g=>g.OrderBy(r=>r.Slot.Offset).ToArray());
        foreach(var (block,first,count) in LocationTables(before)){
            if(!byBlock.Remove(block,out var edits))continue;
            int next=0,shift=0,previousEnd=0,prevExtentEnd=0;
            for(int row=0;row<count;row++){
                int at=first+12*row,offset=BitConverter.ToInt32(before,at+4),extent=BitConverter.ToInt32(before,at+8);
                if(offset<previousEnd || offset<prevExtentEnd || extent<0)throw new InvalidDataException(Locale.Text("packLayout.UnknownGameResourceStreamingOrder"));
                int position=checked(offset+shift);
                prevExtentEnd=checked(offset+extent);
                if(next<edits.Length && offset==edits[next].Slot.Offset){
                    var item=edits[next++];var slot=item.Slot;var location=persistent?slot.Persistent:slot.Streaming;
                    if(location[0]!=at || location[1]!=BitConverter.ToInt32(before,at) || extent!=slot.Extent || position!=item.Offset)
                        throw new InvalidDataException(Locale.Text("packLayout.TheResourceCatalogHasChanged", slot.Name));
                    BitConverter.TryWriteBytes(after.AsSpan(at+8,4),item.Extent);
                    previousEnd=checked(offset+slot.Length);
                    shift=checked(shift+item.Length-slot.Length);
                }
                if(position!=offset)BitConverter.TryWriteBytes(after.AsSpan(at+4,4),position);
            }
            if(next!=edits.Length)throw new InvalidDataException(Locale.Text("packLayout.TheCatalogIsMissingAReplacementResource"));
        }
        if(byBlock.Count!=0)throw new InvalidDataException(Locale.Text("packLayout.TheCatalogIsMissingAReplacementPackage"));
        File.WriteAllBytes(output,BlbWriter.PatchChangedBlocks(bundle,before,after));
        if(!BlbProbe.Extract(BlbProbe.Inspect(output)).AsSpan().SequenceEqual(after))
            throw new InvalidDataException(Locale.Text("packLayout.ResourceCatalogVerificationFailed"));
    }

    internal static IEnumerable<(int Block,int First,int Count)> LocationTables(byte[] raw){
        var obj=SerializedProbe.Objects(raw).Single(o=>o.ClassID==1208);
        using var reader=new BinaryReader(new MemoryStream(raw));
        var stream=reader.BaseStream;stream.Position=obj.Offset+4;
        long end=(long)obj.Offset+obj.Size;
        int Count(){int n=reader.ReadInt32();return n>=0?n:throw new InvalidDataException(Locale.Text("packLayout.DamagedResourceTable"));}
        void Skip(long bytes){
            if(bytes>end-stream.Position)throw new InvalidDataException(Locale.Text("packLayout.TheTableExtendsBeyondTheCatalog"));
            stream.Position+=bytes;
        }
        int n=Count();
        for(int i=0;i<n;i++){Skip(Count());Skip(Count());}
        n=Count();for(int i=0;i<n;i++){Skip(8);Skip(5L*reader.ReadByte());}
        n=Count();Skip(8);for(int i=0;i<n;i++){Skip(4);Skip(4L*Count());}
        Skip(4L*Count());Skip(4L*Count());
        n=Count();for(int i=0;i<n;i++){Skip(4);Skip(6L*Count());}
        n=Count();for(int i=0;i<n;i++){
            int block=reader.ReadInt32(),count=Count(),first=checked((int)stream.Position);
            Skip(12L*count);yield return(block,first,count);
        }
    }
}
