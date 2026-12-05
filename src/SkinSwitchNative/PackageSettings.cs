using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

// Saved 3DMigoto settings refer to the owning INI using a path under Mods.
// Apply only numeric values for persistent variables declared by that exact file.
internal static class PackageSettings {
    static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
    static readonly Regex Assignment=new(@"^\$\\mods\\(?<ini>[^:=]+?\.ini)\\(?<var>\w+)\s*=\s*(?<n>-?\d+)$",RegexOptions.IgnoreCase);
    static readonly Regex Declaration=new(@"^(?<prefix>\s*global\s+persist\s+\$(?<var>\w+)\s*=\s*)-?\d+(?<tail>\s*(?:;.*)?)$",RegexOptions.IgnoreCase);
    internal static bool IsSettings(string path){
        string file=Path.GetFileName(path);
        return Ci.Equals(file,"d3dx_user.ini") || Ci.Equals(file,"d3dx_user.txt") || file.EndsWith("_d3dx_user.txt",StringComparison.OrdinalIgnoreCase);
    }

    internal static ImportFile[] Apply(ImportFile[] manifests,List<ImportFile> settings,string package,HashSet<string> notices){
        if(settings.Count==0)return manifests;
        var values=new Dictionary<string,Dictionary<string,HashSet<int>>>(Ci);
        foreach(var file in settings)foreach(string line in ModManifest.ReadIni(file).Split('\n')){
            var match=Assignment.Match(line.Split(';',2)[0].Trim());
            if(!match.Success || !int.TryParse(match.Groups["n"].Value,out int number))continue;
            string path=match.Groups["ini"].Value;
            var targets=manifests.Where(m=>Ci.Equals(m.Name,path) || Ci.Equals(Path.Combine(package,m.Name),path) ||
                m.Name.EndsWith(Path.DirectorySeparatorChar+path,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(targets.Length!=1)continue;
            if(!values.TryGetValue(targets[0].Name,out var variables))values[targets[0].Name]=variables=new(Ci);
            string variable=match.Groups["var"].Value;
            if(!variables.TryGetValue(variable,out var alternatives))variables[variable]=alternatives=[];
            alternatives.Add(number);
        }
        return manifests.Select(ini=>{
            if(!values.TryGetValue(ini.Name,out var variables))return ini;
            bool constants=false,applied=false,conflict=false;
            var lines=ModManifest.ReadIni(ini).Split('\n');
            for(int i=0;i<lines.Length;i++){
                string clean=lines[i].Split(';',2)[0].Trim();
                if(clean.StartsWith('[') && clean.EndsWith(']'))constants=Ci.Equals(clean,"[Constants]");
                if(!constants)continue;
                var match=Declaration.Match(lines[i]);
                if(!match.Success || !variables.TryGetValue(match.Groups["var"].Value,out var options))continue;
                if(options.Count!=1){conflict=true;continue;}
                lines[i]=match.Groups["prefix"].Value+options.Single().ToString(CultureInfo.InvariantCulture)+match.Groups["tail"].Value;
                applied=true;
            }
            if(conflict)notices.Add(Locale.Text("packageSettings.TheSettingsFilesSpecifyConflictingValuesForThe", ini.Name));
            if(!applied)return ini;
            notices.Add(Locale.Text("packageSettings.TheInitialLookComesFromTheSavedSettings", ini.Name));
            var bytes=Encoding.UTF8.GetBytes(string.Join("\n",lines));
            return ini with {Open=()=>new MemoryStream(bytes,false)};
        }).ToArray();
    }
}
