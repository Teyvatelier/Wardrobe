using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkinSwitchNative;

internal record MaterialBinding(string Material,string Template,string Property="_NormalPackageMap",bool FormCopy=false);
internal record MaterialCatalog(Dictionary<string,string> Routes,Slot[] Slots,Dictionary<string,TextureSource> Templates,Dictionary<string,string> Files) {
    internal static MaterialCatalog Load() {
        using var stream=typeof(MaterialCatalog).Assembly.GetManifestResourceStream("materials.json")??throw new InvalidDataException(Locale.Text("nativeTextures.TheMaterialCatalogIsMissing"));
        return JsonSerializer.Deserialize<MaterialCatalog>(stream);
    }
}
internal record TextureSource(string File,int Offset,int Length,string Sha);
internal record Slot(string Name, string Character, string[] Aliases, string File, int Offset, int Length,
    int Extent, string Sha, int[] Streaming, int[] Persistent, MaterialBinding Binding=null);
internal record Profile(string Version, Dictionary<string,string> Files, Slot[] Targets,Dictionary<string,TextureSource> MaterialTemplates=null) {
    internal static readonly MaterialCatalog Materials=MaterialCatalog.Load();
    internal TextureSource Template(string name) {
        if(MaterialTemplates.TryGetValue(name,out var template))return template;
        var texture=Targets.Single(s=>s.Name==name && s.Binding==null);
        return new(texture.File,texture.Offset,texture.Length,texture.Sha);
    }
    internal static readonly Profile Current = Load();
    internal static readonly Dictionary<string,Slot> ByName=Current.Targets.ToDictionary(s=>s.Name);
    static readonly ILookup<string,Slot> Aliases=Current.Targets.SelectMany(s=>s.Aliases.Select(a=>(a,s))).ToLookup(t=>t.a,t=>t.s,StringComparer.OrdinalIgnoreCase);
    static readonly ILookup<string,Slot> MaterialAliases=BuildAliases();
    static ILookup<string,Slot> BuildAliases() {
        return Materials.Routes.ToLookup(p=>p.Key.Split('/')[1],p=>ByName[p.Value],StringComparer.OrdinalIgnoreCase);
    }
    internal static Slot[] NamedSlots(string stem,string character=null) {
        var mapped=MaterialAliases[stem].Where(s=>character==null || s.Character==character).Distinct().ToArray();
        return mapped.Length>0?mapped:Aliases[stem].Where(s=>character==null || s.Character==character).Distinct().ToArray();
    }
    static Profile Load() {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("targets.json");
        var profile=JsonSerializer.Deserialize<Profile>(stream);
        var catalog=CharacterCatalog.Current;
        foreach(var (rel,sha) in catalog.Files.Concat(Materials.Files).Concat(TransparencyCatalog.Current.Files).Concat(FormVariant.All.SelectMany(f=>f.Files))) {
            if(profile.Files.TryGetValue(rel,out var old) && old!=sha)throw new InvalidDataException(Locale.Text("nativeTextures.TheResourceCatalogVersionsDiffer"));
            profile.Files[rel]=sha;
        }
        foreach(var (name,template) in Materials.Templates)profile.MaterialTemplates.Add(name,template);
        foreach(var (name,template) in FormVariant.All.SelectMany(f=>f.Templates))profile.MaterialTemplates.Add(name,template);
        return profile with {Targets=[..profile.Targets,..catalog.Slots,..Materials.Slots,..FormVariant.All.SelectMany(f=>f.Donors).SelectMany(d=>d.Slots),..TransparencyCatalog.Current.Prefabs,..(TransparencyCatalog.Current.MaterialTargets?.Values.AsEnumerable()??[])]};
    }
    internal const string Index = "AssetBundles/blocks/00/31049740.blk";
}

