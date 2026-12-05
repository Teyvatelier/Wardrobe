using System.IO.Compression;
using SkinSwitchNative;

internal static class DrawCycleCheck {
    static void Check(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
    internal static void BlenderAuthorVariants(string directory){
        using var nested=new ImportSource(Path.Combine(directory,"nested.zip"));
        var looks=new ImportLooks(nested.Title,nested.Choices);
        var sleeve=looks.Current().Options.Single(o=>o.Caption=="Рукав");
        foreach(int value in new[]{0,1,0,1}){
            looks.Select(sleeve.Key,value);
            var view=looks.Current();
            Check(view.Error==null && view.Options.Any(o=>o.Caption=="Оздоба")==(value==1) &&
                view.Options.Any(o=>o.Caption=="Палітра")==(value==1),"Nested visibility");
            if(value==0)continue;
            var palette=view.Options.Single(o=>o.Caption=="Палітра");
            Check(view.Options[0].Caption=="Оздоба" && view.Options[0].Index==1,"Author order or initial look lost");
            looks.Select(palette.Key,0);
            Check(looks.Current().Options.All(o=>o.Caption!="Оздоба"),"Hidden child at intermediate level");
            looks.Select(palette.Key,1);
        }
        string archive=Path.Combine(directory,"layered.zip");
        using var source=new ImportSource(archive);
        using var zip=ZipFile.OpenRead(archive);
        var styles=new ImportLooks(source.Title,source.Choices);
        var controls=styles.Current().Options;
        var paint=controls.Single(o=>o.Caption=="Палітра");
        var flower=controls.Single(o=>o.Caption=="Оздоба");
        string[] expected=File.ReadAllLines(Path.Combine(directory,"layered-hashes.txt"));
        for(int p=0;p<2;p++)for(int f=0;f<2;f++){
            styles.Select(paint.Key,p);styles.Select(flower.Key,f);
            var view=styles.Current();
            var images=view.Items.Where(c=>c.Parts==null && c.Name.EndsWith(".png",StringComparison.OrdinalIgnoreCase)).ToArray();
            Check(view.Error==null && images.Length==2,"Missing streamed face or mesh-bound texture");
            foreach(var image in images){
                using var bytes=zip.GetEntry(image.Name.Replace('\\','/')).Open();
                Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))==expected[p*2+f],"Wrong layered atlas");
            }
        }
        Console.WriteLine("PASS Blender author defaults, nested selector visibility, and color layers");
    }
    internal static void AuthoredNames(string archive){
        using var original=new ImportSource(archive);
        void Verify(ImportSource source,string caption,string hair,string otherHair,string sleeves){
            var selector=new ImportLooks(source.Title,source.Choices);
            var option=selector.Current().Options.Single();
            string[] expected=[$"{hair}, {sleeves}",$"{hair}, $S=1",$"{otherHair}, {sleeves}",$"{otherHair}, $S=1"];
            Check(option.Caption==caption && option.Labels.SequenceEqual(expected),"Source labels differ: "+option.Caption+" | "+string.Join(" / ",option.Labels));
            using var editor=new ImportDialog(source);
            var combo=WardrobeCheck.Descendants(editor).OfType<ComboBox>().Single();
            Check(combo.AccessibleName==option.Caption && combo.Items.Cast<string>().SequenceEqual(expected),"Editor replaced an authored label");
            var saved=new LookRecipe(new(){[option.Key]=3},[]);
            var restored=saved.Resolve(selector);Check(restored.Options.Single().Index==3 && restored.Title.Contains(expected[3]),"Saved row lost its source label");
            Console.WriteLine(option.Caption+" | "+string.Join(" / ",option.Labels));
        }
        Verify(original,"SwapH + SwapS","hair","hair6","sleeves");
        var temp=Directory.CreateTempSubdirectory("wardrobe-source-names-");
        try{
            string copy=Path.Combine(temp.FullName,"source_Name-衣装.zip");
            using(var input=ZipFile.OpenRead(archive))
            using(var output=ZipFile.Open(copy,ZipArchiveMode.Create)){
                foreach(var file in input.Entries.Where(e=>e.Name.Length>0)){
                    using var src=file.Open();using var dest=output.CreateEntry(file.FullName,CompressionLevel.NoCompression).Open();
                    if(file.Name!="Lynette.ini"){src.CopyTo(dest);continue;}
                    using var reader=new StreamReader(src);using var writer=new StreamWriter(dest,System.Text.Encoding.Unicode);
                    writer.Write(reader.ReadToEnd().Replace("$H","$Hair_Alt").Replace("$Hair_Alt = 0,1","$Hair_Alt = 0,7").Replace("$Hair_Alt == 1","$Hair_Alt == 7")
                        .Replace("[KeySwapH]","[KeySwapH]\n; wardrobe.title = Зачіска\n; wardrobe.option.7 = Коса-Б\n; wardrobe.option.0 = ")
                        .Replace("; hair (","; 髪_A (").Replace("; sleeves (","; Rękaw_02 ("));
                }
            }
            using var renamed=new ImportSource(copy);Verify(renamed,"Зачіска + SwapS","髪_A","Коса-Б","Rękaw_02");
            var material=original.Choices.First(c=>c.Parts==null);
            var folders=new ImportLooks("Archive_Title",[material with {Name=@"Coat_A-衣装\one.dds"},material with {Name=@"Костюм-2_Б\two.dds"}]);
            Check(folders.Current().Options.Single().Labels.SequenceEqual(["Coat_A-衣装","Костюм-2_Б"]),"A folder name was reformatted");
            var shelf=new OutfitShelf(new(temp.FullName));string id=Guid.NewGuid().ToString("N");
            var card=new OutfitCard(id,"archive name","Lynette",null,null,".zip","archive_name",Guid.NewGuid().ToString("N"),"old",[]);
            string folder=Directory.CreateDirectory(Path.Combine(temp.FullName,"Outfits",id)).FullName,path=Path.Combine(folder,"outfit.json");
            Files.Save(path,card);Check(shelf.Read(id).Title=="archive_name","Legacy automatic title did not recover its spelling");
            Files.Save(path,card with {Title="Моя назва"});Check(shelf.Read(id).Title=="Моя назва","Personal title changed");
            Files.Save(path,card with {ExactTitle=true});Check(shelf.Read(id).Title==card.Title,"Explicit spelling changed");
        }finally{temp.Delete(true);}
    }
    internal static void BlenderExport(string archive){
        using var source=new ImportSource(archive);
        var selector=new ImportLooks(source.Title,source.Choices);
        var initial=selector.Current();
        Check(initial.Options.Select(o=>o.Caption).SequenceEqual(["Рукав","Спідниця","Палітра"]), "Blender controls merged or lost");
        Check(initial.Options.SelectMany(o=>o.Labels).SequenceEqual(["Короткий","Довгий","Зі спідницею","Без спідниці","Зразок автора","Ігровий колір"]), "Blender labels changed");
        var states=selector.All().Select(look=>{
            Check(look.Error==null,look.Error);
            var mesh=look.Items.Single(c=>c.Parts!=null).Parts.Single();
            var indices=mesh.Indices.Select(ib=>ib.File.Bytes(16*1024*1024)).ToArray();
            var image=look.Items.Single(c=>c.Parts==null);
            using var stream=image.Open();
            string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            return (Values:look.Options.Select(o=>o.Index).ToArray(),Indices:indices,Texture:hash);
        }).ToArray();
        Check(states.Length==8,"Incomplete Blender selection matrix");
        var baseline=states.Single(x=>x.Values.SequenceEqual(new[]{0,0,0}));
        foreach(var state in states){
            for(int group=0;group<2;group++){
                Check(state.Indices[group].Length==baseline.Indices[group].Length && state.Indices[group].Length>0,"Missing sleeve geometry");
                Check(state.Indices[group].SequenceEqual(baseline.Indices[group])==(state.Values[0]==0),"Another control changed the sleeve indices");
            }
            Check(state.Values[1]==0?state.Indices[2].SequenceEqual(baseline.Indices[2]) && state.Indices[2].Length>0:state.Indices[2].Length==0,"Wrong skirt draw");
            Check((state.Texture==baseline.Texture)==(state.Values[2]==0),"Wrong texture for palette");
        }
        Console.WriteLine("PASS independent Blender geometry and texture controls across eight authored looks");
    }

    internal static void BlenderMasks(string switched,string inherited,string guarded){
        foreach(var archive in new[]{switched,inherited,guarded}){
            using var source=new ImportSource(archive);
            var selector=new ImportLooks(source.Title,source.Choices);
            var options=selector.Current().Options;
            Check(options.Select(o=>o.Caption).SequenceEqual(["Рукав","Спідниця","Палітра","Тканина","Маска голови"]),"Opacity axis missing");
            int tested=0;
            var indices=new Dictionary<(int,int),string[]>();
            var colors=new Dictionary<int,string[]>();
            foreach(var look in selector.All()){
                Check(look.Error==null,look.Error);
                var values=options.Select(a=>look.Options.FirstOrDefault(o=>o.Key==a.Key)?.Index??0).ToArray();
                var mesh=look.Items.Single(c=>c.Parts!=null).Parts.Single();
                var masks=mesh.Masks??[];
                Check(masks.Any(m=>m.Group==0)==(values[4]==1),"Head mask followed another control");
                var body=masks.SingleOrDefault(m=>m.Group==1);
                Check((body!=null)==(archive!=switched || values[3]==1),"Body mask followed another control");
                if(body!=null){
                    using var input=body.File.Open();
                    var mask=SurfaceMasks.Decode(input,default);
                    int first=(mask.Pixels[0]>>16)&255;
                    bool sheer=values[3]==1 && (archive!=guarded || values[0]==0);
                    Check(first==(sheer?128:64),"Incorrect shared or selected mask");
                }
                var bytes=mesh.Indices.Select(ib=>Files.Hash(ib.File.Bytes(16*1024*1024))).ToArray();
                var geometry=(values[0],values[1]);
                indices.TryAdd(geometry,bytes);
                Check(indices[geometry].SequenceEqual(bytes),"Material switch changed index buffers");
                var textures=look.Items.Where(i=>i.Parts==null).Select(i=>i.Name).Order().ToArray();
                colors.TryAdd(values[2],textures);
                Check(colors[values[2]].SequenceEqual(textures),"Opacity changed color maps");
                tested++;
            }
            Check((tested==32 || archive==guarded && tested==24) && !colors[0].SequenceEqual(colors[1]),"Missing wardrobe combinations");
        }
        Console.WriteLine("PASS independent geometry, color and opacity selections including shared masks and a garment guard");
    }

    internal static void BlenderOrder(string original,string archive){
        using var before=new ImportSource(original);
        using var after=new ImportSource(archive);
        var baseline=new ImportLooks(before.Title,before.Choices);
        var updated=new ImportLooks(after.Title,after.Choices);
        var order=new[]{"Тканина","Рукав","Спідниця","Палітра","Маска голови"};
        Check(updated.Current().Options.Select(o=>o.Caption).SequenceEqual(order),"Wrong author order");
        using var dialog=new ImportDialog(after);
        var boxes=WardrobeCheck.Descendants(dialog).OfType<ComboBox>().Where(b=>b.Tag is string).OrderBy(b=>b.TabIndex);
        Check(boxes.Select(b=>b.AccessibleName).SequenceEqual(order),"Import dialog or keyboard focus reordered the controls");
        updated.Select(updated.Current().Options.Single(o=>o.Caption=="Рукав").Key,1);
        if(archive.EndsWith(" conditional.zip",StringComparison.Ordinal))
            Check(updated.Current().Options.All(o=>o.Caption!="Тканина"),"Hidden fabric row is still visible");
        static string State(LookSelection look)=>string.Join(",",look.Options.OrderBy(o=>o.Key).Select(o=>o.Key+"="+o.Index));
        var unique=new HashSet<string>();
        foreach(var old in baseline.All()){
            var look=LookRecipe.From(old,old.Items).Resolve(updated);
            Check(look.Error==null && State(look)==State(old),"Recipe restored another control");
            Check(look.Options.Select(o=>o.Caption).SequenceEqual(order.Where(c=>old.Options.Any(o=>o.Caption==c))),"Conditional row appeared in the wrong position");
            var a=old.Items.SelectMany(c=>c.Parts??[]).Single();
            var b=look.Items.SelectMany(c=>c.Parts??[]).Single();
            Check(a.Indices.Zip(b.Indices).All(pair=>pair.First.File.Bytes(16*1024*1024).SequenceEqual(pair.Second.File.Bytes(16*1024*1024))),"Reordering changed a draw");
            Check((a.Masks??[]).Select(m=>m.File?.Name).SequenceEqual((b.Masks??[]).Select(m=>m.File?.Name)),"Reordering changed a mask");
            unique.Add(State(old));
        }
        var all=updated.All().Select(State).ToArray();
        Check(all.Length==unique.Count && unique.SetEquals(all),"Conditional enumeration lost or duplicated looks");
        Console.WriteLine($"PASS author order, actual dialog rows, saved recipes and all {all.Length} looks");
    }

    internal static void BlenderCompound(string archive){
        using var source=new ImportSource(archive);
        var selector=new ImportLooks(source.Title,source.Choices);
        int[] sizes=[4,4,2,2,2,2,4,4,2];
        var options=selector.Current().Options;
        Check(options.Select(o=>o.Caption).SequenceEqual(sizes.Select((_,i)=>"Axis "+i)),"Compound menu names or order");
        Check(options.SelectMany(o=>o.Labels).SequenceEqual(sizes.SelectMany(n=>Enumerable.Range(0,n).Select(i=>i.ToString()))),"Collection aliases changed");
        int total=0;
        foreach(var look in selector.All()){
            Check(look.Error==null && look.Options.Count==sizes.Length,look.Error??"Missing independent controls");
            var state=look.Options.Select(o=>o.Index).ToArray();
            var mesh=look.Items.Single(c=>c.Parts!=null).Parts.Single();
            int Count(int slot)=>mesh.Indices[slot].File.Bytes(1024).Length/mesh.Indices[slot].Width;
            Check(Count(0)==3*(1+state.Count(i=>i>0)),"Wrong markers");
            bool enabled=state[0]==1 && state[1] is 1 or 3 && state[2]==0;
            Check(Count(2)==(enabled?6:3),"Compound visibility differs for "+string.Join(",",state));
            total++;
        }
        Check(total==8192,"Missing look combinations");
        Console.WriteLine("PASS all 8192 dynamic selections, compound ranges and collection aliases");
    }

    internal static void WardrobeLabels(string archive){
        using var input=new ImportSource(archive);
        var looks=new ImportLooks(input.Title,input.Choices);
        using var dialog=new ImportDialog(input);
        ComboBox Menu(string caption)=>WardrobeCheck.Descendants(dialog).OfType<ComboBox>().Single(c=>c.AccessibleName==caption);
        Check(Menu("Низ костюма").Items.Cast<string>().SequenceEqual(["Сукня","Шорти"]) &&
            Menu("Стиль образу").Items.Cast<string>().SequenceEqual(["Срібна хвиля","Золота арія"]),"Incorrect Furina menu text");
        var keys=looks.Current().Options.Select(o=>o.Key).ToArray();
        Check(keys[0].EndsWith("|Key Сукня") && keys[1].EndsWith("|Key Стиль образу"),"Renaming a control changed its saved key");
        var recipes=new List<LookRecipe>();
        foreach(int cut in new[]{0,1})foreach(int style in new[]{0,1}){
            Menu("Низ костюма").SelectedIndex=cut;Menu("Стиль образу").SelectedIndex=style;
            var legacy=new LookRecipe(new(){[keys[0]]=cut,[keys[1]]=style},[]);
            Check(dialog.Recipe.Same(legacy) && legacy.Resolve(looks).Options.Select(o=>o.Index).SequenceEqual([cut,style]),
                "Saved choices no longer match the editor");
            recipes.Add(dialog.Recipe);
        }
        Check(recipes.Count==4 && !looks.All().Any(l=>l.Title.Contains('$') || l.Title.Contains("Key")),"Technical text leaked into look titles");
        Console.WriteLine("Passed both Furina dropdowns, four looks, and their original recipe keys.");
    }
    internal static void Run(string stock,string zip) {
        var root=Directory.CreateTempSubdirectory("wardrobe-draw-cycles-").FullName;
        try {
            using var source=new ImportSource(zip);
            var selector=new ImportLooks(source.Title,source.Choices);
            var original=selector.Current();
            var model=original.Items.Single(c=>c.Parts!=null);
            Check(original.Character=="HuTao" && original.Options.Count==3 && source.UnsupportedDrawCharacters.Count==0,"Model and linked controls were not recognized");
            byte[][] ReadIndices(LookSelection look)=>look.Items.Single(c=>c.Parts!=null).Parts.Single().Indices
                .Select(p=>p.File.Bytes(16*1024*1024)).ToArray();
            using var archive=ZipFile.OpenRead(zip);
            byte[] Original(string filename){using var stream=archive.Entries.Single(e=>e.Name==filename).Open();using var output=new MemoryStream();stream.CopyTo(output);return output.ToArray();}
            var head=Original("HuTaoHead.ib");var body=Original("HuTaoBody.ib");
            var initial=ReadIndices(original);
            Check(initial[0].SequenceEqual(head[..(5088*4)].Concat(head[(9783*4)..])) && initial[1].SequenceEqual(body),"Default bun or body ranges wrong");
            int Off(LookOption option){
                var axis=model.Parts.Single().Menu.Axes.Single(a=>a.Caption==option.Caption);
                return Array.FindIndex(axis.Rows,r=>r.All(value=>value==0));
            }
            var jacket=original.Options.Single(o=>o.Caption=="Jacket");
            selector.Select(jacket.Key,Off(jacket));
            var relaxed=selector.Current();
            var off=ReadIndices(relaxed);
            Check(off[0].SequenceEqual(head) && off[1].SequenceEqual(body[..(154392*4)].Concat(body[(212103*4)..])),"Coupled jacket change corrupted geometry");
            var shoe=relaxed.Options.Single(o=>o.Caption=="Footwear");
            selector.Select(shoe.Key,Off(shoe));
            var bare=ReadIndices(selector.Current());
            Check(bare[1].SequenceEqual(body[..(154392*4)].Concat(body[(212103*4)..(220269*4)])),"Footwear cycle or conditional socks wrong");
            var looks=selector.All().ToList();
            Check(looks.Count==245 && looks.Select(l=>l.Title).Distinct().Count()==245,"Duplicate or missing choices");
            CheckChangedManifest(archive,head);
            using(var dialog=new ImportDialog(source)){
                var menus=WardrobeCheck.Descendants(dialog).OfType<ComboBox>().ToArray();
                Check(menus.Length==3 && dialog.Chosen.Any(c=>c.Parts!=null),"Import dialog did not select the model");
                menus.Single(b=>b.AccessibleName=="Jacket").SelectedIndex=Off(jacket);
                Check(dialog.Chosen.Single(c=>c.Parts!=null).Parts.Single().Indices[0].File.Bytes(200000).SequenceEqual(head),"Dialog did not switch geometry");
            }
            var lib=new WardrobeLibrary(Path.Combine(root,"Library"));
            string game=Path.Combine(root,"Game"),data=Path.Combine(game,"GenshinImpact_Data");
            Directory.CreateDirectory(game);File.WriteAllBytes(Path.Combine(game,"GenshinImpact.exe"),[]);
            File.Copy(Path.Combine(stock,"config.ini"),Path.Combine(game,"config.ini"));
            var profile=Profile.Current;
            var paths=original.Items.Select(c=>c.Slot.File).Concat(original.Items.Where(c=>c.Slot.Binding!=null).Select(c=>profile.Template(c.Slot.Binding.Template).File))
                .Concat(profile.Files.Keys.Where(k=>k.EndsWith(Profile.Index))).Distinct();
            foreach(string rel in paths){
                string backup=Path.Combine(stock,".skinswitch-native","original",rel),dst=Path.Combine(data,rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(File.Exists(backup)?backup:Path.Combine(stock,"GenshinImpact_Data",rel),dst);File.SetAttributes(dst,FileAttributes.Normal);
            }
            var inst=new Installation(game,lib,()=>false);
            var pictures=new HashSet<string>();
            foreach(var look in new[]{original,relaxed}){
                var saved=lib.Import(game,look.Title,look.Items,false).skin;
                WardrobeCheck.VerifyModel(lib,saved,look.Items.Single(c=>c.Parts!=null));
                var scene=PreviewScene.Load(lib,saved,game,default);
                Check(scene.Parts.Any(p=>p.Name=="Body" && p.Texture!=null),"Missing preview");
                using var picture=OutfitRenderer.Render(scene,320,360,0,false,default);
                using var png=new MemoryStream();picture.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                Check(png.Length>5000 && pictures.Add(Files.Hash(png.ToArray())),"Missing or identical outfit images");
                inst.Apply("enable",saved.Id);WardrobeCheck.VerifyInstance(game,lib,saved);inst.Apply("disable",saved.Id);
            }
            foreach(var rel in paths)Check(Files.Hash(Path.Combine(data,rel))==profile.Files[rel],"Restore failed");
            Console.WriteLine($"PASS {model.Parts[0].Positions.Bytes(65536*40).Length/40} vertices, {initial[0].Length/4}+{initial[1].Length/4} default indices, {looks.Count} settings. Two models verified, rendered, enabled and restored.");
        }finally{Directory.Delete(root,true);}
    }
    static void CheckChangedManifest(ZipArchive archive,byte[] fullHead) {
        var files=archive.Entries.Where(e=>e.Name.Length>0).Select(e=>new ImportFile(e.Name,e.Open)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
        var ini=files["HuTao.ini"].Single();
        using var reader=new StreamReader(ini.Open());
        string text=reader.ReadToEnd().Replace("$Jacket_up","$Raised").Replace("$Buns","$Knot").Replace("KeyJacket","KeyOuterLayer")
            .Replace("global persist $Raised = 1","global persist $Raised = 0");
        List<PartFiles> Bind(string content,string companion=""){
            var writes=ModManifest.VariableWrites(companion).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var manifest=new ModManifest(new("renamed.ini",()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content))),files,writes.Contains);
            var parts=new List<PartFiles>();
            manifest.Bind(manifest.Detect().Single(),(_,_)=>{},(_,p)=>parts.Add(p),_=>{},(_,_)=>{});
            return parts;
        }
        var changed=Bind(text).Single();
        var annotated=Bind(text.Replace("[KeyOuterLayer]","[KeyOuterLayer]\n; wardrobe.title = Пальто\n; wardrobe.option.0,0,0,0 = Без пальта")).Single();
        var coat=annotated.Menu.Axes.Single(a=>a.Caption=="Пальто");
        Check(coat.Labels[Array.FindIndex(coat.Rows,row=>row.All(n=>n==0))]=="Без пальта" &&
            coat.Key==changed.Menu.Axes.Single(a=>a.Caption=="OuterLayer").Key,"Coupled label did not follow the state tuple: "+string.Join(", ",coat.Variables)+" | "+string.Join(" / ",coat.Labels));
        Check(changed.Menu.Axes.Any(a=>a.Caption=="OuterLayer") && changed.Indices[0].File.Bytes(200000).SequenceEqual(fullHead),"Renamed cycle or new default ignored");
        const string section="[TextureOverrideHuTaoHead]",extra="drawindexed = 3, 0, 0",flag="$UnusedLayer";
        string Guarded(string block)=>text.Replace(section,section+"\n"+block+"\n");
        string optional=Guarded("if "+flag+" == 7\n; optional trim\n"+extra+"\nendif");
        var kept=Bind(optional).Single();
        Check(kept.Menu.Axes.Select(a=>a.Key).SequenceEqual(changed.Menu.Axes.Select(a=>a.Key)) &&
            kept.Indices[0].File.Bytes(200000).SequenceEqual(fullHead),"Unbound optional trim changed the authored geometry or switches");
        var declared=Bind(optional+"\n[Constants]\nglobal persist "+flag+" = 7").Single();
        Check(declared.Indices[0].File.Bytes(200000).SequenceEqual(fullHead[..12].Concat(fullHead)),"Declared trim was incorrectly removed");
        Check(Bind(optional,"[Present]\npost $\\other\\unusedlayer = time").Count==0 &&
            Bind(optional+"\n[Constants]\nglobal "+flag+" = time").Count==0,"A written or dynamic option was mistaken for an unconfigured detail");
        foreach(var condition in new[]{"if "+flag+" == 0\n"+extra,"if "+flag+" != 7\n"+extra,
            "if "+flag+" == 7\n"+extra+"\nelse\n"+extra,"if "+flag+" == 7\nps-t3 = ResourceOther\n"+extra})
            Check(Bind(Guarded(condition+"\nendif")).Count==0,"An unresolved alternative or resource binding was silently removed");
        Check(Bind(text.Replace("[Present]","[Present]\npost $Raised = time")).Count==0,"Runtime-controlled shape was exposed as a static switch");
        Check(Bind(text.Replace("$Knot == 1 && $Raised != 1","$Knot + $Raised == 1")).Count==0,"Unsupported expression flattened the index buffer");
    }
}
