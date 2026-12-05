using System.Text;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

// Only explicit references join INIs. Sibling outfits with similar names or
// variables still have separate symbol tables and separate builder entries.
internal static class ManifestLinks {
    static readonly StringComparer Ci=StringComparer.OrdinalIgnoreCase;
    internal const string Variable=@"\$(?:\\[\w.-]+(?:\\[\w.-]+)*\\)?\w+";
    static readonly Regex Symbol=new(Variable);
    static readonly Regex Scope=new(@"^namespace\s*=\s*([\w.\\-]+)$",RegexOptions.IgnoreCase);
    static readonly Regex NamedSection=new(@"^((?:Resource|CommandList|CustomShader|Key)[\w.-]+)$",RegexOptions.IgnoreCase);
    static readonly Regex SectionToken=new(@"(?<![\w.$\\-])(?:Resource|CommandList|CustomShader|Key)(?:[\w.-]+|(?:\\[\w.-]+){2,})",RegexOptions.IgnoreCase);
    sealed class Document(ImportFile file){
        internal readonly ImportFile File=file;
        internal string Namespace;
        internal bool HideOnly=true,HasPosition;
        internal readonly HashSet<string> Variables=new(Ci),Declared=new(Ci),Sections=new(Ci),References=new(Ci),Guards=new(Ci),Hashes=new(Ci);
        internal readonly HashSet<Document> Neighbors=[];
        internal readonly Dictionary<string,string> LocalNames=new(Ci);
        internal readonly Dictionary<string,Document> Owners=new(Ci);
        internal readonly Dictionary<string,string> MissingControls=new(Ci);
    }

