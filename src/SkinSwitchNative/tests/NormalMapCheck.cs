using System.IO.Compression;
using System.Text;
using SkinSwitchNative;

internal static class NormalMapCheck {
    static void Check(bool value,string msg){if(!value)throw new InvalidDataException(msg);}
    static int I(byte[] bytes,int field)=>BitConverter.ToInt32(bytes,field);
    public static void Run(string originalGame,string zip) {
        using var source=new ImportSource(zip);
        using var dialog=new ImportDialog(source);
        var maps=dialog.Chosen.Where(c=>c.Slot.Binding?.Property=="_NormalPackageMap").ToArray();
        Check(maps.Length==2 && maps.All(m=>m.Declared) && source.Other.All(f=>!f.EndsWith("NormalMap.dds")),"Both default material maps must be recognized");
        var selector=WardrobeCheck.Descendants(dialog).OfType<ComboBox>().Single();
        Check(selector.AccessibleName=="HairToggle" && selector.Items.Cast<string>().SequenceEqual(new[]{"Hair1","Hair2 + Liborn2"}) && selector.SelectedIndex==0,
            "Expected a single author-defined hairstyle selector");
        var surface=dialog.Chosen.Where(c=>c.Parts==null).ToArray();
        Check(surface.Length==7 && surface.All(c=>c.Declared && !c.Name.Contains("Dress",StringComparison.OrdinalIgnoreCase)),"Hidden group supplied a texture");
        var profile=Profile.Current;
        string root=Directory.CreateTempSubdirectory("wardrobe-material-check-").FullName;
        try {
            string game=Path.Combine(root,"Game"),data=Path.Combine(game,"GenshinImpact_Data");
            Directory.CreateDirectory(game);File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(originalGame,"config.ini"),Path.Combine(game,"config.ini"));
            var paths=dialog.Chosen.Select(c=>c.Slot.File).Concat(dialog.Chosen.Where(c=>c.Slot.Binding!=null).Select(m=>profile.Template(m.Slot.Binding.Template).File))
                .Concat(profile.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct().ToArray();
            foreach(string rel in paths) {
                string original=Path.Combine(originalGame,".skinswitch-native","original",rel);
                string dst=Path.Combine(data,rel);Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(File.Exists(original)?original:Path.Combine(originalGame,"GenshinImpact_Data",rel),dst);
                Check(Files.Hash(dst)==profile.Files[rel],"Stock fixture mismatch "+rel);
                File.SetAttributes(dst,FileAttributes.Normal);
            }
            var lib=new WardrobeLibrary(Path.Combine(root,"Library"));
            var skin=lib.Import(game,"Nocturne Arlecchino",dialog.Chosen,false).skin;
            var inst=new Installation(game,lib,()=>false);
            inst.Apply("enable",skin.Id);WardrobeCheck.VerifyInstance(game,lib,skin);
            VerifyOutfit(lib,skin,dialog.Chosen.Single(c=>c.Parts!=null),zip,false);
            foreach(var map in maps) {
                Check(skin.Textures.Any(t=>t.Contains(map.Slot.Name)),"Converted map is absent");
                VerifyMaterial(lib,skin,map,data,root);
            }
            selector.SelectedIndex=1;
            Check(dialog.Chosen.Where(c=>c.Parts==null).SequenceEqual(surface) && dialog.SkinTitle.Contains((string)selector.SelectedItem),"A hairstyle choice changed unrelated textures");
            var alternate=lib.Import(game,dialog.SkinTitle,dialog.Chosen,false).skin;
            inst.Apply("enable",alternate.Id);WardrobeCheck.VerifyInstance(game,lib,alternate);
            Check(inst.Current().Enabled.Count==1 && inst.Current().Enabled["Arlecchino"]==alternate.Id,"Hairstyles were stacked");
            VerifyOutfit(lib,alternate,dialog.Chosen.Single(c=>c.Parts!=null),zip,true);
            inst.Apply("disable",alternate.Id);
            foreach(string rel in paths)Check(Files.Hash(Path.Combine(data,rel))==profile.Files[rel],"Restore mismatch "+rel);
            VerifyRenamed(root,maps);
            Console.WriteLine($"PASS Nocturne ZIP, {dialog.Chosen.Count} selected resources per hairstyle, both authored meshes, seven shared textures, independent normal maps, both indices and byte-exact restore.");
        } finally {Directory.Delete(root,true);}
    }
    static void VerifyOutfit(WardrobeLibrary library,Skin skin,Choice model,string source,bool second) {
        var part=model.Parts.Single();
        WardrobeCheck.VerifyModel(library,skin,model);
        var mesh=BlbProbe.Extract(BlbProbe.Inspect(Path.Combine(library.Folder(skin.Id),model.Slot.Name+".blk")));
        var obj=SerializedProbe.Objects(mesh).Single(o=>o.ID==part.Layout.ObjectId);
        int groups=obj.Offset+4+((I(mesh,obj.Offset)+3)&~3);
        int indices=obj.Offset+part.Layout.IndexField+4;
        using var archive=ZipFile.OpenRead(source);
        void Compare(int group,string file,int first,int count) {
            int descriptor=groups+4+48*group;
            Check(I(mesh,descriptor+4)==count,"Wrong authored triangle count");
            using var reader=new BinaryReader(archive.Entries.Single(e=>e.Name==file).Open());
            reader.ReadBytes(first*4);
            int start=indices+I(mesh,descriptor);
            for(int n=0;n<count;n++)Check(reader.ReadInt32()==BitConverter.ToUInt16(mesh,start+2*n),"Wrong triangles in "+file);
        }
        Compare(0,"ArlecchinoHead.ib",second?18891:0,second?13311:18891);
        Compare(1,"ArlecchinoBody.ib",0,second?83616:81288);
        Check(I(mesh,groups)==3 && I(mesh,groups+4+2*48+4)==0,"Dress must remain an empty material group");
    }
    internal static void VerifyMaterial(WardrobeLibrary lib,Skin skin,Choice map,string data,string root) {
        var slot=map.Slot;
        var converted=skin.Textures.Single(t=>t.Contains(slot.Name));
        var bundle=BlbProbe.Inspect(Path.Combine(lib.Folder(skin.Id),converted.Slot+".blk"));var raw=BlbProbe.Extract(bundle);
        using var dds=new MemoryStream();using(var src=map.Open())src.CopyTo(dds);
        byte[] originalDds=dds.ToArray();
        var stream=bundle.Nodes[1];var cab=bundle.Nodes[0];
        Check(stream.Offset==cab.Size && stream.Path==cab.Path+".resS","Wrong texture stream for "+map.Name);
        var stockBytes=new byte[slot.Length];
        using(var s=File.OpenRead(Path.Combine(data,slot.File))){s.Position=slot.Offset;s.ReadExactly(stockBytes);}
        var stockFile=Path.Combine(root,"stock.blk");File.WriteAllBytes(stockFile,stockBytes);
        var stockBundle=BlbProbe.Inspect(stockFile);var old=BlbProbe.Extract(stockBundle);
        Check(cab.Path==stockBundle.Nodes[0].Path,"Material bundle identity changed");
        var objects=SerializedProbe.Objects(raw);var tex=objects.Single(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==slot.Name);
        Check(SerializedProbe.Name(raw,tex)==slot.Name,"Wrong texture object");
        int f=tex.Offset+4+((I(raw,tex.Offset)+3)&~3);
        Check(I(raw,f+8)==I(originalDds,16) && I(raw,f+12)==I(originalDds,12) &&
            I(raw,f+20)==25 && I(raw,f+24)==Math.Max(1,I(originalDds,28)) && I(raw,f+16)==originalDds.Length-148 && I(raw,f+88)==originalDds.Length-148 &&
            raw.AsSpan(stream.Offset+I(raw,f+84),I(raw,f+88)).SequenceEqual(originalDds.AsSpan(148)) &&
            Encoding.ASCII.GetString(raw,f+96,I(raw,f+92))=="archive:/"+cab.Path+"/"+stream.Path,"Bad Texture2D or stream metadata");
        foreach(var obj in SerializedProbe.Objects(old)) {
            var updated=objects.Single(o=>o.ID==obj.ID);
            var before=old.AsSpan(obj.Offset,obj.Size).ToArray();var after=raw.AsSpan(updated.Offset,updated.Size).ToArray();
            foreach(var local in objects.Where(o=>o.ClassID==28)){
            var target=Profile.Current.Targets.Single(s=>s.Name==SerializedProbe.Name(raw,local));int fileField;
            if(obj.ClassID==21) {
                var property=Encoding.ASCII.GetBytes(target.Binding.Property);
                int key=before.AsSpan().IndexOf(property);
                Check(key>=4 && I(before,key-4)==property.Length,"Original material lacks expected property");
                fileField=key+((property.Length+3)&~3);
            } else {
                Check(obj.ClassID==142,"Unexpected object in reference fixture");
                int table=4+((I(before,0)+3)&~3);
                fileField=Enumerable.Range(0,I(before,table)).Select(i=>table+4+i*12).Single(p=>BitConverter.ToInt64(before,p+4)==local.ID);
            }
            Check(I(before,fileField)>0 && I(after,fileField)==0 && BitConverter.ToInt64(after,fileField+4)==local.ID,"Local reference missing");
            Array.Copy(before,fileField,after,fileField,4);
            }
            Check(before.AsSpan().SequenceEqual(after),"Unrelated material settings or dependencies changed");
        }
    }
    static void VerifyRenamed(string root,Choice[] maps) {
        string zip=Path.Combine(root,"renamed.zip");
        using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create)) {
            var ini=new StringBuilder();
            foreach(var map in maps) {
                bool head=map.Name.EndsWith("HeadNormalMap.dds");string id=head?"X":"Y";
                using var src=map.Open();using var dst=archive.CreateEntry(id+".dds",CompressionLevel.NoCompression).Open();src.CopyTo(dst);
                ini.AppendLine($"[Resource{id}]\nfilename={id}.dds\n[TextureOverride{id}]\nhash=e811d2a1\nmatch_first_index={(head?0:40179)}\nResource\\GIMI\\NormalMap=ref Resource{id}");
            }
            using var text=new StreamWriter(archive.CreateEntry("skin.ini").Open());text.Write(ini.ToString());
        }
        using var source=new ImportSource(zip);
        Check(source.Choices.Count==2 && source.Choices.Single(c=>c.Name=="X.dds").Slot.Aliases.Contains("ArlecchinoHeadNormalMap") &&
            source.Choices.Single(c=>c.Name=="Y.dds").Slot.Aliases.Contains("ArlecchinoBodyNormalMap"),"Renamed texture mapped to the wrong material");
    }
}
