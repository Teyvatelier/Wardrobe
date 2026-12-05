using System.IO.Compression;
using System.Text.RegularExpressions;
using SkinSwitchNative;

internal static class KeyedOutfitCheck {
    // Independent oracle for the 128-state Jean fixture. Compare the actual model
    // and material inputs from the builder with the author's bindings in every row.
    internal static void Run(string game,string path){
        using var archive=ZipFile.OpenRead(path);
        var ini=archive.Entries.Single(e=>e.Name.Equals("merged.ini",StringComparison.OrdinalIgnoreCase));
        using var reader=new StreamReader(ini.Open());
        var sections=Regex.Matches(reader.ReadToEnd(),@"(?im)^\[([^\]\r\n]+)\]\s*\r?\n([^\[]*)")
            .ToDictionary(m=>m.Groups[1].Value,m=>m.Groups[2].Value,StringComparer.OrdinalIgnoreCase);
        var bindings=new Dictionary<(int Row,string List,string Register),string>();
        foreach(string list in new[]{"Position","Blend","Texcoord","Head","Body"}){
            int row=-1;
            foreach(string raw in sections["CommandListJean"+list].Split('\n')){
                string line=raw.Trim();
                var guard=Regex.Match(line,@"^(?:else )?if \$swapvar == (\d+)$");
                if(guard.Success){row=int.Parse(guard.Groups[1].Value);continue;}
                var binding=Regex.Match(line,@"^(\S+)\s*=\s*(Resource\S+)$");
                if(!binding.Success)continue;
                var filename=Regex.Match(sections[binding.Groups[2].Value],@"(?im)^filename\s*=\s*(\S+)").Groups[1].Value;
                bindings.Add((row,list,binding.Groups[1].Value),Path.GetFullPath(Path.Combine(@"X:\",Path.GetDirectoryName(ini.FullName),filename)));
            }
        }
        using var source=new ImportSource(path,gameRoot:game);
        var outfits=source.Ambiguous.ToArray();
        if(!outfits.Order().SequenceEqual(new[]{"Jean","JeanCN"}))throw new IOException("Missing outfit target.");
        foreach(string outfit in outfits){
            source.Resolve(outfit);
            var looks=new ImportLooks(source.Title,source.Choices);
            var rows=new HashSet<int>();
            int Verify(LookSelection look){
                if(look.Error!=null)throw new IOException(look.Error);
                var plan=source.Choices.Select(c=>c.Plan).OfType<StaticLookPlan>().First();
                var controls=look.Options.ToDictionary(o=>o.Caption,o=>(Axis:plan.Axes.Single(a=>o.Key.EndsWith("|"+a.Key,StringComparison.OrdinalIgnoreCase)),o.Index));
                if(controls.Count!=6)throw new IOException("Wrong set of manual controls.");
                int Value(string caption,string variable){
                    var (axis,index)=controls[caption];
                    if(axis.Variables.Single()!="$"+variable)throw new IOException("Detail belongs to a different mode: "+caption);
                    return axis.Rows[index].Single();
                }
                bool bikini=Value("Bikini","bikinivar")==1;
                int row=(bikini?96:8) + 8*Value("Chest",bikini?"bikinitop":"topvar") +
                    (bikini?16:32)*Value("Bottom",bikini?"bikinibottom":"bottomvar") + Value("Cape",bikini?"bikinicape":"capevar") +
                    2*Value("Hands",bikini?"bikinibelt":"handsvar") + 4*Value("Feet",bikini?"bikiniarmor":"feetvar");
                void Expect(string list,string register,string actual){
                    if(!StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(Path.Combine(@"X:\",actual)),bindings[(row,list,register)]))
                        throw new IOException($"{outfit} row {row} {list} {register} resolved to {actual}.");
                }
                var part=look.Items.Where(c=>c.Parts!=null).SelectMany(c=>c.Parts).Single();
                Expect("Position","vb0",part.Positions.Name);
                Expect("Blend","vb1",part.Weights.Name);
                Expect("Texcoord","vb1",part.Uvs.Name);
                Expect("Head","ib",part.Indices[0].File.Name);
                Expect("Body","ib",part.Indices[1].File.Name);
                foreach(var (group,role) in new[]{("Head","Hair"),("Body","Body")})
                    foreach(var (reg,kind) in new[]{("ps-t0","Diffuse"),("ps-t1","Lightmap")}){
                        var map=look.Items.Single(c=>c.Slot.Character==outfit && c.Slot.Name.EndsWith("_Tex_"+role+"_"+kind,StringComparison.OrdinalIgnoreCase));
                        Expect(group,reg,map.Name);
                    }
                return row;
            }
            if(Verify(looks.Current())!=8)throw new IOException("Incorrect default row.");
            foreach(var look in looks.All()){
                int row=Verify(look);
                if(!rows.Add(row))throw new IOException("Repeated row "+row);
                if(row is 0 or 95 or 96 or 127){
                    var restored=LookRecipe.From(look,look.Items).Resolve(looks);
                    if(Verify(restored)!=row)throw new IOException("Saved selection changed.");
                }
            }
            if(!rows.SetEquals(Enumerable.Range(0,128)))throw new IOException("Missing authored rows.");
            Console.WriteLine($"{outfit}: all 128 model and material selections verified.");
        }
    }
}
