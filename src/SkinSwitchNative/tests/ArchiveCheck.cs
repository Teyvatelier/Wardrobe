using System.Text.Json;
using SkinSwitchNative;

internal static class ArchiveCheck {
    // Exercise the same selection and conversion as the wardrobe, with a disposable library.
    internal static void Run(string game,string directory,string mode) {
        var files=File.Exists(directory)?new[]{directory}:Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Where(SkinArchive.Supported).Order().ToArray();
        var scratch=Directory.CreateTempSubdirectory("wardrobe-archives-");
        var library=new WardrobeLibrary(scratch.FullName);
        try {
            foreach(var path in files) {
                var archive=Path.GetFileName(path);
                try {
                    using var source=new ImportSource(path,gameRoot:game);
                    var alternatives=source.Ambiguous.ToArray();
                    foreach(var candidate in alternatives.Length>0?alternatives:new string[]{null}){
                        if(candidate!=null)source.Resolve(candidate);
                        var looks=source.Choices.Count==0?null:new ImportLooks(source.Title,source.Choices);
                        Console.WriteLine(JsonSerializer.Serialize(new{archive,candidate,characters=source.Recognized,
                            slots=source.Choices.Count,other=looks==null?source.Other:source.Omitted(looks.Current().Items),notices=source.Notices,unavailable=looks==null?source.Unavailable():null,unsupported=source.UnsupportedDrawCharacters,conflicts=source.MaterialConflictCharacters,
                            incomplete=source.IncompletePresetCharacters,missing=source.MissingPositionCharacters,
                            menus=looks?.Current().Options.Select(o=>new{o.Caption,count=o.Labels.Length}),geometry=looks?.Current().Items.Where(c=>c.Parts!=null).SelectMany(c=>c.Parts).Select(p=>p.Layout.Name)}));
                        if(mode=="scan" || looks==null)continue;
                        bool axisMode=mode.StartsWith("axes:",StringComparison.Ordinal);
                        bool preview=mode is "preview" or "preview-all";
                        foreach(var look in axisMode?AxisSelections(looks,mode[5..].Split(',')):mode is "all" or "roundtrip-all" or "preview-all"?looks.All():mode=="sample"?Sample(looks):new[]{looks.Current()}) {
                            try {
                                if(look.Error!=null)throw new InvalidDataException(look.Error);
                                var report=source.Report(look.Items);
                                var (skin,notes)=library.Import(game,look.Title,look.Items,true,report);
                                var reopened=library.Get(skin.Id);
                                if(report.Except(reopened.ReportLines()).Any() ||
                                    (reopened.ReportMessages?.Length??0)!=(reopened.ImportNotes?.Length??0))
                                    throw new IOException("The saved import report lost its text or localization data.");
                                foreach(var entry in skin.Textures){
                                    if(Files.Hash(Path.Combine(library.Folder(skin.Id),entry.Slot+".blk"))!=entry.Sha)
                                        throw new IOException("Stored entry checksum mismatch");
                                }
                                var geometry=axisMode || mode is "roundtrip" or "roundtrip-all"?RoundTrip(game,library,skin,look):null;
                                var scene=preview?PreviewScene.Load(library,skin,game,default):null;
                                var surfaces=scene?.Parts.Select(p=>new{p.Name,indices=p.Indices.Length,texture=p.Texture?.Width}).ToArray();
                                var views=scene?.Parts.Count>0?PreviewViews(scene):null;
                                Directory.Delete(library.Folder(skin.Id),true);
                                string content=Files.Hash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",skin.Textures.OrderBy(t=>t.Slot).Select(t=>t.Slot+" "+t.Sha))));
                                var selected=axisMode?look.Options.Select(o=>new{o.Caption,Value=o.Labels[o.Index]}):null;
                                var maps=axisMode || preview?look.Items.Where(c=>c.Parts==null).Select(c=>new{Slot=c.Slot.Name,Files=c.Inputs}):null;
                                Console.WriteLine(JsonSerializer.Serialize(new{archive,look.Title,ok=true,slots=skin.Textures.Length,content,notes,geometry,selected,maps,surfaces,views,previewMessage=scene?.Caption}));
                            }catch(Exception e){Console.WriteLine(JsonSerializer.Serialize(new{archive,look.Title,ok=false,error=e.Message}));}
                        }
                    }
                }catch(Exception e){Console.WriteLine(JsonSerializer.Serialize(new{archive,error=e.ToString()}));}
            }
        }finally{scratch.Delete(true);}
    }

