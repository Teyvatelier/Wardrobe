using System.IO.Compression;
using System.Text.Json;

namespace SkinSwitchNative;

internal record LookRecipe(Dictionary<string,int> Options,string[] Omitted) {
    internal static LookRecipe From(LookSelection look,IEnumerable<Choice> chosen)=>new(
        look.Options.Select(o=>KeyValuePair.Create(o.Key,o.Index)).Concat(look.Retained??[]).ToDictionary(),
        look.Items.Except(chosen).Select(c=>c.Slot.Name).Order(StringComparer.Ordinal).ToArray());
    internal static LookRecipe Default=>new([],[]);
    internal bool Same(LookRecipe other)=>other!=null && Options.Count==other.Options.Count &&
        Options.All(p=>other.Options.TryGetValue(p.Key,out int value) && value==p.Value) && Omitted.SequenceEqual(other.Omitted);
    internal LookSelection Resolve(ImportLooks looks){
        looks.Restore(Options);
        var look=looks.Current();
        return look with {Items=look.Items.Where(c=>!Omitted.Contains(c.Slot.Name)).ToList()};
    }
}
internal record SavedLook(string Name,LookRecipe Recipe) { public override string ToString()=>Name; }
internal record OutfitCard(string Id,string Title,string Character,string Preferred,string Manual,string Extension,
    string PackageTitle,string Current,string Revision,SavedLook[] Saved,bool ExactTitle=false);

// Capture the bytes reviewed by the user. A loose directory acquires the same virtual paths on every import.
internal sealed record OutfitPackage(string Path,string Title,string Digest) {
    internal static OutfitPackage Capture(string source,string scratch) {
        string title=Directory.Exists(source)?new DirectoryInfo(source).Name:System.IO.Path.GetFileNameWithoutExtension(source);
        bool archive=File.Exists(source) && SkinArchive.Supported(source);
        string dest=System.IO.Path.Combine(scratch,"package"+(archive?System.IO.Path.GetExtension(source).ToLowerInvariant():".zip"));
        if(archive){
            using var input=File.OpenRead(source);using var output=File.Create(dest);input.CopyTo(output);
        }
        else {
            bool directory=Directory.Exists(source);
            if(directory && PathWithin(source,scratch))throw new IOException(Locale.Text("outfitShelf.ChooseTheSkinSFolderTheSelectedFolder"));
            var opts=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false};
            using var zip=ZipFile.Open(dest,ZipArchiveMode.Create);
            var files=directory?Directory.EnumerateFiles(source,"*",opts).Where(f=>SkinArchive.Supported(f)||SkinArchive.Relevant(f)).Order(StringComparer.Ordinal):Enumerable.Repeat(source,1);
            foreach(string f in files){
                string name=directory?System.IO.Path.GetRelativePath(source,f).Replace('\\','/'):System.IO.Path.GetFileName(f);
                var entry=zip.CreateEntry(name,CompressionLevel.NoCompression);
                entry.LastWriteTime=new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                using var output=entry.Open();using var input=File.OpenRead(f);input.CopyTo(output);
            }
        }
        return new(dest,title,Files.Hash(dest));
    }
    static bool PathWithin(string parent,string child){
        string relative=System.IO.Path.GetRelativePath(parent,child);
        return !System.IO.Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+System.IO.Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    internal string Key(string character,string preferred,string manual)=>Files.Hash(JsonSerializer.SerializeToUtf8Bytes(new[]{Digest,character,preferred,manual}))[..32].ToLowerInvariant();
}

