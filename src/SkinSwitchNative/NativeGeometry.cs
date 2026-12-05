using System.Buffers.Binary;
using System.Numerics;

namespace SkinSwitchNative;

internal record ImportFile(string Name, Func<Stream> Open,bool InitialPosition=false,bool UpdatedDuringPlay=false,string[] Sources=null,bool IsAtlas=false) {
    // The synthetic file name is part of the ordering used by older saved outfits.
    internal static ImportFile Hidden(string folder,string component) =>
        new(Path.Combine(folder,component+" (приховано)"),()=>Stream.Null){HiddenComponent=component};
    internal string HiddenComponent {get;private init;}
    internal string DisplayName => HiddenComponent==null?Name:
        Path.Combine(Path.GetDirectoryName(Name)??"",Locale.Text("modManifest.Hidden",HiddenComponent));
    internal bool IsEmpty(){
        using var stream=Open();
        return stream.ReadByte()==-1;
    }
    internal byte[] Bytes(int limit) {
        using var src=Open(); using var output=new MemoryStream();
        var block=new byte[65536]; int count;
        while ((count=src.Read(block))>0) {
            if (output.Length+count>limit) throw new InvalidDataException(Locale.Text("nativeGeometry.FileTooLargeInPackage", Name));
            output.Write(block,0,count);
        }
        return output.ToArray();
    }
}
internal record MeshLayout(long ObjectId,string Name,int IndexField,int UvStride,int LastBone);
internal record MeshHideRequest(string Anchor,string Hash,int[] First=null);
internal record PartFiles(MeshLayout Layout,ImportFile Positions,ImportFile Weights,ImportFile Uvs,(ImportFile File,int Width)[] Indices,MeshStyle Style=null,
    string ManifestFolder=null,MeshHideRequest[] Hides=null,bool UsesVerticalOffset=false,DrawMenu Menu=null,bool Hidden=false,bool HiddenInPreview=false,SurfaceMask[] Masks=null);

internal static class NativeGeometry {
    static int I(byte[] b,int at)=>BitConverter.ToInt32(b,at);
    static void Put(byte[] b,int at,int value)=>BitConverter.TryWriteBytes(b.AsSpan(at,4),value);
    static float F(byte[] b,int at)=>BitConverter.ToSingle(b,at);
    static int Align4(int n)=>(n+3)&~3;
    static int Align16(int n)=>(n+15)&~15;
    static void Require(bool value,string error) {if(!value)throw new InvalidDataException(error);}

    internal static Converted Convert(Slot slot,string stock,List<PartFiles> parts,string temp,string output,List<string> notes=null,bool allowPartial=false) {
        var original=new byte[slot.Length];
        using(var file=File.OpenRead(stock)){file.Position=slot.Offset;file.ReadExactly(original);}
        Require(Files.Hash(original)==slot.Sha,Locale.Text("nativeGeometry.TheOriginalModelResourceHasChanged"));
        var path=Path.Combine(temp,"input.blk");File.WriteAllBytes(path,original);
        var bundle=BlbProbe.Inspect(path);var before=BlbProbe.Extract(bundle);
        var objects=SerializedProbe.Objects(before);
        var updates=new Dictionary<long,byte[]>();
        foreach(var part in parts) {
            var obj=objects.Single(x=>x.ID==part.Layout.ObjectId && x.ClassID==43);
            Require(SerializedProbe.Name(before,obj)==part.Layout.Name,Locale.Text("nativeGeometry.TheModelNameHasChanged"));
            var mesh=before.AsSpan(obj.Offset,obj.Size).ToArray();
            var next=RewriteMesh(mesh,part,notes,allowPartial);
            if(!mesh.AsSpan().SequenceEqual(next)) updates.Add(obj.ID,next);
        }
        if(parts.Any(p=>p.Hides is {Length:>0}))AuxiliaryMeshes.Hide(before,objects,parts,updates,notes);
        if(updates.Count==0)return null;
        var after=ReplaceObjects(before,objects,updates);
        File.WriteAllBytes(output,BlbWriter.RepackPreservingBlocks(bundle,before,after,2));
        var check=BlbProbe.Inspect(output);
        Require(check.Nodes.Length==1 && check.Nodes[0].Path==bundle.Nodes[0].Path &&
            BlbProbe.Extract(check).AsSpan().SequenceEqual(after),Locale.Text("nativeGeometry.3DModelContainerVerificationFailed"));
        int chunks=0; long extent=bundle.PayloadOffset;
        while(extent<slot.Extent && chunks<bundle.CompressedSizes.Length) extent+=bundle.CompressedSizes[chunks++];
        Require(extent==slot.Extent && chunks>0,Locale.Text("nativeGeometry.UnknownModelReadRange"));
        int newExtent=checked((int)check.PayloadOffset+check.CompressedSizes.Take(chunks).Sum());
        return new Converted(slot.Name,Files.Hash(output),newExtent);
    }

