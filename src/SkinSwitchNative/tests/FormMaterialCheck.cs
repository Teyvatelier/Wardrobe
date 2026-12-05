using System.Text;
using System.Text.RegularExpressions;
using System.IO.Compression;
using SkinSwitchNative;

internal static class FormMaterialCheck {
    static void Check(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
    internal static void Run(string game,string archive,string existing=null,string id=null,bool variants=false){
        string root=Directory.CreateTempSubdirectory("wardrobe-forms-").FullName;
        try{
            var library=new WardrobeLibrary(Path.Combine(root,"Library"));
            using var input=new ImportSource(archive);
            var look=new ImportLooks(input.Title,input.Choices).All().Single();
            if(variants)CheckVariantImport(archive,look,input,root);
            var skin=library.Import(game,look.Title,look.Items,true).skin;
            if(existing!=null){
                var saved=new WardrobeLibrary(existing);var old=saved.Get(id);
                var expected=skin.Textures.Select(t=>(t.Slot,t.Sha,string.Join("|",t.AdditionalSlots??[]))).ToHashSet();
                Check(expected.SetEquals(old.Textures.Select(t=>(t.Slot,t.Sha,string.Join("|",t.AdditionalSlots??[])))),"Stored JK edition differs from the ZIP");
                Directory.CreateDirectory(library.Folder(old.Id));
                foreach(string file in Directory.GetFiles(saved.Folder(old.Id)).Where(p=>Path.GetExtension(p) is ".json" or ".blk"))
                    File.Copy(file,Path.Combine(library.Folder(old.Id),Path.GetFileName(file)));
                skin=old;
            }
            var plans=FormProfile.For([skin]).ToArray();
            Check(plans.Length==2 && plans.All(p=>p.protectedMaps.Count>=(variants?3:4)),"Expected both transitions and the edited materials");
            string copy=Path.Combine(root,"Game"),data=Path.Combine(copy,"GenshinImpact_Data");
            Directory.CreateDirectory(copy);File.WriteAllText(Path.Combine(copy,"config.ini"),"[General]\ngame_version=7.2.0");
            File.WriteAllBytes(Path.Combine(copy,"GenshinImpact.exe"),[]);
            var indexes=Profile.Current.Files.Keys.Where(f=>f.EndsWith(Profile.Index)).ToArray();
            var files=skin.Textures.Select(t=>Profile.ByName[t.Slot].File).Concat(plans.Select(p=>p.slot.File)).Concat(indexes).Distinct().ToArray();
            foreach(string rel in files){
                string dest=Path.Combine(data,rel),stock=Path.Combine(game,".skinswitch-native","original",rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(File.Exists(stock)?stock:Path.Combine(game,"GenshinImpact_Data",rel),dest);
            }
            var inst=new Installation(copy,library,()=>false);
            inst.Apply("enable",skin.Id);
            NativeTextures.Init(root);
            foreach(var index in indexes){
                var raw=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(data,index)));
                foreach(var (slot,maps) in plans){
                    int at=(index.StartsWith("Persistent")?slot.Persistent:slot.Streaming)[0];
                    int pos=BitConverter.ToInt32(raw,at+4),len=BitConverter.ToInt32(raw,at+8);
                    Check(pos>=0 && len>0,"Form resources missing from "+index);
                    using var file=File.OpenRead(Path.Combine(data,slot.File));
                    using var original=File.OpenRead(Files.Stock(copy,slot.File));
                    byte[] Read(FileStream stream,int offset,int length){
                        var bytes=new byte[length];stream.Position=offset;stream.ReadExactly(bytes);
                        string tmp=Path.Combine(root,"check.blk");File.WriteAllBytes(tmp,bytes);
                        return BlbProbe.Extract(BlbProbe.Inspect(tmp));
                    }
                    var stock=Read(original,slot.Offset,slot.Length);var installed=Read(file,pos,len);
                    CheckLists(stock,installed,maps,FormVariant.Redirects(slot,[skin]));
                    var one=new Dictionary<string,HashSet<string>>{{"Avatar_Girl_Sword_Furina_Mat_Dress",["_LightMapTex"]}};
                    CheckLists(stock,FormMaterials.Filter(stock,one),one);
                }
            }
            if(variants){
                var alt=look.Items.Single(c=>c.Slot.Binding?.FormCopy==true);
                var host=skin.Textures.Single(t=>t.Contains(alt.Slot.Name));
                var packed=BlbProbe.Inspect(Path.Combine(library.Folder(skin.Id),host.Slot+".blk"));
                var raw=BlbProbe.Extract(packed);var objects=SerializedProbe.Objects(raw);
                var tex=objects.Single(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==alt.Slot.Name);
                var material=objects.Single(o=>o.ID==NativeMaterialTexture.FormMaterialId && o.ClassID==21);
                byte[] prop=Encoding.ASCII.GetBytes(alt.Slot.Binding.Property);
                int point=material.Offset+raw.AsSpan(material.Offset,material.Size).IndexOf(prop)+((prop.Length+3)&~3);
                Check(BitConverter.ToInt32(raw,point)==0 && BitConverter.ToInt64(raw,point+4)==tex.ID,"Private material does not use its own texture");
                using var stream=new MemoryStream(new ImportFile(alt.Name,alt.Open).Bytes(90*1024*1024));
                var dds=NativeTextures.ReadDds(stream,out _,out _,out _);
                Check(raw.AsSpan(packed.Nodes[1].Offset,dds.Length).SequenceEqual(dds),"Alternate texture pixels differ");
                using var src=File.OpenRead(Path.Combine(data,alt.Slot.File));src.Position=alt.Slot.Offset;
                var original=new byte[alt.Slot.Length];src.ReadExactly(original);var tmp=Path.Combine(root,"original.blk");File.WriteAllBytes(tmp,original);
                var before=BlbProbe.Extract(BlbProbe.Inspect(tmp));var mat=SerializedProbe.Objects(before).Single(o=>o.ClassID==21);
                var retained=objects.Single(o=>o.ID==mat.ID);Check(before.AsSpan(mat.Offset,mat.Size).SequenceEqual(raw.AsSpan(retained.Offset,retained.Size)),"Changed original donor material");
            }
            inst.Apply("disable",skin.Id);
            foreach(string rel in files)Check(Files.Hash(Path.Combine(data,rel))==Profile.Current.Files[rel],"Original not restored: "+rel);
            Console.WriteLine("PASS import, both form resources in both game indexes, per-material properties, independent NPC rows and restoration.");
        } finally {Directory.Delete(root,true);}
    }
    static void CheckVariantImport(string archive,LookSelection look,ImportSource input,string root){
        using var zip=ZipFile.OpenRead(archive);
        var dds=zip.Entries.Where(e=>e.Name.EndsWith(".dds",StringComparison.OrdinalIgnoreCase)).Select(e=>e.Name).ToHashSet();
        Check(input.Other.Count==0 && dds.SetEquals(look.Items.Where(c=>c.Parts==null).Select(c=>Path.GetFileName(c.Name))),"Not every DDS is bound");
        Check(look.Items.Single(c=>c.Slot.Binding?.FormCopy==true).Name.EndsWith("DarkHeadDiffuse.dds"),"Dark head map missing");
        Check(look.Items.Any(c=>c.Name.EndsWith("WhiteDressDiffuse.dds") && c.Slot.Binding?.Property=="_MainTex"),"Dress color missing");
        Check(look.Items.Single(c=>c.Parts!=null).Parts.Count==2,"Missing a mesh");
        var ini=zip.Entries.Single(e=>e.Name.EndsWith(".ini"));
        using var reader=new StreamReader(ini.Open());string config=reader.ReadToEnd();
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in zip.Entries.Where(e=>e.Name!=ini.Name && e.Name.Length>0))names[file.Name]="data"+names.Count+Path.GetExtension(file.Name);
        foreach(Match m in Regex.Matches(config,@"\[(Resource\w+)\]",RegexOptions.IgnoreCase))names[m.Groups[1].Value]="ResourceFile"+names.Count;
        names["CommandListFurinaWhiteHead"]="CommandListSurface";names["$swapvar"]="$appearance";
        names["3c8a32d4"]="dead1101";names["669be7b7"]="dead1102";
        config=Regex.Replace(config,string.Join("|",names.Keys.OrderByDescending(k=>k.Length).Select(Regex.Escape)),m=>names[m.Value],RegexOptions.IgnoreCase);
        string path=Path.Combine(root,"renamed.zip");
        using(var result=ZipFile.Open(path,ZipArchiveMode.Create)){
            foreach(var entry in zip.Entries.Where(e=>names.ContainsKey(e.Name))){using var src=entry.Open();using var dest=result.CreateEntry(names[entry.Name]).Open();src.CopyTo(dest);}
            using var writer=new StreamWriter(result.CreateEntry("anonymous.ini").Open());writer.Write(config);
        }
        using var renamed=new ImportSource(path);var other=new ImportLooks(renamed.Title,renamed.Choices).All().Single();
        Check(renamed.Other.Count==0 && other.Items.Select(c=>c.Slot.Name).ToHashSet().SetEquals(look.Items.Select(c=>c.Slot.Name)),"Bindings depended on filenames or old IB hashes");
        foreach(var c in look.Items.Where(c=>c.Parts==null))Check(other.Items.Single(v=>v.Slot.Name==c.Slot.Name).Name==names[Path.GetFileName(c.Name)],"Renamed texture bound to wrong slot");
    }
    static void CheckLists(byte[] stock,byte[] actual,Dictionary<string,HashSet<string>> maps,Dictionary<string,FormDonor> redirects=null){
        static Dictionary<string,(long Source,long A,long B)> Rows(byte[] raw){
            var controller=SerializedProbe.Objects(raw).Single(o=>o.ClassID==114 && o.Size>500);
            var text=Encoding.ASCII.GetString(raw,controller.Offset,controller.Size);
            var rows=new Dictionary<string,(long,long,long)>();
            foreach(Match name in Regex.Matches(text,@"Avatar_\w+?_Mat_\w+")){
                int at=(controller.Offset+name.Index+name.Length+3)&~3;
                rows.Add(name.Value,(BitConverter.ToInt64(raw,at+4),BitConverter.ToInt64(raw,at+16),BitConverter.ToInt64(raw,at+28)));
            }
            return rows;
        }
        static string[] Properties(byte[] raw,long id){
            var o=SerializedProbe.Objects(raw).Single(o=>o.ID==id && o.ClassID==114);
            return Regex.Matches(Encoding.ASCII.GetString(raw,o.Offset,o.Size),@"_[A-Za-z][a-zA-Z0-9]+").Select(m=>m.Value).ToArray();
        }
        var after=Rows(actual);var before=Rows(stock);Check(before.Count==10 && before.Count==after.Count,"Lost form material rows");
        foreach(var (name,old) in before){
            var next=after[name];
            Check(redirects?.ContainsKey(name)==true? next.Source==NativeMaterialTexture.FormMaterialId && old.Source==redirects[name].ObjectId : old.Source==next.Source,"Incorrect source material: "+name);
            if(!maps.TryGetValue(name,out var protectedMaps)){Check(next==old,"Changed an unrelated material: "+name);continue;}
            foreach(var (a,b) in new[]{(old.A,next.A),(old.B,next.B)})
                Check(Properties(stock,a).Where(p=>!protectedMaps.Contains(p)).SequenceEqual(Properties(actual,b)),"Incorrect transition properties: "+name);
        }
    }
}