internal sealed class OutfitShelf(WardrobeLibrary library) {
    string Folder(string id){
        if(!Guid.TryParseExact(id,"N",out _))throw new InvalidDataException(Locale.Text("outfitShelf.InvalidOutfitId"));
        return Files.Beneath(library.Root,"Outfits/"+id);
    }
    internal OutfitCard Read(string id){
        string path=Files.Beneath(Folder(id),"outfit.json");
        if(!File.Exists(path))return null;
        var card=Files.Read<OutfitCard>(path);
        if(card.Id!=id || !Guid.TryParseExact(card.Current,"N",out _) || card.Extension is not (".zip" or ".7z" or ".rar"))
            throw new InvalidDataException(Locale.Text("outfitShelf.DamagedOutfitCard"));
        // Old cards stored the automatically spaced package name and manual titles in the same field.
        if(!card.ExactTitle && card.PackageTitle!=null && card.Title==ImportLooks.LegacySpelling(card.PackageTitle))
            card=card with {Title=card.PackageTitle};
        return card;
    }
    internal string Source(OutfitCard card)=>Files.Beneath(Folder(card.Id),"source"+card.Extension);
    internal string PreviewFolder(string id)=>Path.Combine(Folder(id),"look-previews");
    internal OutfitPackage Open(OutfitCard card){
        string source=Source(card);
        if(!File.Exists(source))throw new IOException(Locale.Text("outfitShelf.WardrobeCouldNotFindTheSavedArchiveImport"));
        var package=new OutfitPackage(source,card.PackageTitle,Files.Hash(source));
        if(package.Key(card.Character,card.Preferred,card.Manual)!=card.Id)throw new IOException(Locale.Text("outfitShelf.TheSavedArchiveHasChangedImportTheOriginal"));
        return package;
    }
    internal FileStream Lock(){
        string dir=Files.Beneath(library.Root,"Locks");Directory.CreateDirectory(dir);
        return new FileStream(Files.Beneath(dir,"outfits.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    string FavoritesFile=>Files.Beneath(library.Root,"favorites.json");
    internal static string CardKey(Skin skin)=>skin.OutfitId??skin.Id;
    internal HashSet<string> Favorites()=>File.Exists(FavoritesFile)?Files.Read<HashSet<string>>(FavoritesFile):[];
    internal HashSet<string> SetFavorites(IEnumerable<Skin> cards,bool favorite){
        using var gate=Lock();
        var keys=Favorites();
        foreach(var skin in cards){
            if(favorite){
                bool exists=skin.OutfitId==null?File.Exists(Files.Beneath(library.Folder(skin.Id),"skin.json")):Read(skin.OutfitId)!=null;
                if(!exists)throw new IOException(Locale.Text("outfitShelf.ThisOutfitHasAlreadyBeenRemovedFromThe"));
                keys.Add(CardKey(skin));
            }else keys.Remove(CardKey(skin));
        }
        Files.Save(FavoritesFile,keys);
        return keys;
    }
    internal Skin Snapshot(string id)=>id!=null && File.Exists(Files.Beneath(library.Folder(id),"skin.json"))?library.Get(id):null;
    internal List<Skin> Cards(IEnumerable<Skin> skins,Installed active){
        var result=new List<Skin>();
        foreach(var group in skins.GroupBy(s=>s.OutfitId)){
            if(group.Key==null){result.AddRange(group);continue;}
            var card=Read(group.Key);
            var visible=group.FirstOrDefault(s=>active.Enabled.GetValueOrDefault(s.Character)==s.Id)??group.FirstOrDefault(s=>s.Id==card?.Current);
            if(visible!=null)result.Add(visible with {Title=card?.Title??visible.Title});
        }
        return result.OrderBy(s=>s.Title,StringComparer.CurrentCultureIgnoreCase).ToList();
    }
    OutfitCard CheckRevision(string id,OutfitCard previous){
        var current=Read(id);
        if(current?.Revision!=previous?.Revision)throw new IOException(Locale.Text("outfitShelf.TheOutfitChangedInAnotherWindowOpenIt"));
        return current;
    }
    internal OutfitCard SaveLooks(OutfitCard previous,SavedLook[] saved){
        using var gate=Lock();
        var current=CheckRevision(previous.Id,previous);
        var updated=current with {Saved=saved,Revision=Guid.NewGuid().ToString("N")};
        Files.Save(Files.Beneath(Folder(current.Id),"outfit.json"),updated);
        return updated;
    }
    internal OutfitCard Save(OutfitCard previous,string id,OutfitPackage package,string preferred,string manual,string title,
        SavedLook[] saved,LookRecipe recipe,WardrobeLibrary scratch,Skin prepared,Installation install,Action<string> enable){
        using var gate=Lock();
        var current=CheckRevision(id,previous);
        if(install.Pending)throw new IOException(Locale.Text("installation.SelectRestoreToFinishTheInterruptedChangeFirst"));
        string activeId=install.Current().Enabled.GetValueOrDefault(prepared.Character);
        var active=activeId==null?null:library.Get(activeId);
        var last=Snapshot(current?.Current);
        var match=new[]{active,last}.FirstOrDefault(s=>s?.OutfitId==id && recipe.Same(s.Recipe) &&
            WardrobeLibrary.SameResources(s,prepared) && s.ReportLines(Locale.English).SequenceEqual(prepared.ReportLines(Locale.English)));
        string folder=Folder(id);Directory.CreateDirectory(folder);
        string ext=current?.Extension??Path.GetExtension(package.Path).ToLowerInvariant();
        var next=new OutfitCard(id,title,prepared.Character,preferred,manual,ext,current?.PackageTitle??package.Title,match?.Id??prepared.Id,Guid.NewGuid().ToString("N"),saved,ExactTitle:true);
        if(current==null || !Path.GetFullPath(package.Path).Equals(Source(next),StringComparison.OrdinalIgnoreCase) &&
            (!File.Exists(Source(next)) || Files.Hash(Source(next))!=package.Digest)){
            if(package.Key(prepared.Character,preferred,manual)!=id)throw new InvalidDataException(Locale.Text("outfitShelf.TheArchiveHasChanged"));
            string file=Source(next),temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.Copy(package.Path,temp);if(Files.Hash(temp)!=package.Digest)throw new IOException(Locale.Text("outfitShelf.TheArchiveCopyIsDamaged"));File.Move(temp,file,true);}
            finally{File.Delete(temp);}
        }
        if(match==null){
            match=prepared with {Title=title,OutfitId=id,Recipe=recipe};
            string path=scratch.Folder(prepared.Id);
            Files.Save(Path.Combine(path,"skin.json"),match);
            Directory.CreateDirectory(Files.Beneath(library.Root,"Skins"));
            // The editor's scratch directory lives in this library, so publication is one rename.
            Directory.Move(path,library.Folder(match.Id));
        }
        try{
            if(active?.OutfitId==id && active.Id!=match.Id)enable(match.Id);
            Files.Save(Files.Beneath(folder,"outfit.json"),next);
        }catch{
            if(match.Id==prepared.Id && !install.Pending && !install.Current().Enabled.ContainsValue(match.Id))library.Remove(match.Id);
            throw;
        }
        foreach(var old in new[]{active,last}.Where(s=>s?.OutfitId==id && s.Id!=match.Id).DistinctBy(s=>s.Id))
            library.Remove(old.Id);
        return next;
    }
    internal void Remove(Skin selected,Installation install,Action<string> disable){
        using var gate=Lock();
        var keys=Favorites();
        if(selected.OutfitId==null)install.RemoveSkin(selected.Id,disable);
        else RemoveOutfit(selected,install,disable);
        if(keys.Remove(CardKey(selected)))Files.Save(FavoritesFile,keys);
    }
    void RemoveOutfit(Skin selected,Installation install,Action<string> disable){
        var card=Read(selected.OutfitId);
        // Claim the source before changing the game or removing any compiled resources.
        using var sourceLock=card!=null && File.Exists(Source(card))?
            new FileStream(Source(card),FileMode.Open,FileAccess.Read,FileShare.Delete):null;
        var members=library.List().Where(s=>s.OutfitId==selected.OutfitId).OrderByDescending(s=>s.Id==selected.Id).ToArray();
        foreach(var member in members)install.RemoveSkin(member.Id,disable);
        string folder=Folder(selected.OutfitId);
        if(Directory.Exists(folder))Directory.Delete(folder,true);
    }
}
