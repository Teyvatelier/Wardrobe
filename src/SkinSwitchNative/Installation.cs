using System.Diagnostics;

namespace SkinSwitchNative;

internal record Installed(Dictionary<string,string> Enabled, Dictionary<string,string> Files,int LayoutVersion=0) {
    internal bool NeedsRepack=>Enabled.Count>0 && LayoutVersion<1;
    internal static Installed Empty() => new(new(),new());
}
internal record Change(string Rel,string Before,string After,bool ReadOnly=false);
internal record Transaction(string Id, Installed Final, List<Change> Changes);
internal sealed class Installation {
    readonly WardrobeLibrary library;
    readonly string game, data, state;
    readonly Profile profile = Profile.Current;
    readonly Func<bool> running;
    internal Installation(string game, WardrobeLibrary library,Func<bool> running=null) {
        this.running=running??Running;
        this.game=Path.TrimEndingDirectorySeparator(Path.GetFullPath(game)); this.library=library;
        data=Files.Beneath(this.game,"GenshinImpact_Data"); state=Files.Beneath(this.game,".skinswitch-native");
    }
    string Local(string name)=>Files.Beneath(state,name);
    internal bool Pending => File.Exists(Local("pending.json"));
    internal Installed Current() {
        var file=Local("active.json");
        return File.Exists(file)?Files.Read<Installed>(file):Installed.Empty();
    }
    internal static bool Running() {
        foreach(var name in new[]{"GenshinImpact","YuanShen"}) {
            var processes=Process.GetProcessesByName(name);
            foreach(var p in processes)p.Dispose();
            if(processes.Length!=0)return true;
        }
        return false;
    }
    void Closed() { if(running())throw new IOException(Locale.Text("installation.CloseGenshinImpactBeforeChangingSkins")); }
    string Archive(string rel) {
        if(!profile.Files.ContainsKey(rel))throw new InvalidDataException(Locale.Text("installation.UnknownResource"));
        return Files.Beneath(data,rel);
    }
    internal void Play() {
        Files.Game(game,false);
        using var gate=Acquire();
        if(Pending)throw new IOException(Locale.Text("installation.SelectRestoreToFinishTheInterruptedChangeFirst"));
        if(running())throw new IOException(Locale.Text("installation.GenshinImpactIsAlreadyRunning"));
        var active=Current();
        if(active.Enabled.Count>0) {
            Files.Game(game);
            foreach(var (rel,sha) in active.Files) Verify(Archive(rel),sha);
        }
        // Both launch and apply share a lock. A stock launch needs no write access to Program Files.
        if(Pending || running())throw new IOException(Locale.Text("installation.ALaunchOrAnotherOperationIsAlreadyIn"));
        using var process=Process.Start(new ProcessStartInfo(Files.Beneath(game,"GenshinImpact.exe")){WorkingDirectory=game,UseShellExecute=true});
        if(process==null)throw new IOException(Locale.Text("installation.WindowsDidNotConfirmThatTheGameStarted"));
    }
    FileStream Acquire() {
        var lockDir=Files.Beneath(library.Root,"Locks");Directory.CreateDirectory(lockDir);
        var key=Files.Hash(System.Text.Encoding.UTF8.GetBytes(game.ToUpperInvariant()));
        return new FileStream(Files.Beneath(lockDir,key+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    static void Verify(string path,string digest) {
        if(!File.Exists(path) || Files.Hash(path)!=digest)throw new IOException(Locale.Text("installation.FileChangedOrMissingSwitchingStopped", Path.GetFileName(path)));
    }
    internal void RemoveSkin(string id,Action<string> disable) {
        bool RemoveIfInactive() {
            using var gate=Acquire();
            if(Pending)throw new IOException(Locale.Text("installation.SelectRestoreToFinishTheInterruptedChangeFirst"));
            if(Current().Enabled.ContainsValue(id))return false;
            library.Remove(id);
            return true;
        }
        if(RemoveIfInactive())return;
        // Disable can require a separate elevated process. Only remove library files as the current user.
        disable(id);
        if(!RemoveIfInactive())throw new IOException(Locale.Text("installation.TheSkinHasBeenEnabledAgainTryRemoving"));
    }
    internal void Apply(string action,string id) {
        Files.Game(game); Closed();
        using var gate=Acquire();
        Directory.CreateDirectory(state);
        using var sharedGameLock=new FileStream(Local("install.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(Pending) { Finish(Files.Read<Transaction>(Local("pending.json"))); if(action=="recover")return; }
        if(action=="recover")return;
        var current=Current(); var enabled=new Dictionary<string,string>(current.Enabled);
        if(action=="repack" && !current.NeedsRepack)return;
        if(action=="reset")enabled.Clear();
        else if(action!="repack"){
            var chosen=library.Get(id);
            if(action=="enable")enabled[chosen.Character]=chosen.Id;
            else if(action=="disable") { if(enabled.GetValueOrDefault(chosen.Character)==id) enabled.Remove(chosen.Character); }
            else throw new ArgumentException(Locale.Text("installation.UnknownAction"));
        }
        var skins=enabled.Values.Select(library.Get).ToArray();
        var desired=skins.SelectMany(s=>s.Textures.Select(t=>(skin:s,tex:t,slot:profile.Targets.Single(x=>x.Name==t.Slot)))).ToList();
        var forms=FormProfile.For(skins).ToArray();
        var slots=desired.Select(x=>x.slot).Concat(forms.Select(f=>f.slot)).ToArray();
        if(slots.GroupBy(s=>(s.File,s.Offset)).Any(g=>g.Count()>1))
            throw new InvalidDataException(Locale.Text("installation.TwoEnabledSkinsAreTryingToReplaceThe"));
        var affected=new HashSet<string>(current.Files.Keys,StringComparer.Ordinal);
        foreach(var slot in slots)affected.Add(slot.File);
        var indices=profile.Files.Keys.Where(x=>x.EndsWith(Profile.Index,StringComparison.Ordinal)).ToArray();
        if(desired.Count>0)foreach(var rel in indices) if(File.Exists(Archive(rel)) || rel.StartsWith("StreamingAssets/"))affected.Add(rel);
        if(current.Enabled.Count>0 && desired.Count>0 && indices.Any(rel=>File.Exists(Archive(rel)) && !current.Files.ContainsKey(rel)))
            throw new IOException(Locale.Text("installation.TheGameUpdatedItsCacheRestoreTheOriginals"));
        var txnId=Guid.NewGuid().ToString("N");var working=Local("stage-"+txnId);Directory.CreateDirectory(working);
        try {
            foreach(var rel in affected) {
                var live=Archive(rel); Verify(live,current.Files.GetValueOrDefault(rel,profile.Files[rel]));
                var backup=Local("original/"+rel);
                if(!File.Exists(backup)) {
                    Verify(live,profile.Files[rel]); Directory.CreateDirectory(Path.GetDirectoryName(backup));
                    var tmp=backup+"."+txnId;try { File.Copy(live,tmp); SetReadOnly(tmp,false); Verify(tmp,profile.Files[rel]); File.Move(tmp,backup); } finally {File.Delete(tmp);}
                } else Verify(backup,profile.Files[rel]);
            }
            NativeTextures.Init(working);
            foreach(var (slot,maps) in forms){
                var file=Files.Beneath(working,slot.Name+".blk");
                int extent=FormMaterials.Write(slot,maps,Local("original/"+slot.File),working,file,FormVariant.Redirects(slot,skins));
                desired.Add((null,new Converted(slot.Name,Files.Hash(file),extent),slot));
            }
            var future=new Dictionary<string,string>();var positions=new List<PackedReplacement>();
            var buffer=new byte[128*1024];
            foreach(var group in desired.GroupBy(x=>x.slot.File)) {
                var next=Files.Beneath(working,group.Key); Directory.CreateDirectory(Path.GetDirectoryName(next));
                using(var original=File.OpenRead(Local("original/"+group.Key)))
                using(var archive=File.Create(next)) {
                    foreach(var item in group.OrderBy(x=>x.slot.Offset)) {
                        var converted=Files.Beneath(item.skin==null?working:library.Folder(item.skin.Id),item.slot.Name+".blk");
                        Verify(converted,item.tex.Sha);
                        var bundle=BlbProbe.Inspect(converted);
                        if(bundle.Nodes.Length==2 && ((item.skin?.TransparentSurfaces??[]).Any(r=>r.Prefab==item.slot.Name) ||
                            TransparencyCatalog.Current.Prefabs.Any(r=>r.Name==item.slot.Name))){
                            if(item.tex.Extent!=TransparentPrefab.MetadataExtent(bundle))throw new InvalidDataException(Locale.Text("installation.InvalidGameMaterialRange"));
                        }else if(item.slot.Aliases.Length==0 && item.slot.Binding==null) {
                            long end=bundle.PayloadOffset;
                            foreach(int length in bundle.CompressedSizes){end+=length;if(end>=item.tex.Extent)break;}
                            if(bundle.Nodes.Length!=1 || end!=item.tex.Extent)throw new InvalidDataException(Locale.Text("installation.Invalid3DModelContainer"));
                        } else if(bundle.Nodes.Length!=2 || item.tex.Extent!=bundle.PayloadOffset+bundle.CompressedSizes[0])
                            throw new InvalidDataException(Locale.Text("installation.InvalidTextureContainer"));
                        PackLayout.CopyUntil(original,archive,item.slot.Offset,buffer);
                        original.Position=checked(item.slot.Offset+item.slot.Length);
                        int position=checked((int)archive.Position);
                        using var src=File.OpenRead(converted);src.CopyTo(archive);
                        positions.Add(new(item.slot,position,checked((int)src.Length),item.tex.Extent));
                    }
                    PackLayout.CopyUntil(original,archive,original.Length,buffer);
                    archive.Flush(true);
                }
                future.Add(group.Key,Files.Hash(next));
            }
            foreach(var rel in indices.Where(affected.Contains)) if(positions.Count>0) {
                var next=Files.Beneath(working,rel);Directory.CreateDirectory(Path.GetDirectoryName(next));
                PackLayout.RepointIndex(Local("original/"+rel),next,rel.StartsWith("Persistent/"),positions);
                future.Add(rel,Files.Hash(next));
            }
            var changes=new List<Change>();
            foreach(var rel in affected) {
                var old=current.Files.GetValueOrDefault(rel,profile.Files[rel]);var next=future.GetValueOrDefault(rel,profile.Files[rel]);
                if(old!=next)changes.Add(new(rel,old,next,File.GetAttributes(Archive(rel)).HasFlag(FileAttributes.ReadOnly)));
            }
            var plan=new Transaction(txnId,new Installed(enabled,future,1),changes);
            Closed();
            Files.Save(Local("pending.json"),plan);
            Finish(plan);
        } finally { if(!Pending && Directory.Exists(working))Directory.Delete(working,true); }
    }
    void Finish(Transaction plan) {
        if(!Guid.TryParseExact(plan.Id,"N",out _))throw new InvalidDataException(Locale.Text("installation.TheJournalIsDamaged"));
        var working=Local("stage-"+plan.Id);
        foreach(var c in plan.Changes) {
            var live=Archive(c.Rel);var now=Files.Hash(live);
            if(now==c.After){SetReadOnly(live,c.ReadOnly);continue;}
            if(now!=c.Before || c.After!=plan.Final.Files.GetValueOrDefault(c.Rel,profile.Files[c.Rel]))
                throw new IOException(Locale.Text("installation.AResourceChangedOutsideWardrobe", c.Rel));
            string candidate=c.After==profile.Files[c.Rel]?Local("original/"+c.Rel):Files.Beneath(working,c.Rel);
            Verify(candidate,c.After);
            // Retain the staged source across a crash, including after individual file replacements.
            var atomic=Local("commit-"+plan.Id+".tmp");
            try {
                File.Copy(candidate,atomic,true);
                SetReadOnly(atomic,false);
                using(var staged=new FileStream(atomic,FileMode.Open,FileAccess.Write,FileShare.None))staged.Flush(true);
                Closed();
                SetReadOnly(live,false);
                try {File.Replace(atomic,live,null,ignoreMetadataErrors:true);}
                finally {SetReadOnly(live,c.ReadOnly);}
            } finally {File.Delete(atomic);}
            Verify(live,c.After);
        }
        Files.Save(Local("active.json"),plan.Final);File.Delete(Local("pending.json"));
        if(Directory.Exists(working))Directory.Delete(working,true);
    }
    static void SetReadOnly(string file,bool required) {
        var flags=File.GetAttributes(file);
        if(flags.HasFlag(FileAttributes.ReadOnly)!=required)
            File.SetAttributes(file,required?flags|FileAttributes.ReadOnly:flags&~FileAttributes.ReadOnly);
    }
}
