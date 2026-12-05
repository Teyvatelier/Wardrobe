using System.Buffers.Binary;
using System.Text.Json;
using SkinSwitchNative;

record Location(int Block,int Offset,int Extent,int Field);
record NativeAsset(int Id,string File,Location Streaming,Location Persistent,int Length,string Sha,
    string Name,string Pixels,MeshLayout Mesh,string Indices,string Vertex,int[] Counts);

sealed class NativeIndex {
    internal Dictionary<int,Location> Entries=new();
    internal HashSet<int> Reach=new();
    internal Dictionary<int,HashSet<string>> Owners=new();
    internal Dictionary<int,Dictionary<string,int>> Depths=new();
    internal NativeIndex(byte[] raw,Dictionary<ulong,string> roots,bool graph) {
        using var r=new BinaryReader(new MemoryStream(raw));
        r.BaseStream.Position=SerializedProbe.Objects(raw).Single(o=>o.ClassID==1208).Offset+4;
        void Skip(long bytes)=>r.BaseStream.Seek(bytes,SeekOrigin.Current);
        int n=r.ReadInt32();
        for(int i=0;i<n;i++)for(int k=0;k<2;k++)Skip(r.ReadInt32());
        n=r.ReadInt32();
        for(int i=0;i<n;i++) {
            bool keep=roots.TryGetValue(r.ReadUInt64(),out var owner);int count=r.ReadByte();
            for(int j=0;j<count;j++){int tag=r.ReadByte();int id=r.ReadInt32();if(keep){Reach.Add(id);if(!Owners.ContainsKey(id))Owners[id]=[];Owners[id].Add(tag==0?owner:owner+"#"+tag);}}
        }
        var edges=new Dictionary<int,int[]>();n=r.ReadInt32();Skip(8);
        for(int i=0;i<n;i++){int id=r.ReadInt32(),k=r.ReadInt32();if(!graph){Skip(k*4L);continue;}
            var deps=new int[k];for(int j=0;j<k;j++)deps[j]=r.ReadInt32();edges[id]=deps;}
        var q=new Queue<(int Id,string Owner,int Depth)>(Owners.SelectMany(pair=>pair.Value.Select(o=>(pair.Key,o,0))));
        while(q.TryDequeue(out var node)){
            if(!Depths.TryGetValue(node.Id,out var distances))Depths[node.Id]=distances=new();
            distances[node.Owner]=node.Depth;
            if(edges.TryGetValue(node.Id,out var deps))foreach(int d in deps){
                Reach.Add(d);if(!Owners.TryGetValue(d,out var owners))Owners[d]=owners=[];
                if(owners.Add(node.Owner))q.Enqueue((d,node.Owner,node.Depth+1));}
        }
        for(int i=0;i<2;i++)Skip(r.ReadInt32()*4L);
        n=r.ReadInt32();for(int i=0;i<n;i++){r.ReadInt32();Skip(r.ReadInt32()*6L);}
        n=r.ReadInt32();for(int i=0;i<n;i++){int block=r.ReadInt32(),k=r.ReadInt32();
            for(int j=0;j<k;j++){int field=(int)r.BaseStream.Position,entry=r.ReadInt32(),offset=r.ReadInt32(),extent=r.ReadInt32();
                Entries[entry]=new(block,offset,extent,field);}}
    }
}