    internal static IEnumerable<(ImportFile Ini,bool Linked,Dictionary<string,string> Missing)> Resolve(ImportFile[] files,HashSet<string> notices){
        var docs=files.Select(f=>new Document(f)).ToArray();
        foreach(var doc in docs){
            string input=ModManifest.ReadIni(doc.File);
            if(docs.Length==1 && !input.Contains(@"$\") && !input.Contains("namespace",StringComparison.OrdinalIgnoreCase)){
                yield return(doc.File,false,null);yield break;
            }
            string section="";
            foreach(string raw in input.Split('\n')){
                var line=raw.Split(';',2)[0].Trim();
                if(line.Length==0)continue;
                if(line.StartsWith('[') && line.EndsWith(']')){
                    section=line[1..^1];
                    if(!section.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase))doc.HideOnly=false;
                    if(NamedSection.IsMatch(section))doc.Sections.Add(section);
                    continue;
                }
                if(!Regex.IsMatch(line,@"^(?:hash\s*=\s*[0-9a-f]{8}|handling\s*=\s*skip)$",RegexOptions.IgnoreCase))doc.HideOnly=false;
                if(section.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(line,@"^vb0\s*=\s*Resource",RegexOptions.IgnoreCase))doc.HasPosition=true;
                if(section.Length==0 && Scope.Match(line) is {Success:true} ns)doc.Namespace=ns.Groups[1].Value;
                if(section.StartsWith("TextureOverride",StringComparison.OrdinalIgnoreCase) &&
                    Regex.Match(line,@"^hash\s*=\s*([0-9a-f]{8})$",RegexOptions.IgnoreCase) is {Success:true} hash)doc.Hashes.Add(hash.Groups[1].Value);
                if(Ci.Equals(section,"Constants") && Regex.Match(line,@"^global\s+(?:persist\s+)?(\$\w+)\s*=",RegexOptions.IgnoreCase) is {Success:true} decl)
                    doc.Declared.Add(decl.Groups[1].Value);
                if(line.StartsWith("filename",StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(line,@"^data\s*=",RegexOptions.IgnoreCase))continue;
                foreach(Match token in SectionToken.Matches(line))
                    if(token.Value.Contains('\\'))doc.References.Add(token.Value);
                if(!line.Contains('$'))continue;
                bool guard=Regex.IsMatch(line,@"^(?:(?:if|else\s*if|elif)\s+|condition\s*=)",RegexOptions.IgnoreCase);
                foreach(Match symbol in Symbol.Matches(line)){
                    if(!symbol.Value.StartsWith(@"$\")){doc.Variables.Add(symbol.Value);continue;}
                    doc.References.Add(symbol.Value);
                    if(guard)doc.Guards.Add(symbol.Value);
                }
            }
        }
        var owners=docs.Where(d=>d.Namespace!=null).ToLookup(d=>d.Namespace,Ci);
        foreach(var doc in docs)foreach(string reference in doc.References){
            int split=reference.LastIndexOf('\\');
            int first=reference.IndexOf('\\');
            string scope=reference[(first+1)..split], local=reference[..first]+reference[(split+1)..];
            var matches=owners[scope].Where(d=>reference[0]=='$'?d.Declared.Contains(local):d.Sections.Contains(local)).ToArray();
            if(matches.Length>1){
                // Separate variant folders sometimes ship independent copies of
                // an entire namespace. Accept only a unique nearest subtree.
                var dirs=(Path.GetDirectoryName(doc.File.Name)??"").Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries);
                int Common(Document other)=>dirs.Zip((Path.GetDirectoryName(other.File.Name)??"").Split(Path.DirectorySeparatorChar))
                    .TakeWhile(p=>Ci.Equals(p.First,p.Second)).Count();
                matches=matches.GroupBy(Common).OrderByDescending(g=>g.Key).First().ToArray();
            }
            if(matches.Length!=1){
                if(doc.Guards.Contains(reference)){
                    string message=Locale.Text("manifestLinks.ThePackageDoesNotIdentifyAUniqueSource", doc.File.Name, reference);
                    notices.Add(message);
                    if(!owners.Contains(scope))doc.MissingControls[reference]=message;
                }
                continue;
            }
            doc.Owners[reference]=matches[0];
            doc.Neighbors.Add(matches[0]);matches[0].Neighbors.Add(doc);
        }
        foreach(var sidecar in docs.Where(d=>d.HideOnly && d.Hashes.Count>0)){
            string[] lines=ModManifest.ReadIni(sidecar.File).Split('\n').Select(l=>l.Split(';')[0].Trim()).Where(l=>l.Length>0).ToArray();
            if(lines.Count(l=>l.StartsWith('['))!=sidecar.Hashes.Count ||
                lines.Count(l=>Regex.IsMatch(l,@"^handling\s*=\s*skip$",RegexOptions.IgnoreCase))!=sidecar.Hashes.Count)continue;
            var ownersOfMesh=docs.Where(d=>d.HasPosition && !d.Hashes.Overlaps(sidecar.Hashes) &&
                (Path.GetDirectoryName(d.File.Name) is not {Length:>0} folder || sidecar.File.Name.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) &&
                CharacterCatalog.Current.Costumes.Any(c=>c.Components.Any(p=>d.Hashes.Contains(p.Position)) && sidecar.Hashes.All(h=>c.Components.Any(p=>Ci.Equals(p.Ib,h))))).ToArray();
            if(ownersOfMesh.Length!=1)continue;
            sidecar.Neighbors.Add(ownersOfMesh[0]);ownersOfMesh[0].Neighbors.Add(sidecar);
        }
        var visited=new HashSet<Document>();
        foreach(var doc in docs){
            if(!visited.Add(doc))continue;
            if(doc.Neighbors.Count==0){yield return(doc.File,false,doc.MissingControls);continue;}
            var group=new List<Document>{doc};
            for(int i=0;i<group.Count;i++)foreach(var other in group[i].Neighbors)if(visited.Add(other))group.Add(other);
            group=group.OrderBy(d=>d.File.Name.Count(c=>c==Path.DirectorySeparatorChar)).ThenBy(d=>d.File.Name,Ci).ToList();
            var costumes=group.Select(d=>CharacterCatalog.Current.Costumes.Where(c=>c.Components.Any(p=>d.Hashes.Contains(p.Position)))
                .Select(c=>c.Id).ToHashSet(Ci)).Where(set=>set.Count>0).ToArray();
            if(costumes.Length>1 && !costumes[0].Any(id=>costumes.All(set=>set.Contains(id)))){
                notices.Add(Locale.Text("manifestLinks.ASharedIniStateLinksDifferentBaseOutfits"));
            }else if(Combine(group) is {} combined){
                yield return(combined,true,group.SelectMany(d=>d.MissingControls).GroupBy(p=>p.Key,Ci).ToDictionary(g=>g.Key,g=>g.First().Value,Ci));continue;
            }else notices.Add(Locale.Text("manifestLinks.TheCombinedVariantDefinitionExceedsTheIniLimit"));
            foreach(var original in group)yield return(original.File,false,original.MissingControls);
        }
    }

    static ImportFile Combine(List<Document> group){
        var root=group[0].File;
        var folder=Path.GetDirectoryName(root.Name);
        var sectionOwners=group.SelectMany(d=>d.Sections).ToLookup(n=>n,Ci);
        var variableOwners=group.SelectMany(d=>d.Variables).ToLookup(n=>n,Ci);
        var taken=sectionOwners.Select(g=>g.Key).ToHashSet(Ci);
        for(int i=0;i<group.Count;i++){
            var doc=group[i];
            foreach(string name in doc.Variables){
                if(variableOwners[name].Count()==1)doc.LocalNames[name]=name;
                else{
                    string scope=doc.Namespace??("ini"+i);
                    string scoped=@"$\"+scope+@"\"+name[1..];
                    while(!taken.Add(scoped))scoped=scoped.Insert(2,"_");
                    doc.LocalNames[name]=scoped;
                }
            }
            foreach(string name in doc.Sections.Where(n=>sectionOwners[n].Count()>1)){
                int at=Regex.Match(name,@"^(Resource|CommandList|CustomShader|Key)",RegexOptions.IgnoreCase).Length;
                string scoped=name.Insert(at,"_"+i+"_");
                while(!taken.Add(scoped))scoped=scoped.Insert(at,"_");
                doc.LocalNames[name]=scoped;
            }
        }
        string Expand(Document doc,Match m){
            var name=m.Value;
            if(!doc.Owners.TryGetValue(name,out var owner))return doc.LocalNames.GetValueOrDefault(name,name);
            string local=name[..name.IndexOf('\\')]+name[(name.LastIndexOf('\\')+1)..];
            return owner.LocalNames.GetValueOrDefault(local,local);
        }
        var text=new StringBuilder();
        foreach(var doc in group){
            var sub=Path.GetRelativePath(string.IsNullOrEmpty(folder)?".":folder,Path.GetDirectoryName(doc.File.Name) is {Length:>0} f?f:".");
            foreach(string raw in ModManifest.ReadIni(doc.File).Split('\n')){
                var tokens=raw.Split(';',2);string command=tokens[0].Trim();
                if(Scope.IsMatch(command))continue;
                var pair=command.Split('=',2,StringSplitOptions.TrimEntries);
                if(pair is [var k,var v] && (Ci.Equals(k,"filename") || Ci.Equals(k,"cs") && v.EndsWith(".hlsl",StringComparison.OrdinalIgnoreCase)))
                    command=k+" = "+Path.Combine(sub,v.Trim('"'));
                else if(!Ci.Equals(pair[0],"data")){
                    command=SectionToken.Replace(command,m=>Expand(doc,m));
                    command=Symbol.Replace(command,m=>Expand(doc,m));
                }
                text.AppendLine(tokens.Length==2?command+" ;"+tokens[1]:command);
                string header=tokens[0].Trim();
                if(header.StartsWith("[Key",StringComparison.OrdinalIgnoreCase) &&
                    header.EndsWith(']') && !Ci.Equals(command,header))
                    text.AppendLine("; wardrobe.title = "+KeyText.SectionTitle(header[1..^1]));
                if(text.Length>4*1024*1024)return null;
            }
        }
        var bytes=Encoding.UTF8.GetBytes(text.ToString());
        return bytes.Length<=4*1024*1024?new(root.Name,()=>new MemoryStream(bytes,false)):null;
    }
}
