using System.Collections.Generic;

namespace CleanupStudio;

// Only directories may be resolved again, and only by the analysis workflow.
internal sealed class DropInspector {
    readonly Dictionary<Guid,(string Path,DateTime Created)> folders=new();
    internal record Preview(Guid id,string kind,string name,string alias,long bytes,DateTime modified,bool linked);
    internal Preview[] Inspect(string[] paths,bool privacy){
        folders.Clear();
        if(paths.Length is <1 or >32)throw new FormatException();
        var result=new List<Preview>();
        foreach(var raw in paths){
            if(string.IsNullOrEmpty(raw)||!Path.IsPathFullyQualified(raw)||!char.IsAsciiLetter(raw[0])||
               raw[1]!=':'||raw.IndexOf(':',2)>=0||raw.Contains('/')||raw!=Path.GetFullPath(raw)||
               new DriveInfo(raw[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))throw new FormatException();
            var path=Path.TrimEndingDirectorySeparator(raw);
            using var lease=FileGuard.HoldDirectory(Path.GetDirectoryName(path)??path);
            var flags=File.GetAttributes(path);
            if((flags&FileAttributes.ReparsePoint)!=0||FileGuard.IsCloud((uint)flags))throw new IOException();
            bool directory=flags.HasFlag(FileAttributes.Directory);
            var file=new FileInfo(path);
            var ext=file.Extension.ToLowerInvariant();
            if(ext is ".lnk" or ".url" or ".website" or ".library-ms" or ".search-ms" or ".scf")throw new FormatException();
            var kind=ProtectedPaths.IsVirtualDiskPath(path)?"virtual":directory?"folder":
                ext is ".gguf" or ".safetensors"?"model":"file";
            var id=Guid.NewGuid();
            if(kind=="folder"){
                using var held=FileGuard.HoldDirectory(path);
                folders.Add(id,(path,Directory.GetCreationTimeUtc(path)));
            }
            bool linked=kind=="model"&&(!FileGuard.TryGetFileIdentity(path,out _,out _,out _,out var links)||links!=1);
            result.Add(new(id,kind,privacy?null:file.Name,PrivacyPolicy.Alias(path,result.Count,directory),
                directory?0:file.Length,File.GetLastWriteTimeUtc(path),linked));
        }
        return result.ToArray();
    }
    internal string Resolve(Guid id){
        if(!folders.Remove(id,out var entry)||!FileGuard.SafeDirectory(entry.Path)||
           Directory.GetCreationTimeUtc(entry.Path)!=entry.Created)throw new IOException();
        return entry.Path;
    }
}