static class NativeScan {
    static int I(byte[] a,int at)=>BitConverter.ToInt32(a,at);
    internal static string Stock(string game,string rel) {
        string backup=Path.Combine(game,".skinswitch-native","original",rel);
        return File.Exists(backup)?backup:Path.Combine(game,"GenshinImpact_Data",rel);
    }
    internal static void Run(string game,string excel,string scratch,bool ownersOnly=false,string npcReferences=null) {
        Directory.CreateDirectory(scratch); NativeTextures.Init(scratch);
        var data=Path.Combine(game,"GenshinImpact_Data");
        var roots=new Dictionary<ulong,string>();
        var npcNames=npcReferences==null?null:Directory.GetDirectories(npcReferences).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var name in npcNames==null?new[]{"AvatarExcelConfigData","AvatarCostumeExcelConfigData"}:new[]{"NpcExcelConfigData"}) {
            using var list=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(excel,name+".json")));
            foreach(var avatar in list.RootElement.EnumerateArray()) {
                string owner;
                if(npcNames!=null){
                    if(!avatar.TryGetProperty("jsonName",out var config))continue;
                    owner=config.GetString()?.Split('_').Last();
                    if(!npcNames.Contains(owner))continue;
                }else if(name.StartsWith("AvatarCostume")) {
                    if(!avatar.TryGetProperty("jsonName",out var n))continue;
                    owner=n.GetString()?.Split('_').Last();
                }else{
                    int id=avatar.GetProperty("id").GetInt32();if(id<10000000 || id>=10000900 || !avatar.TryGetProperty("iconName",out var icon))continue;
                    owner=icon.GetString()?.Replace("UI_AvatarIcon_","");
                }
                if(string.IsNullOrWhiteSpace(owner))continue;
                foreach(var item in avatar.EnumerateObject())
                    if(item.Name is "prefabPathHash" or "prefabRemotePathHash" or "prefabPathRemoteHash" && item.Value.TryGetUInt64(out var hash))
                        roots[hash]=owner+(item.Name=="prefabPathHash"?"":"#remote");
            }
        }
        NativeIndex Index(string dir,bool graph)=>new(BlbProbe.Extract(BlbProbe.Inspect(Stock(game,dir+"/"+Profile.Index))),roots,graph);
        var streaming=Index("StreamingAssets",true);var persistent=Index("Persistent",true);
        Files.Save(Path.Combine(scratch,"owners.json"),streaming.Owners);
        Files.Save(Path.Combine(scratch,"depths.json"),streaming.Depths);
        if(ownersOnly)return;
        var files=Directory.GetFiles(Path.Combine(data,"StreamingAssets","AssetBundles","blocks"),"*.blk",SearchOption.AllDirectories)
            .GroupBy(Path.GetFileName).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var active=streaming.Reach.Union(persistent.Reach).Where(k=>streaming.Entries.ContainsKey(k)).OrderBy(k=>streaming.Entries[k].Block).ToArray();
        Console.WriteLine($"{roots.Count} prefab paths, {active.Length} reachable resources.");
        using var output=new StreamWriter(Path.Combine(scratch,"observed.jsonl"));
        var errors=new Dictionary<string,int>();int found=0,scanned=0;
        string temp=Path.Combine(scratch,"entry.blk");
        foreach(int id in active) {
            var s=streaming.Entries[id];persistent.Entries.TryGetValue(id,out var p);
            if(p==null || (s.Block,s.Offset,s.Extent)!=(p.Block,p.Offset,p.Extent) ||
                !files.TryGetValue(s.Block.ToString("D8")+".blk",out var path))continue;
            if(++scanned%3000==0)Console.WriteLine($"{scanned}/{active.Length}, {found} candidates");
            try {
                var rel=Path.GetRelativePath(data,path).Replace('\\','/');
                using var file=File.OpenRead(Stock(game,rel));file.Position=s.Offset;var head=new byte[28];file.ReadExactly(head);
                int hs=I(head,4);if(I(head,0)!=0x03626c42 || hs<56 || hs>2000000)continue;
                var packed=new byte[hs];file.ReadExactly(packed);var h=BlbWriter.Decode(head[12..],packed);
                int length=I(h,0),nodes=I(h,28);
                if(length<25000 || length>48*1024*1024 || nodes is not (1 or 2) || file.Length-s.Offset<length)continue;
                var entry=new byte[length];file.Position=s.Offset;file.ReadExactly(entry);
                File.WriteAllBytes(temp,entry);var b=BlbProbe.Inspect(temp);
                bool texture=nodes==2 && b.Nodes[1].Path==b.Nodes[0].Path+".resS";
                if(!texture && nodes>1)continue;
                var first=new ProbeBundle{File=b.File,PayloadOffset=b.PayloadOffset,CompressedSizes=[b.CompressedSizes[0]],RawSizes=[b.RawSizes[0]],KeyHeader=b.KeyHeader,Compression=b.Compression};
                var prefix=BlbProbe.Extract(first);
                if(prefix.Length<64 || BinaryPrimitives.ReadInt32BigEndian(prefix.AsSpan(8))!=17)continue;
                int type=texture?28:43;
                if(!HasType(prefix,type))continue;
                var raw=BlbProbe.Extract(b);var objs=SerializedProbe.Objects(raw);
                string sha=Files.Hash(entry);
                void Write(NativeAsset item){output.WriteLine(JsonSerializer.Serialize(item));found++;}
                foreach(var o in objs.Where(x=>x.ClassID==type)) {
                    var name=SerializedProbe.Name(raw,o);
                    if(texture) {
                        if(npcNames==null && !name.Contains("Avatar",StringComparison.OrdinalIgnoreCase))continue;
                        int f=o.Offset+4+((I(raw,o.Offset)+3)&~3);
                        int w=I(raw,f+8),hgt=I(raw,f+12);if(w<4 || w>8192 || hgt<4 || hgt>8192 || I(raw,f+20)!=25 ||
                            I(raw,f+16)!=b.Nodes[1].Size || I(raw,f+88)!=b.Nodes[1].Size)continue;
                        int mip=((w+3)/4)*((hgt+3)/4)*16;
                        if(mip>b.Nodes[1].Size)continue;
                        string sig=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw.AsSpan(b.Nodes[1].Offset,mip)));
                        Write(new(id,rel,s,p,length,sha,name,sig,null,null,null,null));
                    } else {
                        var m=raw.AsSpan(o.Offset,o.Size).ToArray();var info=Layout(m,o.ID,name);
                        if(info!=null)Write(new(id,rel,s,p,length,sha,name,null,info.Value.mesh,info.Value.indices,info.Value.vertex,info.Value.counts));
                    }
                }
            }catch(Exception ex) when(ex is InvalidDataException or NotSupportedException or EndOfStreamException or ArgumentException or OverflowException) {
                errors[ex.GetType().Name]=errors.GetValueOrDefault(ex.GetType().Name)+1;
            }
        }
        Console.WriteLine($"Scanned {scanned}, candidates {found}, skipped unreadable entries {JsonSerializer.Serialize(errors)}.");
    }
    static bool HasType(byte[] p,int type) {
        using var r=new BinaryReader(new MemoryStream(p));r.BaseStream.Position=20;
        while(r.ReadByte()!=0){}r.ReadInt32();bool tree=r.ReadBoolean();int count=r.ReadInt32();if(count<0||count>10000)return false;
        for(int i=0;i<count;i++){int c=r.ReadInt32();if(p[17]!=0)c=(BinaryPrimitives.ReverseEndianness(c)^0x23746FBE)-3;
            if(c==type)return true;
            r.BaseStream.Position+=3+(c==114?16:0)+16;
            if(tree){int nn=r.ReadInt32(),ns=r.ReadInt32();r.BaseStream.Position+=nn*24L+ns;}}
        return false;
    }
    internal static (MeshLayout mesh,string indices,string vertex,int[] counts)? Layout(byte[] m,long id,string name) {
        int g=(I(m,0)+7)&~3, groups=I(m,g);
        if(groups<1||groups>64||g+4+groups*48>m.Length)return null;
        var counts=new int[groups];int num=0;
        for(int i=0;i<groups;i++){int d=g+4+i*48;counts[i]=I(m,d+4);
            if(I(m,d)!=num*2 || I(m,d+8)!=0 || I(m,d+12)!=0 || counts[i]<0 || counts[i]>3000000)return null;
            num+=counts[i];}
        if(num<3)return null;
        for(int ib=g+4+groups*48;ib<Math.Min(m.Length-4,200000);ib+=4) {
            if(I(m,ib)!=num*2)continue;
            int weight=(ib+7+num*2)&~3;if(weight+4>=m.Length)continue;
            int n=I(m,weight);if(n<1||n>65536)continue;
            int vh=weight+4+n*32;if(vh+48>m.Length || I(m,vh+4)!=n || I(m,vh+8)!=8)continue;
            var channels=m.AsSpan(vh+12,32);byte[] fixed0=[0,0,0,3,0,12,0,3,1,0,2,4,1,4,0,2];
            if(!channels[..16].SequenceEqual(fixed0) || !channels[28..].SequenceEqual(new byte[]{0,24,0,4}))continue;
            int stride=12;
            for(int k=16;k<28;k+=4)if(channels[k+3]!=0){
                if(channels[k]!=1||channels[k+1]!=stride||channels[k+2]!=0||channels[k+3]!=2){stride=0;break;}
                stride+=8;}
            if(stride==0)continue;
            int blob=vh+44,bytes=((n*40+15)&~15)+n*stride;
            if(I(m,blob)!=bytes||blob+4+bytes+220!=m.Length)continue;
            int maxBone=0;
            for(int v=0;v<n;v++)for(int k=0;k<4;k++)maxBone=Math.Max(maxBone,I(m,weight+4+v*32+16+4*k));
            if(maxBone>2000)continue;
            var indices=Files.Hash(m.AsSpan(ib+4,num*2).ToArray());
            string vertex=Convert.ToHexString(m.AsSpan(blob+4,12));
            return(new(id,name,ib,stride,maxBone),indices,vertex,counts);
        }
        return null;
    }
}
