using SkinSwitchNative;

internal static class PackLayoutCheck {
    // Reapply an existing selection to a disposable game, including generated form resources.
    internal static void Run(string stock,string libraryPath,string idsFile){
        var temp=Directory.CreateTempSubdirectory("wardrobe-streaming-check-");
        try{
            var game=temp.CreateSubdirectory("game").FullName;
            File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var source=new WardrobeLibrary(libraryPath);
            var library=new WardrobeLibrary(Path.Combine(temp.FullName,"library"));
            var skins=File.ReadAllLines(idsFile).Select(source.Get).ToArray();
            foreach(var skin in skins){
                var copy=Directory.CreateDirectory(library.Folder(skin.Id)).FullName;
                foreach(string file in skin.Textures.Select(t=>t.Slot+".blk").Append("skin.json"))
                    File.Copy(Path.Combine(source.Folder(skin.Id),file),Path.Combine(copy,file));
            }
            var slots=skins.SelectMany(s=>s.Textures.Select(t=>Profile.ByName[t.Slot])).Concat(FormProfile.For(skins).Select(f=>f.slot)).ToArray();
            var groups=slots.GroupBy(s=>s.File).ToDictionary(g=>g.Key,g=>g.OrderBy(s=>s.Offset).ToArray());
            var indices=Profile.Current.Files.Keys.Where(f=>f.EndsWith(Profile.Index)).ToArray();
            foreach(string rel in groups.Keys.Concat(indices)){
                string dest=Path.Combine(game,"GenshinImpact_Data",rel);Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(Files.Stock(stock,rel),dest);File.SetAttributes(dest,FileAttributes.Normal);
            }
            var store=Directory.CreateDirectory(Path.Combine(game,".skinswitch-native")).FullName;
            // A previous selection lacks the layout version. Seed it on known stock
            // bytes so the normal migration and transaction can run in one pass.
            Files.Save(Path.Combine(store,"active.json"),new Installed(skins.ToDictionary(s=>s.Character,s=>s.Id),
                indices.ToDictionary(k=>k,k=>Profile.Current.Files[k])));
            var installer=new Installation(game,library,()=>false);installer.Apply("repack","");
            if(installer.Current().NeedsRepack)throw new Exception("Repack did not migrate the selection");
            int checkedPacks=0,unchanged=0;var lhs=new byte[256*1024];var rhs=new byte[lhs.Length];
            foreach(string index in indices){
                byte[] Read(string path)=>BlbProbe.Extract(BlbProbe.Inspect(path));
                var before=Read(Files.Stock(stock,index));var after=Read(Path.Combine(game,"GenshinImpact_Data",index));
                var byBlock=groups.ToDictionary(g=>int.Parse(Path.GetFileNameWithoutExtension(g.Key)),g=>g);
                int last=0;
                foreach(var (block,first,count) in PackLayout.LocationTables(before)){
                    if(!byBlock.Remove(block,out var pack))continue;
                    if(!before.AsSpan(last,first-last).SequenceEqual(after.AsSpan(last,first-last)))throw new Exception("Unrelated catalog bytes changed");
                    var changed=pack.Value.ToDictionary(s=>s.Offset);
                    using var original=File.OpenRead(Files.Stock(stock,pack.Key));
                    using var installed=File.OpenRead(Path.Combine(game,"GenshinImpact_Data",pack.Key));
                    int oldRun=0,newRun=0;
                    void CompareRun(int oldEnd,int newEnd){
                        if(oldEnd-oldRun!=newEnd-newRun)throw new Exception("Unchanged resources have different streaming ranges");
                        original.Position=oldRun;installed.Position=newRun;
                        int left=oldEnd-oldRun;
                        while(left>0){int n=Math.Min(left,lhs.Length);original.ReadExactly(lhs.AsSpan(0,n));installed.ReadExactly(rhs.AsSpan(0,n));
                            if(!lhs.AsSpan(0,n).SequenceEqual(rhs.AsSpan(0,n)))throw new Exception("Unchanged pack bytes differ");
                            left-=n;
                        }
                    }
                    for(int i=0;i<count;i++){
                        int at=first+12*i;
                        int Old(int f)=>BitConverter.ToInt32(before,at+f);int New(int f)=>BitConverter.ToInt32(after,at+f);
                        if(Old(0)!=New(0))throw new Exception("Catalog ID changed");
                        if(changed.Remove(Old(4),out var replaced)){
                            CompareRun(Old(4),New(4));
                            int oldEnd=i+1<count?Old(16):checked((int)original.Length);
                            int newEnd=i+1<count?New(16):checked((int)installed.Length);
                            if(oldEnd<Old(4)+replaced.Length || newEnd<New(4)+New(8))throw new Exception("Invalid streaming boundary");
                            oldRun=Old(4)+replaced.Length;newRun=newEnd-(oldEnd-oldRun);
                        }else{
                            if(New(4)-newRun!=Old(4)-oldRun || New(8)!=Old(8))throw new Exception("Stock resource has incorrect offset or extent");
                            unchanged++;
                        }
                    }
                    CompareRun(checked((int)original.Length),checked((int)installed.Length));
                    if(changed.Count>0)throw new Exception("Missing replacement");
                    checkedPacks++;last=first+12*count;
                }
                if(byBlock.Count>0 || !before.AsSpan(last).SequenceEqual(after.AsSpan(last)))throw new Exception("Unrelated catalog data changed");
            }
            foreach(var skin in skins)WardrobeCheck.VerifyInstance(game,library,skin);
            installer.Apply("reset","");
            foreach(string rel in groups.Keys.Concat(indices))if(Files.Hash(Path.Combine(game,"GenshinImpact_Data",rel))!=Profile.Current.Files[rel])throw new Exception("Restoration failed");
            Console.WriteLine($"PASS {skins.Length} skins; {checkedPacks} block tables; {unchanged} untouched catalog entries checked in both indices; stock payloads, selected skins and reset verified.");
        }finally{temp.Delete(true);}
    }
}