internal static class Files {
    internal static string Hash(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)); }
    internal static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    internal static string Stock(string game,string relative){
        string original=Beneath(game,".skinswitch-native/original/"+relative);
        return File.Exists(original)?original:Beneath(game,"GenshinImpact_Data/"+relative);
    }
    internal static string Beneath(string root, string relative) {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException(Locale.Text("nativeTextures.InvalidResourcePath"));
        for (string p = path; p != null; p = Path.GetDirectoryName(p)) {
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(Locale.Text("nativeTextures.TheResourcePathContainsAFileLink", p));
            if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return path;
    }
    internal static T Read<T>(string file) => JsonSerializer.Deserialize<T>(File.ReadAllBytes(file)) ?? throw new InvalidDataException(Locale.Text("nativeTextures.DamagedData"));
    internal static void Save<T>(string file, T value) {
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var s = new FileStream(tmp, FileMode.CreateNew)) { JsonSerializer.Serialize(s, value); s.Flush(true); }
            File.Move(tmp, file, true);
        } finally { File.Delete(tmp); }
    }
    internal static string Game(string root, bool version = true) {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!File.Exists(Beneath(root, "GenshinImpact.exe"))) throw new IOException(Locale.Text("nativeTextures.ChooseTheFolderContainingGenshinimpactExe"));
        if (version && !Regex.IsMatch(File.ReadAllText(Beneath(root, "config.ini")), @"(?m)^game_version\s*=\s*7\.2\.0\s*$"))
            throw new IOException(Locale.Text("nativeTextures.ThisBuildHasVerifiedResourcesForGenshinImpact"));
        return root;
    }
    internal static string Label(string character) => Regex.Replace(character,"(?<=[a-z])(?=[A-Z])"," ");
}

internal record Converted(string Slot, string Sha, int Extent,string[] AdditionalSlots=null) {
    internal bool Contains(string name)=>Slot==name || AdditionalSlots?.Contains(name)==true;
}
internal static class NativeTextures {
    static readonly object probeLock=new();
    static bool probeReady;
    internal static void PreparePreview() {
        lock(probeLock)if(!probeReady)Init(Path.GetTempPath());
    }
    internal static void Init(string temp) {
        lock(probeLock) {
            BlbProbe.Configure(Path.Combine(AppContext.BaseDirectory, "AnimeStudio.Ooz.dll"), temp);
            if(!probeReady){BlbProbe.Init();probeReady=true;}
        }
    }
    static void Put(byte[] bytes, int offset, int value) => BitConverter.TryWriteBytes(bytes.AsSpan(offset, 4), value);

