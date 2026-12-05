using System.Globalization;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal sealed partial class ModManifest {
    sealed record ShapeKernel(string Base,string Target,string Output,string Control);

    // Recognize the algebra of an exported vertex delta, without compiling shader code.
    // With the output initialized from A, A + (B - A) * k equals the shipped buffers
    // at k=0 and k=1. Every field must have that same operation and vertex index.
    static ShapeKernel LinearKernel(ImportFile source){
        string text;
        try{using var reader=new StreamReader(new MemoryStream(source.Bytes(64*1024)));text=reader.ReadToEnd();}
        catch(InvalidDataException){return null;}
        text=Regex.Replace(text,@"//[^\r\n]*|/\*[\s\S]*?\*/","");
        string id=@"[A-Za-z_]\w*";
        var header=Regex.Match(text,
            @"^\s*struct\s+(?<type>"+id+@")\s*\{(?<fields>[^{}]*)\}\s*;\s*"+
            @"RWStructuredBuffer\s*<\s*\k<type>\s*>\s+(?<dst>"+id+@")\s*:\s*register\s*\(\s*(?<u>u\d+)\s*\)\s*;\s*"+
            @"StructuredBuffer\s*<\s*\k<type>\s*>\s+(?<a>"+id+@")\s*:\s*register\s*\(\s*(?<ta>t\d+)\s*\)\s*;\s*"+
            @"StructuredBuffer\s*<\s*\k<type>\s*>\s+(?<b>"+id+@")\s*:\s*register\s*\(\s*(?<tb>t\d+)\s*\)\s*;\s*"+
            @"Texture1D\s*<\s*float4\s*>\s+(?<params>"+id+@")\s*:\s*register\s*\(\s*t120\s*\)\s*;\s*"+
            @"#define[ \t]+(?<k>"+id+@")[ \t]+\k<params>\s*\[\s*(?<slot>\d+)\s*\]\s*\.\s*(?<channel>[xyzw])\s*"+
            @"\[\s*numthreads\s*\(\s*1\s*,\s*1\s*,\s*1\s*\)\s*\]\s*void\s+main\s*\(\s*uint3\s+(?<tid>"+id+@")\s*:\s*SV_DispatchThreadID\s*\)\s*\{(?<body>[^{}]*)\}\s*$");
        if(!header.Success)return null;
        string G(string name)=>header.Groups[name].Value;
        var fields=G("fields").Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            .Select(s=>Regex.Match(s,@"^float([34])\s+("+id+")$")).ToArray();
        if(fields.Length!=3 || fields.Any(f=>!f.Success) || string.Concat(fields.Select(f=>f.Groups[1].Value))!="334")return null;
        var members=fields.Select(f=>f.Groups[2].Value).ToArray();
        var body=G("body").Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(body.Length!=2+2*members.Length)return null;
        var index=Regex.Match(body[0],@"^uint\s+("+id+@")\s*=\s*"+G("tid")+@"\s*\.\s*x$");
        var delta=Regex.Match(body[1],"^"+G("type")+@"\s+("+id+")$");
        if(!index.Success || !delta.Success)return null;
        string sub="["+index.Groups[1].Value+"].",diff=delta.Groups[1].Value+".";
        var operations=body.Skip(2).Select(s=>Regex.Replace(s,@"\s+","")).ToList();
        foreach(string field in members){
            int calc=operations.IndexOf(diff+field+"="+G("b")+sub+field+"-"+G("a")+sub+field);
            int store=operations.IndexOf(G("dst")+sub+field+"+="+diff+field+"*"+G("k"));
            if(calc<0 || store<=calc)return null;
        }
        if(members.Distinct().Count()!=3 || G("ta")==G("tb"))return null;
        return new("cs-"+G("ta"),"cs-"+G("tb"),"cs-"+G("u"),G("channel")+G("slot"));
    }

    static bool HasVertexRecords(ImportFile file,int vertices){
        using var stream=file.Open();
        int length=40*vertices;
        if(stream.CanSeek)return stream.Length==length;
        Span<byte> buffer=stackalloc byte[8192];
        while(length>0){
            int read=stream.Read(buffer[..Math.Min(length,buffer.Length)]);
            if(read==0)return false;
            length-=read;
        }
        return stream.ReadByte()==-1;
    }

    void ReadShapeEndpoints(ILookup<string,ImportFile> files){
        var kernels=new Dictionary<ImportFile,ShapeKernel>();
        var shaders=sections.Where(s=>s.Name.StartsWith("CustomShader",StringComparison.OrdinalIgnoreCase) && s.Values.ContainsKey("cs")).ToArray();
        foreach(var (name,shader) in shaders){
            var sources=files[Path.Combine(folder,shader["cs"].Trim('"').Replace('/',Path.DirectorySeparatorChar))].ToArray();
            if(sources.Length!=1 || !sources[0].Name.EndsWith(".hlsl",StringComparison.OrdinalIgnoreCase))continue;
            if(!kernels.TryGetValue(sources[0],out var kernel))kernels[sources[0]]=kernel=LinearKernel(sources[0]);
            if(kernel==null || !shader.TryGetValue(kernel.Control,out string variable) || !Regex.IsMatch(variable,@"^\$\w+$") ||
                !cycles.TryGetValue(variable,out var endpoints) || !endpoints.Order().SequenceEqual(new[]{0,1}))continue;
            var writes=Commands(shader).Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries)).ToArray();
            if(writes.Any(w=>w.Length!=2))continue;
            var dispatch=Array.FindIndex(writes,w=>Ci.Equals(w[0],"dispatch"));
            if(dispatch<0 || writes.Count(w=>Ci.Equals(w[0],"dispatch"))!=1 ||
                !Regex.IsMatch(writes[dispatch][1],@"^\d+\s*,\s*1\s*,\s*1$") ||
                !int.TryParse(writes[dispatch][1].Split(',')[0],out int vertices) || vertices is <1 or >1000000)continue;
            var setup=writes.Take(dispatch).ToArray();
            string Copy(string key){
                var inputs=setup.Where(w=>Ci.Equals(w[0],key)).ToArray();
                return inputs.Length==1 && inputs[0][1].StartsWith("copy ",StringComparison.OrdinalIgnoreCase)?inputs[0][1][5..].Trim():null;
            }
            string a=Copy(kernel.Base),b=Copy(kernel.Target);
            var output=setup.Where(w=>w[0].StartsWith("Resource",StringComparison.OrdinalIgnoreCase) && Ci.Equals(w[1],"ref "+kernel.Output)).ToArray();
            if(output.Length!=1 || setup.Length!=6 || !Ci.Equals(Copy(kernel.Output),a) || a==null || b==null ||
                Array.IndexOf(setup,output[0])<Array.FindIndex(setup,w=>Ci.Equals(w[0],kernel.Output)) ||
                writes.Skip(dispatch+1).Any(w=>!(Ci.Equals(w[0],kernel.Base)||Ci.Equals(w[0],kernel.Target)||Ci.Equals(w[0],kernel.Output)) || !Ci.Equals(w[1],"null")))continue;
            string target=output[0][0];
            if(resources.GetValueOrDefault(a).File is not {} first || resources.GetValueOrDefault(b).File is not {} second ||
                first==second || resources.GetValueOrDefault(target).File!=first ||
                strides.GetValueOrDefault(first.Name)!=40 || strides.GetValueOrDefault(second.Name)!=40)continue;
            bool Called(List<string> code)=>code.Any(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var k,var v] && Ci.Equals(k,"run") && Ci.Equals(v,name));
            if(!sections.Any(s=>Ci.Equals(s.Name,"Present") && Called(Commands(s.Values))) ||
                sections.Where(s=>s.Values!=shader).SelectMany(s=>Commands(s.Values)).Select(l=>l.Split('=',2,StringSplitOptions.TrimEntries))
                    .Any(w=>w.Length==2 && Ci.Equals(w[0],target) && !Ci.Equals(w[1],"copy "+a)))continue;
            var rows=overrides.Where(s=>Ci.Equals(s.GetValueOrDefault("vb0"),target) &&
                Commands(s).All(l=>l.Split('=',2,StringSplitOptions.TrimEntries) is [var key,_] &&
                    key.ToLowerInvariant() is "hash" or "match_priority" or "vb0")).ToArray();
            if(rows.Length==0)continue;
            if(!defaults.ContainsKey(variable)){
                var values=sections.Where(s=>Ci.Equals(s.Name,"Constants")).SelectMany(s=>s.Values)
                    .Where(p=>Regex.IsMatch(p.Key,@"^global\s+(?:persist\s+)?"+Regex.Escape(variable)+"$",RegexOptions.IgnoreCase)).ToArray();
                if(values.Length!=1 || !decimal.TryParse(values[0].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var initial) || initial is not (0 or 1))continue;
                defaults[variable]=(int)initial;
            }
            if(defaults[variable] is not (0 or 1) || !HasVertexRecords(first,vertices) || !HasVertexRecords(second,vertices))continue;
            foreach(var row in rows){
                var code=lines[row];
                int at=code.FindIndex(l=>Ci.Equals(l.Split('=',2)[0].Trim(),"vb0"));
                code.RemoveAt(at);
                code.InsertRange(at,["if "+variable+" == 0","vb0 = "+a,"else","vb0 = "+b,"endif"]);
            }
            DrawIssues.Add(Locale.Text("linearShapeKeys.TwoEndShapesFromTheAuthorSBuffers", variable));
        }
    }
}