    static string[] PreviewViews(PreviewScene scene){
        var bounds=PreviewBounds.Measure(scene);
        return new[]{0f,MathF.PI}.Select(yaw=>{
            using var picture=OutfitRenderer.Render(scene,new Size(320,400),bounds,PreviewCamera.Front with {Yaw=yaw},default);
            using var bytes=new MemoryStream();
            picture.Save(bytes,System.Drawing.Imaging.ImageFormat.Png);
            return Files.Hash(bytes.ToArray());
        }).ToArray();
    }

    static IEnumerable<LookSelection> AxisSelections(ImportLooks looks,string[] captions,int depth=0){
        var current=looks.Current();
        if(depth==captions.Length){yield return current;yield break;}
        var option=current.Options.Single(o=>o.Caption==captions[depth]);
        for(int i=0;i<option.Labels.Length;i++){
            looks.Select(option.Key,i);
            foreach(var look in AxisSelections(looks,captions,depth+1))yield return look;
        }
        looks.Select(option.Key,option.Index);
    }

    sealed record MeshCheck(string Name,int IndexBits,int LargestGroup);
    static List<MeshCheck> RoundTrip(string stock,WardrobeLibrary library,Skin skin,LookSelection look){
        var scratch=Directory.CreateTempSubdirectory("wardrobe-install-check-");
        var verified=new List<MeshCheck>();
        try{
            var game=scratch.FullName;var data=Path.Combine(game,"GenshinImpact_Data");
            File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var profile=Profile.Current;
            var paths=skin.Textures.Select(t=>Profile.ByName[t.Slot].File).Concat(FormProfile.For(new[]{skin}).Select(x=>x.slot.File))
                .Concat(profile.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct().ToArray();
            foreach(string rel in paths){
                string src=Path.Combine(stock,".skinswitch-native","original",rel),dst=Path.Combine(data,rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));File.Copy(File.Exists(src)?src:Path.Combine(stock,"GenshinImpact_Data",rel),dst);
                File.SetAttributes(dst,FileAttributes.Normal);
            }
            var scene=PreviewScene.Load(library,skin,stock,default);
            if(look.Items.Any(c=>c.Parts!=null) && scene.Parts.Count==0)throw new IOException("3D preview has no mesh.");
            foreach(var model in look.Items.Where(c=>c.Parts!=null)){
                var path=Path.Combine(library.Folder(skin.Id),model.Slot.Name+".blk");if(!File.Exists(path))continue;
                var raw=BlbProbe.Extract(BlbProbe.Inspect(path));var objs=SerializedProbe.Objects(raw);
                foreach(var originalPart in model.Parts){
                    var part=SurfaceMasks.Split(model.Slot.Name,originalPart,[],[],default);
                    var o=objs.Single(o=>o.ID==part.Layout.ObjectId);int groups=o.Offset+((BitConverter.ToInt32(raw,o.Offset)+7)&~3);
                    if(part.Hidden){
                        if(Enumerable.Range(0,part.Indices.Length).Any(g=>BitConverter.ToInt32(raw,groups+8+48*g)!=0))
                            throw new IOException("Hidden submesh is still visible.");
                        continue;
                    }
                    for(int g=0;g<part.Indices.Length;g++){
                        if(part.Indices[g].File.IsEmpty() && BitConverter.ToInt32(raw,groups+8+48*g)!=0)
                            throw new IOException("Unbound index buffer produced visible triangles.");
                    }
                    byte[] pos=part.Positions.Bytes(40*1024*1024);
                    byte[] weights=part.Weights.Bytes(32*1024*1024);int ib=o.Offset+part.Layout.IndexField;
                    byte[] uvs=part.Uvs.Bytes(40*1024*1024);
                    int weight=(ib+7+BitConverter.ToInt32(raw,ib))&~3;
                    int count=BitConverter.ToInt32(raw,weight),vertices=weight+4+32*count+48;
                    int uvStart=vertices+((40*count+15)&~15),stride=part.Layout.UvStride;
                    int storedWidth=BitConverter.ToInt32(raw,ib-4) switch {0=>2,1=>4,_=>throw new IOException("Bad index format")};
                    int largestGroup=0,indexBytes=0;
                    for(int g=0;g<part.Indices.Length;g++){
                        var (file,width)=part.Indices[g];byte[] indices=file.Bytes(16*1024*1024);
                        int d=groups+4+48*g,baseVertex=BitConverter.ToInt32(raw,d+12),cursor=ib+4+BitConverter.ToInt32(raw,d),written=0;
                        if(cursor!=ib+4+indexBytes)throw new IOException("Incorrect submesh byte offset.");
                        var visible=new HashSet<int>();
                        int Index(int i)=>width==2?BitConverter.ToUInt16(indices,i):BitConverter.ToInt32(indices,i);
                        bool repaired=(skin.ImportNotes??[]).Any(n=>n.Contains("«"+part.Layout.Name+"» без ваг"));
                        for(int at=0;at<indices.Length;at+=3*width){
                            int weighted=0;
                            for(int k=0;k<3;k++)if(weights.AsSpan(32*Index(at+k*width),16).IndexOfAnyExcept((byte)0)>=0)weighted++;
                            if(weighted==0 || !repaired && weighted!=3)continue;
                            for(int k=0;k<3;k++,written++,cursor+=storedWidth){
                                int original=Index(at+k*width);visible.Add(original);
                                int v=checked(baseVertex+(storedWidth==2?BitConverter.ToUInt16(raw,cursor):BitConverter.ToInt32(raw,cursor)));
                                if((uint)v>=(uint)count || !raw.AsSpan(vertices+v*40,40).SequenceEqual(pos.AsSpan(40*original,40)) ||
                                    !raw.AsSpan(uvStart+v*stride,stride).SequenceEqual(uvs.AsSpan(original*stride,stride)))
                                    throw new IOException("Triangle differs after vertex remapping.");
                            }
                        }
                        if(written!=BitConverter.ToInt32(raw,d+4))throw new IOException("Submesh size differs after compaction.");
                        indexBytes+=storedWidth*written;largestGroup=Math.Max(largestGroup,visible.Count);
                    }
                    if(indexBytes!=BitConverter.ToInt32(raw,ib) || storedWidth!=(largestGroup>65536?4:2))throw new IOException("Wrong index format for the visible geometry.");
                    int triangles=scene.Parts.Where(p=>p.Name==part.Layout.Name && p.Vertices.Length==count).Sum(p=>p.Indices.Length);
                    if(part.HiddenInPreview?triangles!=0:triangles<indexBytes/storedWidth)throw new IOException("Unexpected triangle visibility in model preview.");
                    verified.Add(new(part.Layout.Name,storedWidth*8,largestGroup));
                }
            }
            var inst=new Installation(game,library,()=>false);inst.Apply("enable",skin.Id);
            WardrobeCheck.VerifyInstance(game,library,skin);inst.Apply("disable",skin.Id);
            foreach(string rel in paths)if(Files.Hash(Path.Combine(data,rel))!=profile.Files[rel])throw new IOException("Restore differs for "+rel);
            return verified;
        }finally{scratch.Delete(true);}
    }

    static IEnumerable<LookSelection> Sample(ImportLooks looks){
        var initial=looks.Current();
        var small=looks.All().Take(17).ToList();
        if(small.Count<=16)return small;
        var selected=new List<LookSelection>{initial};
        void ChangeAxis(LookOption axis,int row){
            looks.Select(axis.Key,row);selected.Add(looks.Current());looks.Select(axis.Key,axis.Index);
        }
        foreach(var axis in initial.Options){
            if(axis.Labels.Length<=4){
                for(int row=0;row<axis.Labels.Length;row++)if(row!=axis.Index)ChangeAxis(axis,row);
            }else ChangeAxis(axis,axis.Index==0?axis.Labels.Length-1:0);
        }
        foreach(var axis in initial.Options)looks.Select(axis.Key,axis.Labels.Length-1);
        var last=looks.Current();
        foreach(var axis in last.Options)looks.Select(axis.Key,axis.Labels.Length-1);
        selected.Add(looks.Current());
        return selected.DistinctBy(l=>string.Join("|",l.Options.Select(o=>o.Key+"="+o.Index)));
    }
}
