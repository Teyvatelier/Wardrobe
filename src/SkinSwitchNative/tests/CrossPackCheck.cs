using System.IO.Compression;
using SkinSwitchNative;

internal static class CrossPackCheck {
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    internal static void Run(string stock,string downloads) {
        var root=Directory.CreateTempSubdirectory("wardrobe-cross-pack-").FullName;
        try {
            string game=Path.Combine(root,"Game"),data=Path.Combine(game,"GenshinImpact_Data");
            Directory.CreateDirectory(game);File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var lib=new WardrobeLibrary(Path.Combine(root,"Library"));var install=new Installation(game,lib,()=>false);
            var profile=Profile.Current;
            CheckInitialPositionBinding(root);
            var partial=new byte[32*32];
            for(int i=0;i<32;i++)BitConverter.TryWriteBytes(partial.AsSpan(i*32),i%2==0?1f:0.8f);
            Check(NativeGeometry.WeightScale(partial,true)==null,"Ordinary missing weights interpreted as resizing");
            for(int i=0;i<32;i++)for(int k=0;k<4;k++)BitConverter.TryWriteBytes(partial.AsSpan(i*32+4*k),0.2f);
            Check(NativeGeometry.WeightScale(partial,false)==null && NativeGeometry.WeightScale(partial,true) is float measured &&
                Math.Abs(measured-0.8f)<0.00001f,"Ambiguous truncated weights require independent resize evidence");
            foreach(var (file,character) in new[]{("arlecchibi_by_parrley","Arlecchino"),("dehya_tosen_jordan_outfit_mod","Dehya"),("lynette_grandstage","Lynette"),("dreamy_cinnamon_roll","HuTao"),
                       ("lynette_xiyuan_-_leomods","Lynette"),("hu_tao_adventure_spirit_nsfw_v1_00","HuTao")}) {
                using var source=new ImportSource(Path.Combine(downloads,file+".zip"));
                var looks=new ImportLooks(file,source.Choices);
                var look=looks.Current();
                if(look.Character!=character){
                    var opt=look.Options.Single(o=>o.Key=="character");looks.Select(opt.Key,Array.IndexOf(opt.Labels,Files.Label(character)));look=looks.Current();
                }
                if(file.StartsWith("hu_tao_adventure")){looks.Select(look.Options.Single().Key,9);look=looks.Current();}
                var selected=look.Items;
                Check(look.Character==character,"Wrong character: "+file);
                if(file.StartsWith("lynette_xiyuan")) {
                    var passes=selected.Single(c=>c.Parts!=null).Parts.Single().Indices;
                    using var pack=ZipFile.OpenRead(Path.Combine(downloads,file+".zip"));
                    var inputs=pack.Entries.Where(e=>e.Name.Length>0).Select(e=>new ImportFile(e.FullName.Replace('/','\\'),e.Open)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
                    var original=inputs.SelectMany(g=>g).Single(f=>Path.GetFileName(f.Name)=="LynetteExtra.ib").Bytes(16*1024*1024);
                    using var combined=new MemoryStream();
                    foreach(var (start,count) in new[]{(38088,7362),(45450,714),(46911,894),(0,38088),(46164,747)})combined.Write(original,start*4,count*4);
                    Check(passes.Length==4 && passes[1].File.Bytes(16*1024*1024).Length==15705*4 && passes[3].File.Bytes(16*1024*1024).SequenceEqual(combined.ToArray()),
                        "Rebound ranges did not follow the index buffer and its material.");
                    var ini=inputs.SelectMany(g=>g).Single(f=>f.Name.EndsWith(".ini",StringComparison.OrdinalIgnoreCase));
                    using var reader=new StreamReader(ini.Open());
                    var ambiguous=reader.ReadToEnd();
                    int rebind=ambiguous.IndexOf("ib = ResourceLynetteExtraIB",StringComparison.Ordinal);
                    int map=ambiguous.IndexOf("ps-t1 = ResourceLynetteExtraDiffuse",rebind,StringComparison.Ordinal);
                    ambiguous=ambiguous.Remove(map,"ps-t1 = ResourceLynetteExtraDiffuse".Length).Insert(map,"ps-t1 = ResourceLynetteBodyDiffuse");
                    var invalid=new ModManifest(new(ini.Name,()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ambiguous))),inputs);
                    invalid.Bind(invalid.Detect().Single(),(_,_)=>{},(_,_)=>{},_=>{},(_,_)=>{});
                    Check(invalid.UnsupportedMeshes.Count>0,"A foreign draw with incompatible textures was accepted.");
                }
                var geometry=selected.Single(c=>c.Parts!=null);
                if(file=="arlecchibi_by_parrley") {
                    var part=geometry.Parts.Single();
                    Check(part.Positions.InitialPosition && Path.GetFileName(part.Positions.Name)=="ArlecchinoPositionBase.buf" &&
                        part.Positions.Bytes(65536*40).Length==14266*40,"Wrong base shape");
                    Check(part.Indices.Select(i=>i.File.Bytes(200000).Length/i.Width).SequenceEqual(new[]{15714,35046,6}),"Missing chibi submesh");
                    Check(selected.Count(c=>c.Parts==null)==8 && !source.UnmappedHides.Contains(character) && part.Hides?.Length==3,"Chibi textures or visibility rules missing");
                }
                if(file=="lynette_grandstage") {
                    var styles=source.Choices.Where(c=>c.Style!=null && c.Slot==geometry.Slot).ToArray();
                    Check(styles.Length==4 && geometry.Style.Default,"Independent hair and sleeve switches were merged");
                    Check(selected.Any(c=>Path.GetFileName(c.Name)=="LynetteDressDiffuse.dds") && selected.Any(c=>Path.GetFileName(c.Name)=="LynetteHeadDiffuse.dds"),"Shared base textures lost a material");
                    var defaultPart=geometry.Parts.Single(p=>p.Style!=null);
                    var groups=defaultPart.Indices.Select(i=>i.File.Bytes(16*1024*1024).Length/i.Width).ToArray();
                    Check(groups.SequenceEqual(new[]{17544,75273,5412,0}),"Wrong default triangle ranges");
                    Check(styles.Select(c=>string.Join(",",c.Parts.Single(p=>p.Style!=null).Indices.Select(i=>i.File.Bytes(16*1024*1024).Length/i.Width))).Distinct().Count()==4,"Duplicate geometry variants");
                }
                if(file=="dreamy_cinnamon_roll")Check(selected.Any(c=>c.Name.Contains("Lavender",StringComparison.OrdinalIgnoreCase)) &&
                    !selected.Any(c=>c.Name.Contains("Cinnamon",StringComparison.OrdinalIgnoreCase) && Path.GetFileName(c.Name).Contains("Cinnamon",StringComparison.OrdinalIgnoreCase)),
                    "Material switch did not use its author's default");
                if(character=="Dehya")Check(selected.Count(c=>c.Slot.Binding?.Property=="_NormalPackageMap")==2,"Dehya shared normals unresolved");
                var paths=selected.Select(c=>c.Slot.File).Concat(selected.Where(c=>c.Slot.Binding!=null).Select(c=>profile.Template(c.Slot.Binding.Template).File))
                    .Concat(profile.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct().ToArray();
                foreach(var rel in paths) {
                    var dst=Path.Combine(data,rel);if(File.Exists(dst))continue;
                    string original=Path.Combine(stock,".skinswitch-native","original",rel);Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(File.Exists(original)?original:Path.Combine(stock,"GenshinImpact_Data",rel),dst);File.SetAttributes(dst,FileAttributes.Normal);
                }
                var (skin,notes)=lib.Import(game,look.Title,selected,true);
                foreach(var c in selected.Where(c=>c.Slot.Binding!=null))NormalMapCheck.VerifyMaterial(lib,skin,c,data,root);
                bool chibi=file=="arlecchibi_by_parrley";
                WardrobeCheck.VerifyModel(lib,skin,geometry,chibi?6:0,scaledWeights:chibi);
                if(chibi) {
                    var body=geometry.Parts.Single();
                    float? authored=NativeGeometry.WeightScale(body.Weights.Bytes(65536*32),body.UsesVerticalOffset);
                    Check(body.UsesVerticalOffset && authored.HasValue && Math.Abs(authored.Value-0.819f)<0.00001f &&
                        notes.Any(n=>n.Contains("Масштаб")),"Missing author scale or offset notice");
                    Check(!notes.Any(n=>n.Contains("прихованих")),"Original face hashes did not match");
                    VerifyHiddenMeshes(lib,skin,geometry,data,root);
                    var p=geometry.Parts.Single();
                    // Make a visible triangle lose exactly one bone binding.
                    var weights=p.Weights.Bytes(65536*32);
                    var (ib,width)=p.Indices.First();var raw=ib.Bytes(16*1024*1024);
                    int ReadVertex(int at)=>width==4?BitConverter.ToInt32(raw,at):BitConverter.ToUInt16(raw,at);
                    int vertex=Enumerable.Range(0,raw.Length/(3*width)).Select(i=>Enumerable.Range(0,3).Select(k=>ReadVertex((3*i+k)*width)).ToArray())
                        .First(tri=>tri.Distinct().Count()==3 && tri.All(v=>weights.AsSpan(32*v,16).IndexOfAnyExcept((byte)0)>=0))[0];
                    weights.AsSpan(32*vertex,16).Clear();
                    var visible=p with {Weights=new("incomplete.buf",()=>new MemoryStream(weights))};
                    try {lib.Import(game,"invalid triangle",[geometry with {Parts=[visible]}],false);throw new Exception("Imported visible unweighted triangle");}
                    catch(IOException e) when(e.InnerException is InvalidDataException d && d.Message.Contains("прив’язки до скелета")){}
                    CheckSecondaryInfluence(lib,game,geometry,p,vertex);
                }
                install.Apply("enable",skin.Id);WardrobeCheck.VerifyInstance(game,lib,skin);
                install.Apply("disable",skin.Id);
                foreach(var rel in paths)Check(Files.Hash(Path.Combine(data,rel))==profile.Files[rel],"Restore failed for "+rel);
                Console.WriteLine($"PASS {file}: {selected.Count} selected parts; exact mesh and material bytes, enable/disable and restore. Other DDS: {source.Other.Count}");
            }
            // Two material groups explicitly reference one file with an arbitrary name.
            string zip=Path.Combine(root,"shared.zip");
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)){
                using(var w=archive.CreateEntry("paint.dds").Open())w.WriteByte(42);
                using(var w=archive.CreateEntry("paint_backup.dds").Open())w.WriteByte(11);
                var c=CharacterCatalog.Current.Costumes.Single(s=>s.Id=="Dehya").Components.First();
                var maps=c.Materials.Where(m=>m.Kind=="NormalMap").ToArray();
                foreach(var spare in new[]{"extras/"+maps[0].Stem+".dds",maps[1].Stem+".dds"}){
                    using var dest=archive.CreateEntry(spare).Open();dest.WriteByte(12);
                }
                using var text=new StreamWriter(archive.CreateEntry("skin.ini").Open());
                text.WriteLine("[ResourceCustom]\nfilename=paint.dds");
                text.WriteLine($"[ResourceNotBound]\nfilename=extras/{maps[0].Stem}.dds");
                foreach(var first in c.First)text.WriteLine($"[TextureOverride{first}]\nhash={c.Ib}\nmatch_first_index={first}\nResource\\GIMI\\NormalMap=ref ResourceCustom");
            }
            using var shared=new ImportSource(zip);
            Check(shared.Choices.Count==2 && shared.Choices.Select(c=>c.Slot.Offset).Distinct().Count()==2 && shared.Backups.SequenceEqual(new[]{"paint_backup.dds"}),"Renamed shared file or backup was lost");
            Check(shared.Other.Count==0 && shared.Choices.All(c=>c.Name=="paint.dds") && new ImportLooks(shared.Title,shared.Choices).Current().Options.Count==0,
                "An unused or loose name overrode the shared material binding");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckSecondaryInfluence(WardrobeLibrary lib,string game,Choice geometry,PartFiles part,int vertex){
        var weights=part.Weights.Bytes(65536*32);
        int at=vertex*32,bone=BitConverter.ToInt32(weights,at+16);
        foreach(var (missing,partial,accepted) in new[]{(0.125f,true,true),(0.125f,false,false),(0.8f,true,false),(1f,true,false)}){
            weights.AsSpan(at,32).Clear();
            BitConverter.TryWriteBytes(weights.AsSpan(at),1f-missing);
            BitConverter.TryWriteBytes(weights.AsSpan(at+4),missing);
            BitConverter.TryWriteBytes(weights.AsSpan(at+16),bone);
            BitConverter.TryWriteBytes(weights.AsSpan(at+20),99999);
            var changed=part with {Weights=new("weights.buf",()=>new MemoryStream(weights))};
            try{
                var (skin,notes)=lib.Import(game,"test influence",[geometry with {Parts=[changed]}],partial);
                Check(accepted && notes.Any(n=>n.Contains("Скориговано прив’язку")),"Unreported or unexpected bone repair");
                var raw=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(lib.Folder(skin.Id),geometry.Slot.Name+".blk")));
                int mesh=SerializedProbe.Objects(raw).Single(o=>o.ID==part.Layout.ObjectId).Offset;
                int ib=mesh+part.Layout.IndexField,w=mesh+((part.Layout.IndexField+7+BitConverter.ToInt32(raw,ib))&~3)+4+at;
                Check(BitConverter.ToSingle(raw,w)==1f && BitConverter.ToSingle(raw,w+4)==0 && BitConverter.ToInt32(raw,w+16)==bone &&
                    BitConverter.ToInt32(raw,w+20)==0,"Native mesh retained invalid bone data");
            }catch(IOException ex) when(!accepted && ex.InnerException is InvalidDataException e && e.Message.Contains("кісток")){}
        }
    }
    static void VerifyHiddenMeshes(WardrobeLibrary lib,Skin skin,Choice model,string data,string root) {
        var slot=model.Slot;var packed=new byte[slot.Length];
        using(var file=File.OpenRead(Path.Combine(data,slot.File))){file.Position=slot.Offset;file.ReadExactly(packed);}
        string original=Path.Combine(root,"original-mesh.blk");File.WriteAllBytes(original,packed);
        var before=BlbProbe.Extract(BlbProbe.Inspect(original));
        var after=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(lib.Folder(skin.Id),slot.Name+".blk")));
        var objs=SerializedProbe.Objects(before);var converted=SerializedProbe.Objects(after).ToDictionary(o=>o.ID);
        var hidden=new HashSet<string>();var part=model.Parts.Single();
        foreach(var obj in objs.Where(o=>o.ID!=part.Layout.ObjectId)) {
            var expected=before.AsSpan(obj.Offset,obj.Size).ToArray();
            var next=converted[obj.ID];
            if(obj.ClassID==43 && SerializedProbe.Name(before,obj) is "Brow" or "Face" or "Face_Eye") {
                int g=(BitConverter.ToInt32(expected)+7)&~3;int count=BitConverter.ToInt32(expected,g);
                for(int i=0;i<count;i++){
                    var field=expected.AsSpan(g+8+48*i,4);Check(BitConverter.ToInt32(field)>0,"Empty original submesh");field.Clear();
                }
                hidden.Add(SerializedProbe.Name(before,obj));
            }
            Check(after.AsSpan(next.Offset,next.Size).SequenceEqual(expected),"Unexpected auxiliary mesh change "+obj.ID);
        }
        Check(hidden.Count==3,"Missing original facial meshes");
        var invalid=part with {Hides=[new("00000000","27ee1dab"),new(part.Hides[0].Anchor,"ffffffff")]};
        var updates=new Dictionary<long,byte[]>();var warnings=new List<string>();
        AuxiliaryMeshes.Hide(before,objs,[invalid],updates,warnings);
        Check(updates.Count==0 && warnings.Count==1,"Unmatched visibility rules changed native geometry");
    }
    static void CheckInitialPositionBinding(string root) {
        var costume=CharacterCatalog.Current.Costumes.Single(c=>c.Id=="Dehya");
        var c=costume.Components.First(p=>p.Layout!=null);
        var files=new[]{"neutral.vb","blink.buf","bones.buf","uv.buf","faces.ib"}.Select(name=>new ImportFile(name,()=>Stream.Null)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
        string mesh=$"[TextureOverrideP]\nhash={c.Position}\nvb0=ResourceWork\n[TextureOverrideW]\nhash={c.Blend}\nvb1=ResourceBones\n[TextureOverrideUV]\nhash={c.Texcoord}\nvb1=ResourceUV\n"+
            string.Concat(c.First.Select(n=>$"[TextureOverride{n}]\nhash={c.Ib}\nmatch_first_index={n}\nib=ResourceTri\n"))+
            "[ResourceWork]\n[ResourceFirst]\nfilename=neutral.vb\nstride=40\n[ResourceOther]\nfilename=blink.buf\nstride=40\n"+
            "[ResourceBones]\nfilename=bones.buf\nstride=32\n[ResourceUV]\nfilename=uv.buf\n[ResourceTri]\nfilename=faces.ib\nformat=R32_UINT\n"+
            "[CommandListAnimation]\nResourceWork=copy ResourceOther\n";
        const string init="ResourceWork=copy ResourceFirst";
        // Different character and arbitrary filenames: take the 32-byte skinning stream
        // from the position pass without confusing it with VB1 on the UV pass.
        string combined=mesh.Replace("vb0=ResourceWork","vb0=ResourceFirst\nvb1=ResourceBones")
            .Replace($"hash={c.Blend}\nvb1=ResourceBones",$"hash={c.Blend}");
        string first=$"match_first_index={c.First[0]}\nib=ResourceTri";
        foreach(var (command,hidden) in new[]{("ib=NuLl",true),("ib=ResourceMissing",false),
            ("if $optional == 1\nib=null\nendif",false),("drawindexed=auto\nib=null",false)}){
            string ini=combined.Replace(first,$"match_first_index={c.First[0]}\n{command}");
            var manifest=new ModManifest(new("shape.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),files);
            var parts=new List<PartFiles>();manifest.Bind(costume,(_,_)=>{},(_,p)=>parts.Add(p),_=>{},(_,_)=>{});
            Check(parts.Count==(hidden?1:0) && parts.All(p=>p.Indices.Length==c.Groups.Length &&
                p.Indices[0].File.IsEmpty() && p.Indices.Skip(1).All(i=>i.File.Name=="faces.ib")),"Unexpected unbound index group: "+command);
        }
        foreach(var (ini,expected) in new[]{(combined,true),(combined.Replace($"[TextureOverrideW]\nhash={c.Blend}\n",""),true),
            (combined.Replace("stride=32","stride=20"),false),(combined.Replace("vb1=ResourceBones","if $mode\nvb1=ResourceBones\nendif"),false),
            (combined.Replace("vb1=ResourceBones","vb1=ResourceBones\nvb1=ResourceOther"),false),
            (combined.Replace("vb1=ResourceBones","vb1=ResourceMissing"),false)}){
            var manifest=new ModManifest(new("other-name.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),files);
            var parts=new List<PartFiles>();manifest.Bind(costume,(_,_)=>{},(_,p)=>parts.Add(p),_=>{},(_,_)=>{});
            Check(parts.Count==(expected?1:0) && parts.All(p=>p.Positions.Name=="neutral.vb" && p.Weights.Name=="bones.buf" && p.Uvs.Name=="uv.buf"),
                "Incorrect paired vertex streams");
            Check(expected==(manifest.UnsupportedMeshes.Count==0),"Unresolved combined stream was not reported");
        }
        foreach(var (commands,expected) in new[]{(init,true),("",false),("if $state\n"+init+"\nendif",false),(init+"\nResourceWork=copy ResourceOther",false),
            (init+"\n[Constants]\npost ResourceWork=copy ResourceOther",false),("ResourceWork=copy ResourceBones",false)}) {
            string ini="[Constants]\n"+commands+"\n"+mesh;
            var manifest=new ModManifest(new("outfit.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),files);
            var parts=new List<PartFiles>();manifest.Bind(costume,(_,_)=>{},(_,p)=>parts.Add(p),_=>{},(_,_)=>{});
            Check(parts.Count==(expected?1:0) && parts.All(p=>p.Positions.InitialPosition && p.Positions.Name=="neutral.vb"),"Unproven initial position: "+commands);
            Check((manifest.MissingPositions.Count==0)==expected,"Missing position was not reported");
        }
        foreach(var (draw,nonempty,hidden) in new[]{("auto","",true),("auto","faces.ib",false),
            ("auto","bones.buf",false),("auto","neutral.vb",false),("auto","uv.buf",false),("3,0,0","",false),("","",false)}){
            string skip=draw==""?"":$"[TextureOverrideSkip]\nhash={c.Ib}\nhandling=skip\ndrawindexed={draw}\n";
            string ini="[Constants]\n"+init+"\n"+mesh+skip;
            var streams=files.SelectMany(g=>g).Select(f=>f.Name==nonempty?f with {Open=()=>new MemoryStream(new byte[12])}:f)
                .ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
            var manifest=new ModManifest(new("empty.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),streams);
            var parts=new List<PartFiles>();manifest.Bind(costume,(_,_)=>{},(_,p)=>parts.Add(p),_=>{},(_,_)=>{});
            Check(parts.Single().Hidden==hidden,"Incorrect visibility for empty streams: "+draw+" "+nonempty);
        }
        string folder=Path.Combine(root,"ambiguous");Directory.CreateDirectory(folder);
        string prefix=costume.Id+c.Name;
        foreach(string file in files.Select(g=>g.Key).Concat(new[]{prefix+"Position.buf",prefix+"Blend.buf",prefix+"Texcoord.buf"}))
            File.WriteAllBytes(Path.Combine(folder,file),[]);
        foreach(string group in c.Groups) {
            string name=prefix+group+".ib";File.WriteAllBytes(Path.Combine(folder,name),[]);
            mesh+=$"[Resource{group}File]\nfilename={name}\nformat=R32_UINT\n";
        }
        File.WriteAllText(Path.Combine(folder,"outfit.ini"),mesh);
        using var runtimeOnly=new ImportSource(folder);
        Check(runtimeOnly.MissingPositionCharacters.Contains(costume.Character) && !runtimeOnly.Choices.Any(p=>p.Parts!=null),
            "Filename fallback replaced an unresolved working buffer");
        string guarded=$"[Constants]\nglobal $drawn=0\n[Present]\npost $drawn=0\npost $other=0\n[TextureOverrideTarget]\nhash={c.Position}\n$drawn=1\n"+
            "[TextureOverrideAccessory]\nhash=1234abcd\nif $drawn == 1\nhandling=skip\nendif\n";
        foreach(var (ini,expected) in new[]{(guarded,true),(guarded.Replace("if $drawn == 1","if $skill"),false),
            (guarded.Replace("$drawn=1\n","if $skill\n$drawn=1\nendif\n"),false),(guarded+"[KeySkill]\n$drawn=1\n",false)}) {
            var manifest=new ModManifest(new("renamed.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(ini))),files);
            var rules=manifest.HideRules(costume).ToArray();
            Check(rules.Length==(expected?1:0) && rules.All(r=>r.Component==c && r.Request==new MeshHideRequest(c.Ib,"1234abcd")),
                "Conditional visibility was attributed to the wrong trigger");
        }
    }
}