    internal static byte[] ReplaceObjects(byte[] before,ProbeObject[] objects,Dictionary<long,byte[]> updates) {
        using var stream=new MemoryStream();
        var locations=new Dictionary<long,int>();int previous=0;
        foreach(var obj in objects.OrderBy(o=>o.Offset)) {
            stream.Write(before,previous,obj.Offset-previous);locations.Add(obj.ID,(int)stream.Position);
            if(updates.TryGetValue(obj.ID,out var bytes)) {
                stream.Write(bytes);stream.Write(new byte[(obj.Size-bytes.Length)&7]);
            } else stream.Write(before,obj.Offset,obj.Size);
            previous=obj.Offset+obj.Size;
        }
        stream.Write(before,previous,before.Length-previous);
        var result=stream.ToArray();int dataOffset=BinaryPrimitives.ReadInt32BigEndian(before.AsSpan(12));
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4),result.Length);
        foreach(var obj in objects) {
            Put(result,obj.OffsetField,locations[obj.ID]-dataOffset);
            if(updates.TryGetValue(obj.ID,out var bytes)) Put(result,obj.SizeField,bytes.Length);
        }
        var verified=SerializedProbe.Objects(result).ToDictionary(o=>o.ID);
        foreach(var obj in objects) {
            var check=verified[obj.ID];
            ReadOnlySpan<byte> expected=updates.TryGetValue(obj.ID,out var bytes)?bytes:before.AsSpan(obj.Offset,obj.Size);
            Require(check.ClassID==obj.ClassID && result.AsSpan(check.Offset,check.Size).SequenceEqual(expected),
                Locale.Text("nativeGeometry.AdjacentObjectsChangedDuringConversion"));
        }
        return result;
    }

    // LeoTools exports a size multiplier in the sum of the four bone weights.
    // A truncated weight set can also sum to less than one. Look for a common
    // factor in vertices with spare influence slots, or across the mesh when
    // the manifest explicitly calls Offset. Dropping influences cannot upscale.
    internal static float? WeightScale(byte[] weights,bool usesOffset) {
        if(weights.Length%32!=0)return null;
        var sums=new List<float>(weights.Length/32);
        var unsaturated=new List<float>();
        for(int at=0;at<weights.Length;at+=32) {
            float sum=0;int influences=0;
            for(int k=0;k<4;k++) {
                float w=F(weights,at+4*k);
                if(!float.IsFinite(w) || w<0)return null;
                if(w>0)influences++;
                sum+=w;
            }
            if(!float.IsFinite(sum))return null;
            if(influences==0)continue;
            sums.Add(sum);
            if(influences<4)unsaturated.Add(sum);
        }
        if(sums.Count==0)return null;
        bool hasReference=unsaturated.Count>=3;
        var reference=hasReference?unsaturated:sums;
        reference.Sort();float scale=reference[reference.Count/2];
        if(scale<=0.00001f || Math.Abs(scale-1f)<=0.0001f)return null;
        bool Close(float value)=>Math.Abs(value-scale)<=0.0001f*scale;
        if(!hasReference && !usesOffset && scale<1)return null;
        if(reference.Count(Close)<reference.Count*0.95 || sums.Any(v=>v>scale && !Close(v)))return null;
        if(!usesOffset && sums.Count(Close)<sums.Count*0.9)return null;
        return scale;
    }
    static byte[] RewriteMesh(byte[] stock,PartFiles part,List<string> notes,bool allowPartial) {
        var layout=part.Layout;int ib=layout.IndexField, groups=Align4(4+I(stock,0));
        if(part.Hidden){
            var result=(byte[])stock.Clone();
            Require(I(stock,groups)==part.Indices.Length,Locale.Text("nativeGeometry.TheHiddenModelSGroupCountHasChanged"));
            for(int i=0;i<part.Indices.Length;i++)Put(result,groups+8+48*i,0);
            return result;
        }
        int oldWeights=Align4(ib+4+I(stock,ib)), oldCount=I(stock,oldWeights);
        int header=oldWeights+4+oldCount*32, blob=header+12+I(stock,header+8)*4;
        int tailOffset=blob+4+I(stock,blob);
        Require(I(stock,groups)==part.Indices.Length && I(stock,header+4)==oldCount && I(stock,header+8)==8 &&
            I(stock,blob)==Align16(oldCount*40)+oldCount*layout.UvStride && stock.Length-tailOffset==220,
            Locale.Text("nativeGeometry.TheBaseModelFormatHasChanged"));
        const int maxVertices=1024*1024;
        var positions=part.Positions.Bytes(maxVertices*40);var weights=part.Weights.Bytes(maxVertices*32);var uvs=part.Uvs.Bytes(maxVertices*layout.UvStride);
        int vertices=positions.Length/40;
        if(positions.Length==0 && weights.Length==0 && uvs.Length==0){
            var indexed=part.Indices.FirstOrDefault(i=>!i.File.IsEmpty()).File;
            throw new InvalidDataException(indexed!=null
                ?Locale.Text("nativeGeometry.ContainsIndicesButAllVertexBuffersForAre", Path.GetFileName(indexed.Name), layout.Name)
                :Locale.Text("nativeGeometry.AllBuffersForAreEmptyTheIniDoes", layout.Name));
        }
        if(vertices==0 || positions.Length!=vertices*40 || weights.Length!=vertices*32 || uvs.Length!=vertices*layout.UvStride){
            static string Size(ImportFile file,int length,int stride)=>Path.GetFileName(file.Name)+
                (length%stride==0?Locale.Text("nativeGeometry.Vertices", length/stride):Locale.Text("nativeGeometry.BytesWithARecordSizeOfBytes", length, stride));
            throw new InvalidDataException(Locale.Text("nativeGeometry.CouldNotReadVerticesFor", layout.Name, string.Join(", ",Size(part.Positions,positions.Length,40),Size(part.Weights,weights.Length,32),Size(part.Uvs,uvs.Length,layout.UvStride))));
        }
        float? scale=WeightScale(weights,part.UsesVerticalOffset);
        if(scale.HasValue)notes?.Add(Locale.Text("nativeGeometry.ModelScaleFromTheBindingFile", scale.Value*100));
        int lastBone=layout.LastBone;
        // The catalog records the highest index used in the stock vertices. A rig can
        // have additional bones. Confirm the bind poses against the parallel name hashes.
        int shapes=groups+4+48*part.Indices.Length,poses=shapes+16;
        if(poses+4<=ib && stock.AsSpan(shapes,16).IndexOfAnyExcept((byte)0)<0){
            int count=I(stock,poses);
            if(count>lastBone && poses+8L+68L*count<=ib && I(stock,poses+4+64*count)==count)lastBone=count-1;
        }
        int repaired=0,redundant=0;
        var needsStockWeights=new List<int>();
        var unweighted=new bool[vertices];
        bool[] used=null;
        bool[] ReferencedVertices(){
            var result=new bool[vertices];
            foreach(var (file,width) in part.Indices){
                var bytes=file.Bytes(16*1024*1024);
                Require(width is 2 or 4 && bytes.Length%(3*width)==0,Locale.Text("nativeGeometry.InvalidIndexBuffer"));
                for(int i=0;i<bytes.Length;i+=width){
                    int v=width==2?BitConverter.ToUInt16(bytes,i):I(bytes,i);
                    Require((uint)v<(uint)vertices,Locale.Text("nativeGeometry.ATriangleIndexIsOutsideTheModel"));
                    result[v]=true;
                }
            }
            return result;
        }
        for(int v=0;v<vertices;v++) {
            for(int k=0;k<40;k+=4) Require(float.IsFinite(F(positions,v*40+k)),Locale.Text("nativeGeometry.InvalidVertexCoordinate"));
            for(int k=4;k<layout.UvStride;k+=4)Require(float.IsFinite(F(uvs,v*layout.UvStride+k)),Locale.Text("nativeGeometry.InvalidUvCoordinate"));
            float sum=0,missingWeight=0;
            for(int k=0;k<4;k++) {
                float weight=F(weights,v*32+k*4);int boneAt=v*32+16+k*4,bone=I(weights,boneAt);
                Require(weight>=0 && weight<=Math.Max(1,scale??1)*1.001f,Locale.Text("nativeGeometry.InvalidSkinningWeight"));
                if(bone<0 || bone>lastBone){
                    missingWeight+=weight;
                    Put(weights,boneAt,0);Put(weights,v*32+k*4,0);
                    continue;
                }
                sum+=weight;
            }
            if(missingWeight>0 && (used??=ReferencedVertices())[v]){
                if(sum==0 && allowPartial && scale==null && needsStockWeights.Count<vertices/50){
                    needsStockWeights.Add(v);continue;
                }
                // Preserve geometry only for isolated secondary influences. A primary
                // missing bone or a different rig needs an actual skeleton mapping.
                if(scale==null && Math.Abs(sum-1f)<=0.0001f)redundant++;
                else{
                    repaired++;
                    Require(allowPartial && sum>=3*missingWeight && repaired<=Math.Max(1,vertices/1000),
                        Locale.Text("nativeGeometry.TheModelRequiresBonesThatAreMissingFrom"));
                }
            }
            if(sum==0) {
                unweighted[v]=true;
                // Unused vertices still need valid skinning data in the native mesh.
                BitConverter.TryWriteBytes(weights.AsSpan(v*32,4),1f);
                weights.AsSpan(v*32+16,16).Clear();
                continue;
            }
            Require(sum>0.00001f && float.IsFinite(sum),Locale.Text("nativeGeometry.InvalidVertexWeightSum"));
            // Some exporters keep the four largest influences without normalizing them.
            if(missingWeight>0 || scale==null && Math.Abs(sum-1)>0.0001f){
                float targetSum=scale.HasValue?sum+missingWeight:1f;
                for(int k=0;k<4;k++){
                    int at=v*32+k*4;BitConverter.TryWriteBytes(weights.AsSpan(at,4),F(weights,at)/sum*targetSum);
                }
            }
        }
        if(needsStockWeights.Count>0){
            TransferNearbyWeights(stock,oldWeights+4,blob+4,oldCount,positions,weights,needsStockWeights,lastBone);
            notes?.Add(Locale.Text("nativeGeometry.VerticesInUseBonesMissingFromTheGame", needsStockWeights.Count, layout.Name));
        }
        if(repaired>0)notes?.Add(Locale.Text("nativeGeometry.AdjustedSkeletonBindingsForOfVerticesWeightsFor", repaired, vertices));
        if(redundant>0)notes?.Add(Locale.Text("nativeGeometry.ForVerticesWeightsOnExistingGameBonesAlready", redundant));
        var neighbors=new Dictionary<int,int>();
        if(allowPartial && unweighted.Contains(true)){
            Vector3 Point(int v)=>new(F(positions,v*40),F(positions,v*40+4),F(positions,v*40+8));
            foreach(var (file,width) in part.Indices){
                var raw=file.Bytes(16*1024*1024);
                Require(width is 2 or 4 && raw.Length%(3*width)==0,Locale.Text("nativeGeometry.InvalidIndexBuffer"));
                Span<int> corners=new int[3];
                for(int i=0;i<raw.Length;){
                    for(int k=0;k<3;k++,i+=width){
                        int v=width==2?BitConverter.ToUInt16(raw,i):I(raw,i);
                        Require((uint)v<(uint)vertices,Locale.Text("nativeGeometry.ATriangleIndexIsOutsideTheModel"));corners[k]=v;
                    }
                    foreach(int v in corners){
                        if(!unweighted[v])continue;
                        foreach(int candidate in corners)if(!unweighted[candidate] && (!neighbors.TryGetValue(v,out int old) ||
                            Vector3.DistanceSquared(Point(v),Point(candidate))<Vector3.DistanceSquared(Point(v),Point(old))))
                            neighbors[v]=candidate;
                    }
                }
            }
            if(neighbors.Count>Math.Max(1,vertices/100))neighbors.Clear();
            foreach(var (v,donor) in neighbors)Buffer.BlockCopy(weights,32*donor,weights,32*v,32);
            if(neighbors.Count>0)notes?.Add(Locale.Text("nativeGeometry.AssignedWeightsFromTheNearestConnectedOutfitVertices", neighbors.Count, layout.Name));
        }
        byte[] prefix=stock[..ib],tail=stock[tailOffset..];
        // Each native submesh has its own base vertex. Compact a large source
        // into contiguous local windows without truncating 32-bit source indices.
        List<int> packed=vertices>65536?new():null;
        Vector3 low=new(float.PositiveInfinity),high=new(float.NegativeInfinity);
        // Unity stores one index format for the whole mesh, including its smaller material groups.
        var indices=new List<int>();
        int incomplete=0,triangles=0,largestIndex=0;
        for(int group=0;group<part.Indices.Length;group++) {
            var (file,width)=part.Indices[group];var raw=file.Bytes(16*1024*1024);
            Require(raw.Length%(width*3)==0,Locale.Text("nativeGeometry.TheIndexListDoesNotFormTriangles"));
            int descriptor=groups+4+48*group,total=0,min=int.MaxValue,max=-1;
            Require(I(stock,descriptor+8)==0 && I(stock,descriptor+12)==0,Locale.Text("nativeGeometry.UnknownModelTopology"));
            Put(prefix,descriptor,indices.Count);
            int baseVertex=packed?.Count??0;
            var localIndices=packed==null?null:new Dictionary<int,int>();
            Put(prefix,descriptor+12,baseVertex);
            Vector3 localLow=new(float.PositiveInfinity),localHigh=new(float.NegativeInfinity);
            int ReadIndex(int at) {
                int v=width==2?BitConverter.ToUInt16(raw,at):I(raw,at);
                Require((uint)v<(uint)vertices,Locale.Text("nativeGeometry.ATriangleIndexIsOutsideTheModel"));
                return v;
            }
            Vector3 Position(int v)=>new(F(positions,40*v),F(positions,40*v+4),F(positions,40*v+8));
            void WriteIndex(int v) {
                int index=v;
                if(localIndices!=null && !localIndices.TryGetValue(v,out index)){
                    index=localIndices.Count;
                    localIndices.Add(v,index);packed.Add(v);
                }
                indices.Add(index);largestIndex=Math.Max(index,largestIndex);
                min=Math.Min(index+baseVertex,min);max=Math.Max(index+baseVertex,max);total++;
                var p=Position(v);
                localLow=Vector3.Min(localLow,p);localHigh=Vector3.Max(localHigh,p);
            }
            for(int j=0;j<raw.Length;j+=3*width) {
                int a=ReadIndex(j),b=ReadIndex(j+width),c=ReadIndex(j+2*width);
                triangles++;
                if(unweighted[a] && unweighted[b] && unweighted[c])continue;
                if(unweighted[a] && !neighbors.ContainsKey(a) || unweighted[b] && !neighbors.ContainsKey(b) || unweighted[c] && !neighbors.ContainsKey(c)) {
                    // A four-weight skinning transform collapses a fully zero-weight triangle
                    // to one point regardless of its bind-pose dimensions.
                    incomplete++;
                    continue;
                }
                WriteIndex(a);WriteIndex(b);WriteIndex(c);
            }
            Put(prefix,descriptor+4,total);
            Put(prefix,descriptor+16,total==0?0:min);Put(prefix,descriptor+20,total==0?0:max-min+1);
            if(total>0){Bounds(prefix,descriptor+24,localLow,localHigh);low=Vector3.Min(low,localLow);high=Vector3.Max(high,localHigh);}
        }
        Require(indices.Count>0,Locale.Text("nativeGeometry.TheModelContainsNoTriangles"));
        if(incomplete>0){
            Require(allowPartial && incomplete<=triangles/1000,Locale.Text("nativeGeometry.OfTrianglesHaveIncompleteSkeletonBindingsFixThe", incomplete, triangles));
            notes?.Add(Locale.Text("nativeGeometry.PartiallyImportedSkippedOfTrianglesBecauseTheirBone", layout.Name, incomplete, triangles));
        }
        if(packed!=null){
            byte[] Reorder(byte[] source,int stride) {
                var result=new byte[checked(packed.Count*stride)];
                for(int i=0;i<packed.Count;i++)Buffer.BlockCopy(source,packed[i]*stride,result,i*stride,stride);
                return result;
            }
            positions=Reorder(positions,40);weights=Reorder(weights,32);uvs=Reorder(uvs,layout.UvStride);
            vertices=packed.Count;
        }
        Bounds(tail,tail.Length-56,low,high);
        bool wide=largestIndex>ushort.MaxValue;
        if(wide){
            Require(ib>=groups+4+48*part.Indices.Length+4 && I(stock,ib-4)==0,
                Locale.Text("nativeGeometry.CouldNotIdentifyTheBaseModelSIndex"));
            Put(prefix,ib-4,1); // m_IndexFormat precedes the serialized index buffer length.
        }
        int indexWidth=wide?4:2;
        for(int group=0;group<part.Indices.Length;group++){
            int descriptor=groups+4+48*group;
            Put(prefix,descriptor,checked(I(prefix,descriptor)*indexWidth));
        }
        using var output=new MemoryStream();using var writer=new BinaryWriter(output);
        writer.Write(prefix);writer.Write(checked(indices.Count*indexWidth));
        if(wide){foreach(int index in indices)writer.Write(index);}
        else{foreach(int index in indices)writer.Write(checked((ushort)index));}
        writer.Write(new byte[(4-(int)(output.Position%4))%4]);writer.Write(vertices);writer.Write(weights);
        var vertexHeader=stock[header..blob];Put(vertexHeader,4,vertices);writer.Write(vertexHeader);
        int posSize=Align16(positions.Length);
        writer.Write(posSize+uvs.Length);writer.Write(positions);writer.Write(new byte[posSize-positions.Length]);writer.Write(uvs);
        writer.Write(tail);return output.ToArray();
    }

    // Only transfer a completely missing influence set to a nearby point on the
    // same stock mesh in bind pose. Never compare vertices across renderers or rigs.
    static void TransferNearbyWeights(byte[] stock,int weightAt,int positionAt,int count,byte[] positions,byte[] weights,List<int> missing,int lastBone){
        string error=Locale.Text("nativeGeometry.TheModelRequiresBonesThatAreMissingFrom");
        static Vector3 Point(byte[] data,int at)=>new(F(data,at),F(data,at+4),F(data,at+8));
        var points=Enumerable.Range(0,count).Select(i=>Point(stock,positionAt+40*i)).ToArray();
        var low=points.Aggregate(Vector3.Min);var high=points.Aggregate(Vector3.Max);
        float radius=Vector3.Distance(low,high)*0.0125f;
        Require(radius>0 && float.IsFinite(radius),error);
        (int X,int Y,int Z) Cell(Vector3 p)=>((int)MathF.Floor((p.X-low.X)/radius),
            (int)MathF.Floor((p.Y-low.Y)/radius),(int)MathF.Floor((p.Z-low.Z)/radius));
        var grid=Enumerable.Range(0,count).ToLookup(i=>Cell(points[i]));
        var donors=new Dictionary<Vector3,int>();
        foreach(int v in missing){
            var p=Point(positions,40*v);
            if(!donors.TryGetValue(p,out int donor)){
                Require(Vector3.Clamp(p,low-new Vector3(radius),high+new Vector3(radius))==p,error);
                var (x,y,z)=Cell(p);float best=radius*radius;donor=-1;
                for(int a=x-1;a<=x+1;a++)for(int b=y-1;b<=y+1;b++)for(int c=z-1;c<=z+1;c++)
                    foreach(int i in grid[(a,b,c)]){
                        float distance=Vector3.DistanceSquared(p,points[i]);
                        if(distance<best){best=distance;donor=i;}
                    }
                Require(donor>=0,error);
                int at=weightAt+32*donor;float sum=0;
                for(int k=0;k<4;k++){
                    float w=F(stock,at+4*k);int bone=I(stock,at+16+4*k);
                    Require(w>=0 && w<=1.001f && (w==0 || bone>=0 && bone<=lastBone),error);
                    sum+=w;
                }
                Require(MathF.Abs(sum-1)<0.001f,error);donors[p]=donor;
            }
            Buffer.BlockCopy(stock,weightAt+32*donor,weights,32*v,32);
        }
    }

    static void Bounds(byte[] data,int at,Vector3 low,Vector3 high) {
        var center=(low+high)*0.5f;var radius=(high-low)*0.5f;
        foreach(var value in new[]{center.X,center.Y,center.Z,radius.X,radius.Y,radius.Z}) {
            Require(float.IsFinite(value),Locale.Text("nativeGeometry.ModelBoundsAreOutOfRange"));
            BitConverter.TryWriteBytes(data.AsSpan(at,4),value);at+=4;
        }
    }
}
