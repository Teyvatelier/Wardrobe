using System.Text.Json;
using SkinSwitchNative;

internal static class LanguageCheck {
    internal static void Run() {
        string folder=Directory.CreateTempSubdirectory("wardrobe-language-").FullName;
        string template=Path.Combine(folder,"en.json"), pack=Path.Combine(folder,"custom.json");
        void Check(bool ok){if(!ok)throw new InvalidDataException("Language pack regression");}
        void Write(object value)=>File.WriteAllText(pack,JsonSerializer.Serialize(value));
        const string menu="language.menu", line="wardrobeLibrary.AddedAlreadyInWardrobe";
        try {
            Locale.LoadSaved(folder);
            Locale.SaveEnglish(template);
            Check(File.ReadAllBytes(template).SequenceEqual(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"en.json"))));
            var source=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(template));
            Check(source.Count>500 && Locale.Text(menu)=="Language…");
            Locale.Install(template,folder);
            Locale.Install(Path.Combine(AppContext.BaseDirectory,"translations","uk.json"),folder);
            Check(Locale.Text(menu)=="Мова…");
            Write(new Dictionary<string,string>{{menu,"Моя мова"},{line,"{3} {2} {0} {1}"}});
            Locale.Install(pack,folder);
            File.Delete(pack);
            Locale.LoadSaved(folder);
            Check(Locale.Text(line,"A",2,3,"B")=="B 3 A 2" && Locale.Text("language.reset")=="Use English");
            using(var window=new WardrobeWindow(new WardrobeLibrary(folder),"",gameIsRunning:()=>false)) {
                var language=WardrobeCheck.Descendants(window).OfType<Button>().Single(b=>b.Text=="Моя мова");
                Check(language.ContextMenuStrip.Items.Cast<ToolStripItem>().Any(x=>x.Text=="Load translation…"));
            }
            foreach(string invalid in new[]{"[]","{}","{", "{\"language.menu\":1}",
                "{\"language.menu\":\"A\",\"language.menu\":\"B\"}", "{\"language.menu\":\"\\uD800\"}",
                JsonSerializer.Serialize(new Dictionary<string,string>{{line,"{{0}} {1} {2} {3}"}}),
                JsonSerializer.Serialize(new Dictionary<string,string>{{line,"{8}"}})}) {
                File.WriteAllText(pack,invalid);
                bool rejected=false;
                try{Locale.Install(pack,folder);}catch(Exception e) when(e is InvalidDataException or JsonException){rejected=true;}
                Check(rejected && Locale.Text(menu)=="Моя мова");
                Locale.LoadSaved(folder);Check(Locale.Text(menu)=="Моя мова");
            }
            using(var window=new WardrobeWindow(new WardrobeLibrary(folder),"",gameIsRunning:()=>false)) {
                var language=WardrobeCheck.Descendants(window).OfType<Button>().Single(b=>b.Text=="Моя мова");
                language.ContextMenuStrip.Items.Cast<ToolStripItem>().Single(x=>x.Text=="Use English").PerformClick();
                Check(window.LanguageChanged);
            }
            Locale.LoadSaved(folder);
            Check(Locale.Text(menu)=="Language…" && !File.Exists(Path.Combine(folder,"translation.json")));
            CheckReports(folder,pack);
            File.WriteAllText(Path.Combine(folder,"translation.json"),"{");
            Locale.LoadSaved(folder);Check(Locale.Text(menu)=="Language…");
            Console.WriteLine("English template, Ukrainian and partial translations, persistence, menu and recovery passed.");
        } finally { Directory.Delete(folder,true); }
    }
    static void CheckReports(string folder,string pack) {
        const string reason="wardrobeLibrary.ConditionalBindingNoAssociatedMaterialWasIdentifiedFor";
        const string scale="nativeGeometry.ModelScaleFromTheBindingFile";
        const string path="Квіти — весна/очки.dds";
        void Check(bool ok){if(!ok)throw new InvalidDataException("Import report localization regression");}
        Locale.LoadFile(Path.Combine(AppContext.BaseDirectory,"translations","uk.json"));
        var lines=new[]{Locale.Text("report.detail",path,Locale.Text(reason)),Locale.Text(scale,92.25m)};
        var old=new Skin("test","Одяг", "HuTao",false,[],lines);
        var fresh=old with {ReportMessages=lines.Select(ReportMessage.Capture).ToArray()};
        var reopened=JsonSerializer.Deserialize<Skin>(JsonSerializer.Serialize(fresh));
        Locale.UseEnglish(folder);
        string english=Locale.Text("report.detail",path,Locale.Text(reason));
        Check(old.ReportLines().First()==english && reopened.ReportLines().First()==english);
        Check(reopened.ReportLines().Last()==Locale.Text(scale,92.25m));
        File.WriteAllText(pack,JsonSerializer.Serialize(new Dictionary<string,string>{
            {"report.detail","{1} [{0}]"},{reason,"Custom reason"}
        }));
        Locale.Install(pack,folder);
        string custom="Custom reason ["+path+"]";
        Check(old.ReportLines().First()==custom && reopened.ReportLines().First()==custom);
        var customRecord=ReportMessage.Capture(Locale.Text("report.detail",path,Locale.Text(reason)));
        var customSaved=JsonSerializer.Deserialize<ReportMessage>(JsonSerializer.Serialize(customRecord));
        Locale.UseEnglish(folder);
        Check(customSaved.Render(Locale.Active)==english);
        Check((old with {ImportNotes=["Авторська примітка"]}).ReportLines().Single()=="Авторська примітка");
    }
}
