using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace SkinSwitchNative;

// Archive paths are virtual names. Only generated filenames are written to scratch.
internal sealed class SkinArchive : IDisposable {
    readonly List<ZipArchive> open=[];
    DirectoryInfo scratch;
    int entries;
    long expanded;
    internal static bool Supported(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".zip" or ".7z" or ".rar";
    internal void Read(string path,Action<string,Func<Stream>> item)=>Read(path,"",0,item);
    void Read(string path,string prefix,int depth,Action<string,Func<Stream>> item) {
        if(depth>3)throw new InvalidDataException(Locale.Text("skinArchive.TheArchiveContainsMoreThanThreeNestedArchive"));
        if(Path.GetExtension(path).Equals(".zip",StringComparison.OrdinalIgnoreCase)){
            ZipArchive zip;
            try{zip=ZipFile.OpenRead(path);open.Add(zip);_=zip.Entries.Count;}
            catch(InvalidDataException e){throw new InvalidDataException(Locale.Text("skinArchive.CouldNotReadTheZipDirectoryTheArchive"),e);}
            foreach(var entry in zip.Entries.Where(e=>e.Name.Length>0)){
                if(entry.IsEncrypted && (Supported(entry.Name)||Relevant(entry.Name)))
                    throw new InvalidDataException(Locale.Text("skinArchive.APasswordIsRequiredForChooseAnExtracted", entry.FullName));
                Visit(entry.FullName,entry.Length,entry.Open,false);
            }
        }else{
            string tar=Path.Combine(Environment.SystemDirectory,"tar.exe");
            if(!File.Exists(tar))throw new InvalidDataException(Locale.Text("skinArchive.ThisVersionOfWindowsHasNo7ZRar"));
            var start=new ProcessStartInfo(tar){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8};
            // GNU long-name records preserve the full path in TarReader. A split
            // ustar prefix emitted in a pax stream can lose parent directories.
            foreach(string arg in new[]{"-cf","-","--format","gnutar","@"+Path.GetFullPath(path)})start.ArgumentList.Add(arg);
            using var process=Process.Start(start);
            process.StandardInput.Close();
            var errors=process.StandardError.ReadToEndAsync();
            try{
                using var reader=new TarReader(process.StandardOutput.BaseStream);
                while(reader.GetNextEntry() is {} entry){
                    if(entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                        Visit(entry.Name,entry.Length,()=>entry.DataStream??Stream.Null,true);
                }
                // TarReader stops at the end marker. Drain block padding before
                // waiting or the Windows writer can block on a full output pipe.
                process.StandardOutput.BaseStream.CopyTo(Stream.Null);
                process.WaitForExit();
                if(process.ExitCode!=0)throw new InvalidDataException(Locale.Text("skinArchive.WindowsCouldNotReadTheArchive", errors.GetAwaiter().GetResult().Trim()));
            }finally{if(!process.HasExited){process.Kill();process.WaitForExit();}}
        }
        void Visit(string name,long size,Func<Stream> read,bool streamed){
            if(++entries>50000)throw new InvalidDataException(Locale.Text("skinArchive.TheArchiveContainsMoreThan50000Files"));
            name=name.Replace('/','\\');var segments=name.Split('\\',StringSplitOptions.RemoveEmptyEntries).Where(s=>s!=".").ToArray();
            if(segments.Length==0 || Path.IsPathRooted(name) || segments.Any(s=>s==".." || s.Contains(':')))
                throw new InvalidDataException(Locale.Text("skinArchive.InvalidPathInsideTheArchive", name));
            name=Path.Combine(prefix,Path.Combine(segments));
            bool nested=Supported(name);
            if(!nested && !Relevant(name))return;
            if(size<0 || (expanded=checked(expanded+size))>4L*1024*1024*1024)
                throw new InvalidDataException(Locale.Text("skinArchive.TheArchiveResourcesExceed4GibInTotal"));
            if(streamed || nested){
                scratch??=Directory.CreateTempSubdirectory("wardrobe-package-");
                string destination=Path.Combine(scratch.FullName,Guid.NewGuid().ToString("N")+Path.GetExtension(name));
                using(var src=read())using(var dst=File.Create(destination))src.CopyTo(dst);
                if(new FileInfo(destination).Length!=size)throw new InvalidDataException(Locale.Text("skinArchive.IncompleteFileInArchive", name));
                if(nested)Read(destination,name,depth+1,item);
                else item(name,()=>File.OpenRead(destination));
            }else item(name,read);
        }
    }
    internal static bool Relevant(string name)=>PngTexture.IsTexture(name) || PackageSettings.IsSettings(name) || Path.GetExtension(name).ToLowerInvariant() is ".ini" or ".buf" or ".ib" or ".vb" or ".hlsl" or ".blend" or ".fbx" or ".pmx" or ".glb";
    public void Dispose(){foreach(var zip in open)zip.Dispose();scratch?.Delete(true);}
}
