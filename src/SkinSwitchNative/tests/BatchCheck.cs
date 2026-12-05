using SkinSwitchNative;

internal static class BatchCheck {
    static void Check(bool ok,string message) {if(!ok)throw new InvalidDataException(message);}

    internal static void Run(string stock,string downloads) {
        var root=Directory.CreateTempSubdirectory("wardrobe-batch-").FullName;
        try {
            string game=Path.Combine(root,"Game"),data=Path.Combine(game,"GenshinImpact_Data");
            Directory.CreateDirectory(game);
            File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var lib=new WardrobeLibrary(Path.Combine(root,"Library"));
            foreach(var (archive,character,count) in new[]{("hu_tao_adventure_spirit_nsfw_v1_00","HuTao",10),("lynette_grandstage","Lynette",4)}) {
                using var source=new ImportSource(Path.Combine(downloads,archive+".zip"));
                var profile=Profile.Current;
                foreach(var file in source.Choices.Select(c=>c.Slot.File).Concat(source.Choices.Where(c=>c.Slot.Binding!=null)
                    .Select(c=>profile.Template(c.Slot.Binding.Template).File)).Distinct()) {
                    string target=Path.Combine(data,file);
                    if(File.Exists(target))continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    string backup=Path.Combine(stock,".skinswitch-native","original",file);
                    File.Copy(File.Exists(backup)?backup:Path.Combine(stock,"GenshinImpact_Data",file),target);
                    File.SetAttributes(target,FileAttributes.Normal);
                }
                var variants=new ImportLooks(source.Title,source.Choices).All().ToList();
                Check(variants.Count==count && variants.All(v=>v.Character==character),"Wrong combinations for "+archive);
                var batch=lib.ImportAll(game,variants,true,source.Choices.Count);
                Check(batch.Errors.Count==0,string.Join("\n",batch.Errors));
                Check(batch.Added==count && batch.Existing==0,"Missing imported variants");
                var stored=lib.List().Where(s=>s.Character==character).ToDictionary(s=>s.Title);
                Check(stored.Count==count,"Wrong number of saved outfits");
                foreach(var variant in variants) {
                    var skin=stored[variant.Title];
                    WardrobeCheck.VerifyModel(lib,skin,variant.Items.Single(c=>c.Parts!=null));
                    foreach(var map in skin.Textures)
                        Check(Files.Hash(Path.Combine(lib.Folder(skin.Id),map.Slot+".blk"))==map.Sha,"Damaged resource");
                }
                var first=variants[0];
                var material=first.Items.First(c=>c.Parts==null && c.Slot.Binding==null);
                var invalid=first with {Title="Incomplete",Items=[material with {Open=()=>throw new IOException("Damaged resource")}]};
                var retry=lib.ImportAll(game,[invalid,first],true,source.Choices.Count);
                Check(retry.Added==0 && retry.Existing==1 && retry.Errors.Count==1 && retry.FirstId==stored[first.Title].Id,"Retry or partial failure handling failed");
                using var stop=new CancellationTokenSource();
                IEnumerable<LookSelection> Interrupted() {
                    yield return first;
                    stop.Cancel();
                    yield return invalid;
                }
                var canceled=lib.ImportAll(game,Interrupted(),true,source.Choices.Count,stop:stop.Token);
                Check(canceled.Stopped && canceled.Existing==1 && canceled.Errors.Count==0,"Stop continued converting variants");
                Check(!Directory.GetDirectories(Path.Combine(lib.Root,"Skins"),".import-*").Any(),"Partial import in library");
                Console.WriteLine($"PASS {archive}: {stored.Count} named outfits with matching meshes, retry and recovery.");
            }
            Check(new Installation(game,lib,()=>false).Current().Enabled.Count==0,"Import activated an outfit");
        } finally {Directory.Delete(root,true);}
    }
}