    internal static byte[] OriginalDds(string game,string name){
        var source=Profile.Current.Template(name);
        string path=Files.Stock(game,source.File);
        var bytes=new byte[source.Length];
        using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            file.Position=source.Offset;file.ReadExactly(bytes);
        }
        if(Files.Hash(bytes)!=source.Sha)throw new InvalidDataException(Locale.Text("nativeTextures.TheOriginalTextureHasChanged", name));
        PreparePreview();
        string temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".blk");
        try{
            File.WriteAllBytes(temp,bytes);var bundle=BlbProbe.Inspect(temp);
            var raw=BlbProbe.Extract(bundle);
            var obj=SerializedProbe.Objects(raw).SingleOrDefault(o=>o.ClassID==28 && SerializedProbe.Name(raw,o)==name);
            if(obj==null || bundle.Nodes.Length!=2)throw new InvalidDataException(Locale.Text("nativeTextures.CouldNotReadTheOriginalTexture", name));
            int fields=obj.Offset+4+((BitConverter.ToInt32(raw,obj.Offset)+3)&~3);
            int Field(int n)=>BitConverter.ToInt32(raw,fields+n);
            int w=Field(8),h=Field(12),levels=Field(24),format=Field(20),length=Field(88);
            if(format!=25 || w is <1 or >8192 || h is <1 or >8192 || levels<1 ||
                levels>1+System.Numerics.BitOperations.Log2((uint)Math.Max(w,h)) || TextureMipChain.Bc7Size(w,h,levels)!=length ||
                Field(84)!=0 || length!=bundle.Nodes[1].Size)throw new InvalidDataException(Locale.Text("nativeTextures.UnsupportedOriginalTextureFormat", name));
            var dds=new byte[checked(148+length)];
            "DDS "u8.CopyTo(dds);Put(dds,4,124);Put(dds,8,0xA1007);Put(dds,12,h);Put(dds,16,w);
            Put(dds,20,TextureMipChain.Bc7Size(w,h,1));Put(dds,28,levels);Put(dds,76,32);Put(dds,80,4);
            "DX10"u8.CopyTo(dds.AsSpan(84));Put(dds,108,levels==1?0x1000:0x401008);
            Put(dds,128,Field(72)==1?99:98);Put(dds,132,3);Put(dds,140,1);
            raw.AsSpan(bundle.Nodes[1].Offset,length).CopyTo(dds.AsSpan(148));return dds;
        }finally{File.Delete(temp);}
    }

    internal static Converted ConvertTexture(Slot slot, string stock, string ddsPath, string temp, string output,bool isAtlas=false) {
        var original = new byte[slot.Length];
        using (var s = File.OpenRead(stock)) { s.Position = slot.Offset; s.ReadExactly(original); }
        if (Files.Hash(original) != slot.Sha) throw new InvalidDataException(Locale.Text("nativeTextures.TheOriginalResourceHasChanged", slot.Name));
        var input = Path.Combine(temp, "input.blk"); File.WriteAllBytes(input, original);
        var bundle = BlbProbe.Inspect(input);
        var before = BlbProbe.Extract(bundle);
        var meta = bundle.Nodes[0]; var pixels = bundle.Nodes[1];
        if (meta.Offset != 0 || pixels.Offset != meta.Size || pixels.Path != meta.Path + ".resS" ||
            pixels.Offset + pixels.Size != before.Length) throw new InvalidDataException(Locale.Text("nativeTextures.UnknownTextureLayout"));
        var header = before.AsSpan(0, meta.Size).ToArray();
        var obj = SerializedProbe.Objects(header).Single(x => x.ClassID == 28);
        if (SerializedProbe.Name(header, obj) != slot.Name) throw new InvalidDataException(Locale.Text("nativeTextures.TheInGameTextureNameHasChanged"));
        int fields = obj.Offset + 4 + ((BitConverter.ToInt32(header, obj.Offset) + 3) & ~3);
        if (BitConverter.ToInt32(header, fields + 20) != 25 || BitConverter.ToInt32(header, fields + 16) != pixels.Size ||
            BitConverter.ToInt32(header, fields + 88) != pixels.Size)
            throw new InvalidDataException(Locale.Text("nativeTextures.TheTexture2DFormatDoesNotMatchTheProfile"));
        using var inputTexture=File.OpenRead(ddsPath);
        var payload = ReadForSlot(inputTexture,header,fields,out int width,out int height,out int levels,out int format,isAtlas);
        if (format==25 && width == BitConverter.ToInt32(header,fields+8) && height == BitConverter.ToInt32(header,fields+12) &&
            payload.Length <= pixels.Size && before.AsSpan(pixels.Offset, payload.Length).SequenceEqual(payload))
            return null;
        Put(header, fields+8, width); Put(header, fields+12, height); Put(header, fields+16, payload.Length);
        Put(header, fields+20,format); Put(header, fields+24, levels); Put(header, fields+88, payload.Length);
        var after = new byte[checked(header.Length + payload.Length)];
        header.CopyTo(after, 0); payload.CopyTo(after, header.Length);
        var result = Program.Pack(bundle, original, after, payload.Length);
        File.WriteAllBytes(output, result);
        var check = BlbProbe.Inspect(output);
        if (check.Nodes.Length != 2 || check.Nodes[1].Path != pixels.Path || check.Nodes[1].Size != payload.Length ||
            check.Nodes[1].Offset != header.Length || !BlbProbe.Extract(check).AsSpan().SequenceEqual(after))
            throw new InvalidDataException(Locale.Text("nativeTextures.TextureVerificationFailed"));
        return new Converted(slot.Name, Files.Hash(result), checked((int)check.PayloadOffset + check.CompressedSizes[0]));
    }
    internal static byte[] ReadDds(string file, out int w, out int h, out int mips) {
        using var s=File.OpenRead(file);return ReadDds(s,out w,out h,out mips);
    }
    internal static byte[] ReadDds(Stream s, out int w, out int h, out int mips)=>ReadDds(s,out w,out h,out mips,out _);
    internal static byte[] ReadForSlot(Stream s,byte[] stock,int fields,out int w,out int h,out int levels,out int format,bool isAtlas=false){
        var pixels=ReadDds(s,out w,out h,out levels,out format);
        int Field(int n)=>BitConverter.ToInt32(stock,fields+n);
        int targetW=Field(8),targetH=Field(12),targetLevels=Field(24);
        // A generated atlas in a stock streaming slot must fit the original
        // resource, including the mip tail requested independently by the game.
        if(isAtlas){
            if(format==25 && w==targetW && h==targetH && levels==targetLevels)return pixels;
        }else if(format!=4 || w<=targetW && h<=targetH)return pixels;
        if(Field(20)!=25 || targetW is <1 or >8192 || targetH is <1 or >8192 || targetLevels<1 ||
            targetLevels>1+System.Numerics.BitOperations.Log2((uint)Math.Max(targetW,targetH)) ||
            TextureMipChain.Bc7Size(targetW,targetH,targetLevels)!=Field(16))
            throw new InvalidDataException(Locale.Text("nativeTextures.CouldNotVerifyTheOriginalTextureFormatAnd"));
        var encoded=TextureMipChain.Fit(pixels,w,h,levels,targetW,targetH,targetLevels,Field(72)==1,format);
        (w,h,levels,format)=(targetW,targetH,targetLevels,25);
        return encoded;
    }
    internal static (int Width,int Height,int Levels,int Format,bool Bgra) DdsHeader(Stream s) {
        var hdr = new byte[148]; s.ReadExactly(hdr.AsSpan(0,128));
        int I(int offset) => BitConverter.ToInt32(hdr, offset);
        int w=I(16),h=I(12),mips=Math.Max(1,I(28));
        if (!hdr.AsSpan(0,4).SequenceEqual("DDS "u8) || I(4)!=124 || I(76)!=32 || I(112)!=0 || w<1 || h<1 || w>16384 || h>16384 ||
            I(28)<0 || mips>1+System.Numerics.BitOperations.Log2((uint)Math.Max(w,h)))
            throw new InvalidDataException(Locale.Text("nativeTextures.Invalid2DDdsHeader"));
        int format=0;bool bgra=false;
        if ((I(80)&4)!=0 && hdr.AsSpan(84,4).SequenceEqual("DX10"u8)){
            s.ReadExactly(hdr.AsSpan(128));
            if(I(132)==3 && I(136)==0 && I(140)==1){
                format=I(128) switch {98 or 99=>25,28 or 29 or 87 or 91=>4,_=>0};
                bgra=I(128) is 87 or 91;
            }
        }else if((I(80)&0x45)==0x41 && I(88)==32 && I(96)==0xff00 && I(104)==unchecked((int)0xff000000)){
            if((I(92),I(100)) is (255,0xff0000) or (0xff0000,255)){format=4;bgra=I(100)==255;}
        }
        if(format==0)throw new InvalidDataException(Locale.Text("nativeTextures.UnsupportedDdsFormatWardrobeReads2DBc7Rgba8"));
        if(format==4 && (I(8)&8)!=0 && I(20)!=w*4)throw new InvalidDataException(Locale.Text("nativeTextures.UnsupportedDdsRowPitch"));
        return(w,h,mips,format,bgra);
    }
    internal static byte[] ReadDds(Stream s,out int w,out int h,out int mips,out int format){
        bool bgra;(w,h,mips,format,bgra)=DdsHeader(s);
        int size=0;
        for(int i=0;i<mips;i++) size=checked(size+(format==25?Math.Max(1,((w>>i)+3)/4)*Math.Max(1,((h>>i)+3)/4)*16:Math.Max(1,w>>i)*Math.Max(1,h>>i)*4));
        if(size>90*1024*1024 || s.CanSeek && s.Length-s.Position!=size)throw new InvalidDataException(Locale.Text("nativeTextures.TheDdsSizeDoesNotMatchItsMip"));
        var payload=new byte[size]; s.ReadExactly(payload);
        if(s.ReadByte()!=-1)throw new InvalidDataException(Locale.Text("nativeTextures.TheDdsContainsExtraDataAfterTheLast"));
        if(bgra)for(int i=0;i<size;i+=4)(payload[i],payload[i+2])=(payload[i+2],payload[i]);
        return payload;
    }
}
