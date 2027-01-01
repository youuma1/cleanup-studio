using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace CleanupStudio;

internal sealed class DriveOverviewRow(string letter,string name,string format,long total,long used,long free,double percent,DateTime? lastSnapshotUtc,int snapshotCount){
    public string Letter=>letter;
    public string Name=>name;
    public string Format=>format;
    public long Total=>total;
    public long Used=>used;
    public long Free=>free;
    public double Percent=>percent;
    public DateTime? LastSnapshotUtc=>lastSnapshotUtc;
    public int SnapshotCount=>snapshotCount;
}

internal sealed class DriveSummary(string letter,string name,string format,long total,long used,long free,double percent) {
    public string Letter=>letter;
    public string Name=>name;
    public string Format=>format;
    public long Total=>total;
    public long Used=>used;
    public long Free=>free;
    public double Percent=>percent;
    internal static string NormalizeDriveRoot(string letterOrPath){
        if(string.IsNullOrWhiteSpace(letterOrPath))return "";
        string trimmed=letterOrPath.Trim();
        char letter=char.ToUpperInvariant(trimmed[0]);
        if(letter is <'A' or >'Z')return trimmed;
        return letter+@":\";
    }
    internal static DriveSummary Describe(DriveType type,bool ready,string root,string name,string format,long total,long free,bool privacy){
        if(!ready || type is not (DriveType.Fixed or DriveType.Removable) || total<=0 || free<0 || free>total)return null;
        return new(root[..1].ToUpperInvariant(),privacy?"":name,format,total,total-free,free,100d*(total-free)/total);
    }
    internal static IEnumerable<DriveOverviewRow> ReadyWithSnapshots(bool privacy,string snapshotProfile){
        foreach(var d in Ready(privacy)){
            DateTime? last=null;
            int count=0;
            try{
                if(!string.IsNullOrWhiteSpace(snapshotProfile)){
                    string root=NormalizeDriveRoot(d.Letter);
                    var snaps=new NamedSnapshots(snapshotProfile,root).List();
                    count=snaps.Length;
                    if(count>0)last=snaps[0].Date;
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            yield return new(d.Letter,d.Name,d.Format,d.Total,d.Used,d.Free,d.Percent,last,count);
        }
    }
    internal static IEnumerable<DriveSummary> Ready(bool privacy){
        DriveInfo[] drives;
        try { drives=DriveInfo.GetDrives(); } catch(IOException){yield break;}
        foreach(var drive in drives){
            DriveSummary row;
            try {
                var type=drive.DriveType;
                if(type is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady)continue;
                row=Describe(type,true,drive.Name,privacy?"":drive.VolumeLabel,drive.DriveFormat,drive.TotalSize,drive.TotalFreeSpace,privacy);
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){continue;}
            if(row!=null)yield return row;
        }
    }
}

internal static class LargestFiles {
    internal static string Kind(string path)=>Path.GetExtension(path).ToLowerInvariant() switch {
        ".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".wmv" or ".m4v" or ".ts"=>"video",
        ".gguf" or ".safetensors" or ".onnx" or ".pt" or ".pth" or ".ckpt" or ".ggml"=>"model",
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" or ".zst"=>"archive",
        ".iso" or ".img" or ".vhd" or ".vhdx" or ".vmdk" or ".qcow2" or ".vdi"=>"image",
        _=>"other"
    };
    internal static ScanEntry Capture(DiskFileItem file,ScanEntry expected=null){
        if(QuarantineStore.IsSystemRestoreTarget(file.FullPath))throw new IOException();
        ProtectedPaths.EnsureFileAllowed(file.FullPath);
        var entry=FileGuard.Capture(file.FullPath);
        if(!entry.HasIdentity || entry.Links!=1 || entry.Length!=file.SizeBytes || entry.Written!=file.LastWriteUtc ||
           expected!=null && (entry.Id!=expected.Id || entry.Created!=expected.Created))throw new IOException();
        return entry;
    }
}

internal record SnapshotHeader(int Version,Guid Id,string Root,string Name,DateTime Date,long Bytes);
internal record FolderDelta(string Path,long Delta,bool Added,bool Removed);
internal record SnapshotDiff(long Delta,FolderDelta[] Changes);

// A single header line allows listing snapshots without loading directory trees.
internal sealed class NamedSnapshots(string profile,string root) {
    readonly string directory=Path.Combine(AppSettings.AppDataDirectory(profile),"named-snapshots",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant()))));
    string FileName(Guid id)=>Path.Combine(directory,id.ToString("N")+".jsonl");
    SnapshotHeader Header(StreamReader reader,Guid id){
        var h=JsonSerializer.Deserialize<SnapshotHeader>(reader.ReadLine()??"null");
        if(h?.Version!=1 || h.Id!=id || !root.Equals(h.Root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
        return h;
    }
    internal SnapshotHeader[] List(){
        if(!FileGuard.DirectoryExists(directory))return [];
        using var lease=FileGuard.HoldDirectory(directory,true);
        var items=new List<SnapshotHeader>();
        foreach(var path in Directory.EnumerateFiles(directory,"*.jsonl")){
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id))continue;
            try {
                using var file=FileGuard.OpenRegularRead(path);
                using var reader=new StreamReader(file.Stream);
                items.Add(Header(reader,id));
            } catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
        }
        return items.OrderByDescending(x=>x.Date).ToArray();
    }
    internal SnapshotHeader Save(DiskScanResult scan,string name){
        if(!root.Equals(scan.RootPath,StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(name) || name.Length>80)
            throw new InvalidDataException();
        var header=new SnapshotHeader(1,Guid.NewGuid(),root,name.Trim(),DateTime.UtcNow,scan.Root.TotalBytes);
        var parent=Path.GetDirectoryName(directory);
        DiskAnalyzer.EnsureSnapshotDirectoryLocked(parent);
        DiskAnalyzer.EnsureSnapshotDirectoryLocked(directory);
        using var lease=FileGuard.HoldDirectory(directory,true);
        var temp=FileName(header.Id)+".tmp";
        try {
            using(var handle=FileGuard.CreateExclusiveNewFile(temp))
            using(var stream=new FileStream(handle,FileAccess.Write))
            using(var writer=new StreamWriter(stream)){
                writer.WriteLine(JsonSerializer.Serialize(header));
                var stack=new Stack<DiskNode>(scan.Root.Children);
                while(stack.TryPop(out var node)){
                    writer.WriteLine(JsonSerializer.Serialize(new KeyValuePair<string,long>(node.FullPath,node.TotalBytes)));
                    foreach(var child in node.Children)stack.Push(child);
                }
            }
            FileGuard.PublishSettingsFile(temp,FileName(header.Id),null,validateExistingAcl:false);
        } finally {
            if(FileGuard.PathExists(temp)){
                try {FileGuard.RemoveFileSafe(temp);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){ System.Diagnostics.Debug.WriteLine(e.GetType().Name); }
            }
        }
        return header;
    }
    SnapshotHeader Read(Guid id,Action<string,long> visit){
        if(!FileGuard.PathExists(FileName(id)))throw new InvalidDataException();
        using var file=FileGuard.OpenRegularRead(FileName(id));
        using var reader=new StreamReader(file.Stream);
        SnapshotHeader header;
        try {
            header=Header(reader,id);
            while(reader.ReadLine() is string line){
                var pair=JsonSerializer.Deserialize<KeyValuePair<string,long>>(line);
                if(string.IsNullOrWhiteSpace(pair.Key)||pair.Value<0)throw new InvalidDataException();
                visit(pair.Key,pair.Value);
            }
        } catch(JsonException e){throw new InvalidDataException("Corrupt snapshot.",e);}
        return header;
    }
    internal SnapshotDiff Compare(Guid a,Guid b){
        var previous=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes=new List<FolderDelta>();
        var first=Read(a,(path,size)=>{if(!previous.TryAdd(path,size))throw new InvalidDataException();});
        var second=Read(b,(path,size)=>{
            if(!seen.Add(path))throw new InvalidDataException();
            bool added=!previous.Remove(path,out var old);
            if(added || size!=old)changes.Add(new(path,size-old,added,false));
        });
        foreach(var pair in previous)changes.Add(new(pair.Key,-pair.Value,false,true));
        return new(second.Bytes-first.Bytes,changes.OrderByDescending(x=>Math.Abs(x.Delta)).ToArray());
    }
}
