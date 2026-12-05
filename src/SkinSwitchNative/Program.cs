using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SkinSwitchNative;

internal static class Program
{
    // Identified in the local 7.2.0 player prefab and checked against the unmodified body DDS.
    const string OriginalContainer = "921DE3307A8E14DD751E671AAB713BA126E04B776532163762B28DF16EF2CC10";
    const string OriginalMip = "9EFCC4BA12327859AAEEA37D5A3AB0A719E3F3D43AA84CD6F8D579112F638508";
    const int MipBytes = 1024 * 1024;
    const int ContainerOffset = 8804158;
    const int ContainerSize = 898898;

    [STAThread]
    static int Main(string[] args) {
        Locale.LoadSaved(WardrobeLibrary.DefaultRoot);
        if (args.Length == 0 || args is ["--edit-outfit",var id] && Guid.TryParseExact(id,"N",out _)) {
            try {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                ApplicationConfiguration.Initialize();
                Application.ThreadException+=(_,e)=>MessageBox.Show(e.Exception.Message,Locale.Text("program.WardrobeActionIncomplete"),MessageBoxButtons.OK,MessageBoxIcon.Warning);
                bool first=true;
                while(true) {
                    using var window=new WardrobeWindow();
                    if(first && args.Length==2)window.Shown+=async (_,_)=>await window.EditOutfit(args[1]);
                    Application.Run(window);
                    if(!window.LanguageChanged)return 0;
                    first=false;
                }
            }
            catch (Exception ex) { MessageBox.Show(ex.Message,Locale.Text("program.CouldNotOpenWardrobe"),MessageBoxButtons.OK,MessageBoxIcon.Error);return 1; }
        }
        if (args.Length == 5 && args[0] == "--apply") {
            try { new Installation(args[1], new WardrobeLibrary(args[2])).Apply(args[3], args[4]); return 0; }
            catch (Exception ex) { MessageBox.Show(ex.Message,Locale.Text("program.CouldNotChangeInGameOutfits"),MessageBoxButtons.OK,MessageBoxIcon.Warning);return 1; }
        }
        if (args.Length != 3) {
            Console.WriteLine(Locale.Text("program.SkinswitchNativeFurinaSampleTextureForGenshin7"));
            Console.WriteLine(Locale.Text("program.SkinswitchnativeGameFolderOutfitDdsBc7Srgb1024"));
            return 2;
        }
        try { Build(args[0], args[1], args[2]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    static void Build(string game, string ddsFile, string outputDirectory) {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(game));
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        var relative = Path.GetRelativePath(root, output);
        if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar)))
            throw new IOException(Locale.Text("program.ChooseAFolderOutsideTheGameForThe"));
        if (File.Exists(output) || Directory.Exists(output)) throw new IOException(Locale.Text("program.TheOutputFolderAlreadyExists"));
        var directory = Path.GetDirectoryName(output) ?? throw new IOException(Locale.Text("program.ChooseANewOutputFolder"));
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        var gameBlock = Files.Stock(root, @"StreamingAssets\AssetBundles\blocks\00\06636566.blk");
        var original = new byte[ContainerSize];
        using (var gameFile = File.OpenRead(gameBlock)) {
            gameFile.Position = ContainerOffset;
            gameFile.ReadExactly(original);
        }
        if (Convert.ToHexString(SHA256.HashData(original)) != OriginalContainer)
            throw new InvalidDataException(Locale.Text("program.TheOutfitResourceVersionDiffersFromTheVerified"));
        var dds = File.ReadAllBytes(ddsFile);
        if (dds.Length != MipBytes + 148 || !dds.AsSpan(0, 4).SequenceEqual("DDS "u8) ||
            !dds.AsSpan(84, 4).SequenceEqual("DX10"u8) || BitConverter.ToInt32(dds, 128) != 99 ||
            BitConverter.ToInt32(dds, 12) != 1024 || BitConverter.ToInt32(dds, 16) != 1024 ||
            BitConverter.ToInt32(dds, 132) != 3 || BitConverter.ToInt32(dds, 140) != 1)
            throw new InvalidDataException(Locale.Text("program.ASingle102410242DBc7SrgbTexture"));
        var temp = Path.Combine(directory, ".skinswitch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try {
            var input = Path.Combine(temp, "original.blk");
            File.WriteAllBytes(input, original);
            BlbProbe.Configure(Path.Combine(AppContext.BaseDirectory, "AnimeStudio.Ooz.dll"), temp);
            BlbProbe.Init();
            var bundle = BlbProbe.Inspect(input);
            var raw = BlbProbe.Extract(bundle);
            var stream = bundle.Nodes.Single(x => x.Path.EndsWith(".resS", StringComparison.Ordinal));
            var metadata = bundle.Nodes.Single(x => x.Path + ".resS" == stream.Path);
            var header = raw.AsSpan(metadata.Offset, metadata.Size).ToArray();
            var texture = SerializedProbe.Objects(header).Single(x => x.ClassID == 28);
            if (SerializedProbe.Name(header, texture) != "Avatar_Girl_Sword_Furina_Tex_Body_Diffuse" ||
                stream.Size < MipBytes || Convert.ToHexString(SHA256.HashData(raw.AsSpan(stream.Offset, MipBytes))) != OriginalMip)
                throw new InvalidDataException(Locale.Text("program.CouldNotVerifyFurinaSBaseTexture"));
            var mip = raw.AsSpan(stream.Offset, MipBytes);
            if (mip.SequenceEqual(dds.AsSpan(148))) throw new InvalidDataException(Locale.Text("program.TheInputTextureMatchesTheOriginal"));
            dds.AsSpan(148).CopyTo(mip);
            var candidate = Pack(bundle, original, raw);
            var target = Path.Combine(temp, "Furina-Body.sample.blk");
            File.WriteAllBytes(target, candidate);
            var check = BlbProbe.Inspect(target);
            if (!check.Nodes.Select(x => (x.Path, x.Offset, x.Size, x.Flags)).SequenceEqual(
                    bundle.Nodes.Select(x => (x.Path, x.Offset, x.Size, x.Flags))) || !BlbProbe.Extract(check).AsSpan().SequenceEqual(raw))
                throw new InvalidDataException(Locale.Text("program.ReadingTheSampleAgainReturnedADifferentResult"));
            File.Delete(input);
            Directory.Move(temp, output);
            Console.WriteLine(Locale.Text("program.BaseMipLevelVerifiedContainerSizeBytes", original.Length, candidate.Length));
            Console.WriteLine(Path.Combine(output, Path.GetFileName(target)));
        } finally {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    // A material with a private streamed texture uses the two-node layout of its texture template.
    internal static byte[] Pack(ProbeBundle bundle, byte[] original, byte[] raw, int? textureSize = null,ProbeBundle materialHost=null) {
        int headerSize = BitConverter.ToInt32(original, 4);
        var header = BlbWriter.Decode(bundle.KeyHeader, original.AsSpan(28, headerSize).ToArray());
        header[20] = 2;
        int table = checked((int)(32 + BitConverter.ToInt64(header, 32)));
        int capacity = 1 << header[21];
        int count = checked((raw.Length + capacity - 1) / capacity);
        if (textureSize.HasValue) {
            if (bundle.Nodes.Length != 2 || bundle.Nodes[1].Offset != bundle.Nodes[0].Size ||
                BitConverter.ToUInt32(header, 12) != 0 || BitConverter.ToUInt32(header, 16) != 0)
                throw new InvalidDataException(Locale.Text("program.UnknownTextureStreamLayout"));
            int nodes = checked((int)(40 + BitConverter.ToInt64(header, 40)));
            int metaSize=raw.Length-textureSize.Value;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(nodes+4),metaSize);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(nodes+16),metaSize);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(nodes+16+4),textureSize.Value);
            if(materialHost!=null) {
                if(materialHost.Nodes.Length!=1 || materialHost.Nodes[0].Flags!=bundle.Nodes[0].Flags || bundle.Nodes[1].Flags!=0)
                    throw new InvalidDataException(Locale.Text("nativeMaterialTexture.UnknownMaterialLayout"));
                for(int i=0;i<2;i++){
                    int field=nodes+i*16+8,at=checked((int)(field+BitConverter.ToInt64(header,field)));
                    byte[] old=System.Text.Encoding.ASCII.GetBytes(bundle.Nodes[i].Path);
                    byte[] name=System.Text.Encoding.ASCII.GetBytes(materialHost.Nodes[0].Path+(i==0?"":".resS"));
                    if(name.Length!=old.Length || !header.AsSpan(at,old.Length).SequenceEqual(old) || header[at+old.Length]!=0)
                        throw new InvalidDataException(Locale.Text("program.TheMaterialStreamNameHasChanged"));
                    name.CopyTo(header,at);
                }
            }
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), raw.Length - (count - 1) * capacity);
            if (count != bundle.RawSizes.Length) {
                table = (header.Length + 7) & ~7;
                Array.Resize(ref header, checked(table + 4 * count));
                BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32), table - 32L);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), count);
            }
        }
        var key=materialHost?.KeyHeader??bundle.KeyHeader;
        using var body = new MemoryStream();
        int offset = 0;
        for (int i = 0; i < count; i++) {
            var unpacked = raw.AsSpan(offset, Math.Min(capacity, raw.Length - offset)).ToArray();
            var compressed = BlbWriter.CompressLz4(unpacked);
            if (i == 0 && compressed.Length >= unpacked.Length) throw new InvalidDataException(Locale.Text("program.CouldNotCompressTheFirstBlock"));
            body.Write(BlbWriter.Encode(key, compressed.Length < unpacked.Length ? compressed : unpacked));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(table + 4 * i), checked((uint)body.Length));
            offset += unpacked.Length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(header, checked((uint)(28 + header.Length + body.Length)));
        using var result = new MemoryStream();
        var prefix = original.AsSpan(0, 28).ToArray();
        if(materialHost!=null){using var host=File.OpenRead(materialHost.File);host.ReadExactly(prefix);}
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(4), header.Length);
        result.Write(prefix);
        result.Write(BlbWriter.Encode(key, header));
        body.Position = 0; body.CopyTo(result);
        return result.ToArray();
    }
}
