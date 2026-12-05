using System.IO.Compression;
using System.Text.RegularExpressions;
using SkinSwitchNative;

internal static class PresetCheck {
    static void Check(bool value,string message){if(!value)throw new InvalidDataException(message);}
    internal static void Run(string downloads) {
        var root=Directory.CreateTempSubdirectory("wardrobe-presets-").FullName;
        try {
            string pack=Path.Combine(downloads,"hu_tao_adventure_spirit_nsfw_v1_00.zip");
            using var original=new ImportSource(pack);
            var selector=new ImportLooks(original.Title,original.Choices);
            var menu=selector.Current().Options.Single();
            Check(menu.Labels.Length==10 && menu.Index==0 && original.IncompletePresetCharacters.Count==0,"Incorrect author cycle");
            var expected=new List<Dictionary<string,string>>();
            for(int i=0;i<10;i++) {
                selector.Select(menu.Key,i);var look=selector.Current();
                var mesh=look.Items.Single(c=>c.Parts!=null).Parts.Single();
                Check(look.Items.Count==6 && look.Items.All(c=>c.Preset?.Order==i) && menu.Labels[i]==Path.GetDirectoryName(mesh.Positions.Name),"Incoherent preset "+i);
                Check(look.Items.Single(c=>c.Name.EndsWith("FaceHeadDiffuse.dds")).Variant=="1.Normal","Shared face lost");
                if(i==9)Check(look.Items.Single(c=>c.Name.EndsWith("BodyDiffuse.dds")).Variant.StartsWith("9."),"Last outfit uses another folder's body texture");
                expected.Add(FilesIn(look.Items));
            }
            string changed=Path.Combine(root,"anonymous.zip");
            var names=Rewrite(pack,changed,(ini,s)=>s.Replace("0,1,2,3,4,5,6,7,8,9","9,2,0").Replace("persist $swapvar = 0","persist $swapvar = 2")
                .Replace("$swapvar","$configuration"),removeDisabled:true);
            using var renamed=new ImportSource(changed);
            var rebuilt=new ImportLooks(renamed.Title,renamed.Choices);
            var option=rebuilt.Current().Options.Single();
            Check(option.Labels.Length==3 && option.Index==1 && renamed.IncompletePresetCharacters.Count==0,"Renamed INI did not control order, default and count");
            int[] order=[9,2,0];
            for(int i=0;i<3;i++) {
                rebuilt.Select(option.Key,i);var look=rebuilt.Current();var actual=FilesIn(look.Items);
                Check(actual.Count==expected[order[i]].Count && actual.All(p=>names[expected[order[i]][p.Key]]==p.Value),"File assignments changed after rename");
                Check(option.Labels[i]==Path.GetDirectoryName(actual["positions"]),"Label did not follow the renamed folder");
            }
            string broken=Path.Combine(root,"partial.zip");File.Copy(changed,broken);
            using(var archive=ZipFile.Open(broken,ZipArchiveMode.Update)) {
                archive.GetEntry(names[expected[2]["positions"]].Replace('\\','/')).Delete();
                using var decoy=archive.CreateEntry("unused/HuTaoBodyDiffuse.dds").Open();decoy.WriteByte(1);
            }
            using(var input=new ImportSource(broken)) {
                var remaining=new ImportLooks(input.Title,input.Choices);var options=remaining.Current().Options.Single();
                Check(input.IncompletePresetCharacters.Contains("HuTao") && options.Labels.SequenceEqual(new[]{option.Labels[0],option.Labels[2]}),"Missing state came back through filename inference");
                for(int i=0;i<2;i++){
                    remaining.Select(options.Key,i);
                    Check(remaining.Current().Items.All(c=>c.Preset!=null),"Guessed DDS replaced an author's binding");
                }
            }
            string arle=Path.Combine(downloads,"arlecchibi_by_parrley.zip");
            foreach(bool features in new[]{true,false}) {
                string path=Path.Combine(root,Guid.NewGuid()+".zip");
                Rewrite(arle,path,(ini,s)=>features?s:Regex.Replace(s,@"(?im)^\s*run\s*=\s*(?:CommandListComputeShapeKeys|CommandList\\global\\offset\\Offset)\s*$","")
                    .Replace("handling=skip","handling=original"),false);
                using var source=new ImportSource(path);using var dialog=new ImportDialog(source);
                var part=dialog.Chosen.Single(c=>c.Parts!=null).Parts.Single();
                Check(part.Positions.InitialPosition && part.Positions.UpdatedDuringPlay==features && part.UsesVerticalOffset==features && (part.Hides?.Length==3)==features,
                    "Arbitrary archive name affected feature detection");
                string summary=string.Join(" ",WardrobeCheck.Descendants(dialog).OfType<Label>().Select(c=>c.Text));
                Check(summary.Contains("початкову форму")==features && summary.Contains("висотою над землею")==features &&
                    summary.Contains("автор скіна приховав")==features,"Notice did not follow the changed INI");
            }
            Console.WriteLine("PASS all 10 authored presets and cross-folder resources; anonymous archive with 3 reordered states and changed default; renamed geometry and feature-driven notices.");
        } finally {Directory.Delete(root,true);}
    }
    static Dictionary<string,string> FilesIn(List<Choice> items) {
        var r=items.Where(c=>c.Parts==null).ToDictionary(c=>c.Slot.Name,c=>c.Name);
        var part=items.Single(c=>c.Parts!=null).Parts.Single();
        r.Add("positions",part.Positions.Name);r.Add("weights",part.Weights.Name);r.Add("uvs",part.Uvs.Name);
        for(int i=0;i<part.Indices.Length;i++)r.Add("indices"+i,part.Indices[i].File.Name);
        return r;
    }
    // Preserve author references while changing every resource filename, folder, and
    // local command/resource identifier. Remove comments, including merger filename hints.
    static Dictionary<string,string> Rewrite(string source,string dst,Func<string,string,string> edit,bool removeDisabled) {
        using var z=ZipFile.OpenRead(source);using var output=ZipFile.Open(dst,ZipArchiveMode.Create);
        var names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var folders=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string Folder(string dir){
            if(string.IsNullOrEmpty(dir))return "";
            if(!folders.TryGetValue(dir,out var name))folders[dir]=name="section"+(100-folders.Count);
            return name;
        }
        foreach(var file in z.Entries.Where(e=>e.Name.Length>0 && Path.GetExtension(e.Name).ToLowerInvariant() is ".buf" or ".dds" or ".ib" or ".vb")){
            string old=file.FullName.Replace('/','\\');string name=Path.Combine(Folder(Path.GetDirectoryName(old)),"data"+names.Count+Path.GetExtension(old));
            names.Add(old,name);using var src=file.Open();using var stream=output.CreateEntry(name.Replace('\\','/'),CompressionLevel.NoCompression).Open();src.CopyTo(stream);
        }
        int count=0;
        foreach(var ini in z.Entries.Where(e=>e.Name.EndsWith(".ini",StringComparison.OrdinalIgnoreCase) && !(removeDisabled && e.Name.StartsWith("DISABLED",StringComparison.OrdinalIgnoreCase)))) {
            string dir=Path.GetDirectoryName(ini.FullName.Replace('/','\\'))??"";
            using var reader=new StreamReader(ini.Open());string s=edit(ini.Name,reader.ReadToEnd());
            s=Regex.Replace(s,@";[^\r\n]*","");
            s=Regex.Replace(s,@"(?im)^(\s*filename\s*=\s*)([^\r\n]+)",m=>{
                string relative=m.Groups[2].Value.Trim().Replace('/','\\');
                if(relative.StartsWith(@".\"))relative=relative[2..];
                string from=Folder(dir),to=names[Path.Combine(dir,relative)];
                return m.Groups[1].Value+(from==""?to:Path.GetRelativePath(from,to));
            });
            var symbols=Regex.Matches(s,@"(?im)^\[(Resource[\w.]+|CommandList[\w.]+)\]").Select(m=>m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).Select((n,i)=>(n,newName:(n.StartsWith("Resource")?"Resource":"CommandList")+"ID"+i))
                .ToDictionary(x=>x.n,x=>x.newName,StringComparer.OrdinalIgnoreCase);
            s=Regex.Replace(s,@"(?i)\b(?:Resource|CommandList)[\w.]+",m=>symbols.GetValueOrDefault(m.Value,m.Value));
            using var w=new StreamWriter(output.CreateEntry(Path.Combine(Folder(dir),"config"+count++ +".ini").Replace('\\','/')).Open());w.Write(s);
        }
        return names;
    }
}
