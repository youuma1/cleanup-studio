using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace CleanupStudio;

internal static class SelfDiagnostics {
    static readonly JsonDocumentOptions JsonOptions=new(){MaxDepth=32,AllowDuplicateProperties=false};
    static readonly (string Key,string File,JsonValueKind Shape,string Collection)[] Known=[
        ("settings","settings.json",JsonValueKind.Object,null),
        ("rules","cleanup-filters.json",JsonValueKind.Object,null),
        ("startup","startup-snapshots.json",JsonValueKind.Object,null),
        ("health","health-snapshots.json",JsonValueKind.Array,null),
        ("tweaks","tweaks-v2.json",JsonValueKind.Object,null),
        ("bookmarks","disk-bookmarks.json",JsonValueKind.Object,null),
        ("github","github-tracked.json",JsonValueKind.Array,null),
        ("tasks","task-undo.json",JsonValueKind.Object,null),
        ("registry","registry-undo.json",JsonValueKind.Object,null),
        ("relocations","ai-relocations.json",JsonValueKind.Object,null),
        ("audit",null,JsonValueKind.Undefined,null),
        ("updates","update-center-cache.json",JsonValueKind.Object,"Sources"),
        ("duplicates","dup-hash-cache.json",JsonValueKind.Object,"Entries"),
        ("vault",@"Quarantine\manifest.json",JsonValueKind.Object,"Entries")
    ];

    internal sealed record Row(
        [property:JsonPropertyName("key")] string Key,
        [property:JsonPropertyName("state")] string State,
        [property:JsonPropertyName("bytes")] long Bytes,
        [property:JsonPropertyName("count")] int Count,
        [property:JsonPropertyName("resettable")] bool Resettable,
        [property:JsonPropertyName("skipped")] int Skipped=0);

    static bool IsCache(string key)=>key is "updates" or "duplicates";
    static bool IsIo(Exception e)=>e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    static Row Read(string path,string key,JsonValueKind shape,string collection,DateTime now,CancellationToken cancel=default){
        long bytes=0;
        int count=0;
        try{
            using var file=FileGuard.OpenRegularRead(path);
            bytes=file.Stream.Length;
            if(bytes>16L*1024*1024)return new(key,"unavailable",bytes,0,false);
            using var doc=JsonDocument.Parse(file.Stream,JsonOptions);
            var root=doc.RootElement;
            if(root.ValueKind!=shape)return new(key,"corrupt",bytes,0,IsCache(key));
            if(key=="disk"&&(shape==JsonValueKind.Object
                ?!DiskAnalyzer.ValidSnapshot(root.Deserialize<DiskAnalyzer.DiskSnapshot>(LegacyJson.Options))
                :root.EnumerateArray().Any(s=>!DiskAnalyzer.ValidSnapshot(s.Deserialize<DiskAnalyzer.DiskSnapshot>(LegacyJson.Options)))))
                return new(key,"corrupt",bytes,0,false);
            if(key=="health"&&root.EnumerateArray().Any(s=>s.ValueKind!=JsonValueKind.Object||
                !s.TryGetProperty("schemaVersion",out var version)||version.ValueKind!=JsonValueKind.Number||
                !version.TryGetInt32(out int n)||n!=HealthSnapshotDiff.CurrentSchemaVersion))
                return new(key,"corrupt",bytes,0,false);
            if(key=="vault"&&(!root.TryGetProperty("Version",out var versionNumber)||versionNumber.ValueKind!=JsonValueKind.Number||!versionNumber.TryGetInt32(out int v)||v!=1))
                return new(key,"corrupt",bytes,0,false);
            if(collection!=null&&(!root.TryGetProperty(collection,out root)||root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)))
                return new(key,"corrupt",bytes,0,IsCache(key));
            count=root.ValueKind==JsonValueKind.Array?root.GetArrayLength():root.EnumerateObject().Count();
            if(key=="vault"){
                // Manifest accounting only. Never open quarantined payloads.
                if(root.ValueKind!=JsonValueKind.Array)return new(key,"corrupt",bytes,0,false);
                foreach(var entry in root.EnumerateArray())
                    if(entry.ValueKind==JsonValueKind.Object&&entry.TryGetProperty("SizeBytes",out var size)&&
                        size.ValueKind==JsonValueKind.Number&&size.TryGetInt64(out long n)&&n>=0&&bytes<=long.MaxValue-n)bytes+=n;
            }
            if(key is "bookmarks" or "github"){
                int stale=key=="bookmarks"?root.EnumerateObject().Count(x=>!BookmarkAvailable(x.Value.GetString())):
                    root.EnumerateArray().Count(x=>x.ValueKind!=JsonValueKind.Object||!x.TryGetProperty("Repo",out var repo)||
                        !UpdateProviderCatalog.IsValidGitHubRepo(repo.GetString()));
                return new(key,stale>0?"stale-reference":"valid",bytes,stale,false);
            }
            if(key is "registry" or "tasks" or "relocations" or "vault")
                return new(key,Integrity(Path.GetDirectoryName(path),key,root,cancel),bytes,count,false);
            return new(key,"valid",bytes,count,IsCache(key)&&File.GetLastWriteTimeUtc(file.Stream.SafeFileHandle)<now.AddDays(-1));
        }catch(Exception e) when(e is JsonException or FormatException or InvalidOperationException or System.Xml.XmlException or ArgumentException or KeyNotFoundException or OverflowException){
            return new(key,"corrupt",bytes,count,IsCache(key));
        }
        catch(Exception e) when(IsIo(e)){
            bool missing=e is FileNotFoundException or DirectoryNotFoundException or System.ComponentModel.Win32Exception {NativeErrorCode:2 or 3};
            return new(key,missing?"missing":"unavailable",bytes,count,false);
        }
    }

    internal static bool BookmarkAvailable(string path){
        if(path is {Length:2}&&path[1]==':')path+=@"\";
        return FileGuard.IsAbsoluteDrivePath(path)&&LeftoverScanner.IsFixedReadyDrive(path)&&FileGuard.SafeDirectory(path);
    }

    static string Integrity(string directory,string key,JsonElement root,CancellationToken cancel){
        static bool Digest(string s)=>s is {Length:64}&&s.All(char.IsAsciiHexDigit);
        if(key=="vault"){
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items=Path.Combine(directory,"items");
            if(root.GetArrayLength()==0&&!FileGuard.ExistsForRecovery(items))return "valid";
            using var lease=FileGuard.HoldDirectory(items,reportPathErrors:true);
            foreach(var item in root.EnumerateArray()){
                cancel.ThrowIfCancellationRequested();
                string id=item.GetProperty("Id").GetString();
                if(!QuarantineStore.IsSafeEntryId(id)||!ids.Add(id)||item.GetProperty("SizeBytes").GetInt64()<0||
                    item.GetProperty("FileCount").GetInt32()<0)return "corrupt";
                string path=Path.Combine(items,id);
                var attr=File.GetAttributes(FileGuard.NativePath(path));
                if((attr&FileAttributes.ReparsePoint)!=0||attr.HasFlag(FileAttributes.Directory)!=item.GetProperty("IsDirectory").GetBoolean())return "corrupt";
                if(!attr.HasFlag(FileAttributes.Directory)&&new FileInfo(FileGuard.NativePath(path)).Length!=item.GetProperty("SizeBytes").GetInt64())return "corrupt";
            }
            foreach(string path in Directory.EnumerateFileSystemEntries(FileGuard.NativePath(items))){
                cancel.ThrowIfCancellationRequested();
                if(!ids.Contains(Path.GetFileName(path)))return "corrupt";
            }
            return "valid";
        }
        foreach(var pair in root.EnumerateObject()){
            cancel.ThrowIfCancellationRequested();
            var value=pair.Value;
            if(!Guid.TryParseExact(pair.Name,"N",out _))return "corrupt";
            if(key=="relocations"){
                if(!Digest(value.GetProperty("ManifestSha256").GetString())||value.GetProperty("FileCount").GetInt32()<1||
                    value.GetProperty("TotalBytes").GetInt64()<0||value.GetProperty("Stage").GetString() is not ("verified" or "linked" or "committed"))return "corrupt";
                string source=value.GetProperty("SourcePath").GetString();
                if(!FileGuard.IsAbsoluteDrivePath(source)||!LeftoverScanner.IsFixedReadyDrive(source))return "corrupt";
                foreach(string field in new[]{"TargetPath","BackupPath"}){
                    var local=value.GetProperty(field).GetString();
                    if(field=="BackupPath"&&local==null&&value.GetProperty("Stage").GetString()=="committed")continue;
                    if(!FileGuard.IsAbsoluteDrivePath(local)||!LeftoverScanner.IsFixedReadyDrive(local))return "corrupt";
                    using var lease=FileGuard.HoldDirectory(local,reportPathErrors:true);
                }
                using var parent=FileGuard.HoldDirectory(Path.GetDirectoryName(source),reportPathErrors:true);
                if(!FileGuard.TryReadJunctionTarget(source,out var resolved))return FileGuard.PathExists(source)?"corrupt":"missing";
                if(!string.Equals(FileGuard.StripExtendedPrefix(resolved).TrimEnd('\\'),
                    FileGuard.StripExtendedPrefix(value.GetProperty("TargetPath").GetString()).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))return "corrupt";
                continue;
            }
            bool task=key=="tasks";
            var sha=value.GetProperty("Sha").GetString();
            if(!Digest(sha)||!value.GetProperty("Utc").TryGetDateTime(out _))return "corrupt";
            string file=Path.Combine(directory,(task?"task-backup-":"restore-")+pair.Name+(task?".xml":".reg"));
            using var backup=FileGuard.OpenRegularRead(file);
            if(backup.Stream.Length>(task?1048576:131072))return "corrupt";
            var data=new byte[backup.Stream.Length];
            backup.Stream.ReadExactly(data);
            if(!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).Equals(sha,StringComparison.OrdinalIgnoreCase))return "hash-mismatch";
            if(task){
                if(!ValidTaskXml(data,cancel))return "corrupt";
            }else if(data.Length<4||data.Length%2!=0||data[0]!=255||data[1]!=254)return "corrupt";
        }
        return "valid";
    }

    static bool ValidTaskXml(byte[] data,CancellationToken cancel){
        // Exported text is stored in UTF-8 even when schtasks declares UTF-16.
        using var text=new StringReader(new System.Text.UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF'));
        using var xml=System.Xml.XmlReader.Create(text,new(){DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=262144});
        if(xml.MoveToContent()!=System.Xml.XmlNodeType.Element||xml.LocalName!="Task")return false;
        while(xml.Read())cancel.ThrowIfCancellationRequested();
        return true;
    }

    static Row LegacyTasks(string root,Row indexed,CancellationToken cancel){
        if(indexed.State is not ("valid" or "missing")||indexed.State=="missing"&&indexed.Count>0)return indexed;
        int count=indexed.Count;
        long bytes=indexed.Bytes;
        try{
            using var lease=FileGuard.HoldDirectory(root,reportPathErrors:true);
            var ids=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(indexed.State=="valid"){
                using var journal=FileGuard.OpenRegularRead(Path.Combine(root,"task-undo.json"));
                if(journal.Stream.Length>1048576)return indexed with {State="unavailable"};
                using var doc=JsonDocument.Parse(journal.Stream,JsonOptions);
                foreach(var entry in doc.RootElement.EnumerateObject())ids.Add(entry.Name);
            }
            int inspected=0;
            foreach(string path in Directory.EnumerateFiles(FileGuard.NativePath(root),"task-backup-*.xml")){
                cancel.ThrowIfCancellationRequested();
                if(++inspected>2048)return indexed with {State="unavailable"};
                string id=Path.GetFileNameWithoutExtension(path)["task-backup-".Length..];
                if(!Guid.TryParseExact(id,"N",out _)||ids.Contains(id))continue;
                count++;
                using var file=FileGuard.OpenRegularRead(path);
                bytes+=file.Stream.Length;
                if(file.Stream.Length>1048576)return indexed with {State="corrupt",Count=count,Bytes=bytes};
                var data=new byte[file.Stream.Length];
                file.Stream.ReadExactly(data);
                if(!ValidTaskXml(data,cancel))return indexed with {State="corrupt",Count=count,Bytes=bytes};
            }
            return count==indexed.Count?indexed:indexed with {State="legacy-unhashed",Count=count,Bytes=bytes};
        }catch(Exception e) when(e is System.Xml.XmlException or System.Text.DecoderFallbackException or JsonException or InvalidOperationException){
            return indexed with {State="corrupt",Count=count,Bytes=bytes};
        }catch(Exception e) when(IsIo(e)){
            if(count==indexed.Count&&e is FileNotFoundException or DirectoryNotFoundException or System.ComponentModel.Win32Exception {NativeErrorCode:2 or 3})return indexed;
            return indexed with {State="unavailable",Count=count,Bytes=bytes};
        }
    }

    internal static Row[] Inspect(string root,DateTime now,CancellationToken cancel,string settingsFile=null,string healthDir=null){
        var rows=new List<Row>(Known.Length+1);
        foreach(var (key,file,shape,collection) in Known){
            cancel.ThrowIfCancellationRequested();
            if(key=="audit"){
                var (capacity,auditState)=AuditLogStore.Inspect(root);
                rows.Add(new(key,auditState,capacity.Bytes,capacity.Count,false,capacity.Skipped));
                continue;
            }
            string path=key=="settings"&&settingsFile!=null?settingsFile:Path.Combine(key=="health"?healthDir??root:root,file);
            var row=Read(path,key,shape,collection,now,cancel);
            rows.Add(key=="tasks"?LegacyTasks(root,row,cancel):row);
        }
        try{
            var stale=StoredReferences.Inspect(root,"venv");
            rows.Add(new("venv",stale.Length==0?"valid":"stale-reference",0,stale.Length,false));
        }catch(Exception e) when(IsIo(e)||e is InvalidDataException or JsonException){
            rows.Add(new("venv","unavailable",0,0,false));
        }
        string directory=Path.Combine(root,"disk-snapshots");
        long bytes=0;
        int count=0;
        string state="missing";
        try{
            using var lease=FileGuard.HoldDirectory(directory,reportPathErrors:true);
            foreach(var path in Directory.EnumerateFiles(FileGuard.NativePath(directory),"*.json").Take(513)){
                cancel.ThrowIfCancellationRequested();
                if(count==512){state="unavailable";break;}
                var name=Path.GetFileName(path);
                bool history=name.StartsWith("hist-",StringComparison.OrdinalIgnoreCase);
                if(!history&&!name.StartsWith("snap-",StringComparison.OrdinalIgnoreCase))continue;
                var row=Read(path,"disk",history?JsonValueKind.Array:JsonValueKind.Object,null,now);
                bytes+=row.Bytes;
                count++;
                if(state!="corrupt")state=row.State=="corrupt"?"corrupt":
                    state=="unavailable"||row.State!="valid"?"unavailable":"valid";
            }
        }catch(Exception e) when(IsIo(e)){
            if(e is not (FileNotFoundException or DirectoryNotFoundException or System.ComponentModel.Win32Exception {NativeErrorCode:2 or 3}))
                state="unavailable";
        }
        rows.Add(new("disk",state,bytes,count,false));
        return rows.ToArray();
    }

    internal static ScanEntry[] PreviewReset(string root,DateTime now){
        var entries=new List<ScanEntry>(2);
        foreach(var (key,file,shape,collection) in Known){
            if(!IsCache(key))continue;
            string path=Path.Combine(root,file);
            try{
                // Capture before the check so replacement during review fails closed.
                var identity=FileGuard.Capture(path);
                if(Read(path,key,shape,collection,now).Resettable)entries.Add(identity);
            }catch(Exception e) when(IsIo(e)){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
        }
        return entries.ToArray();
    }

    internal static int Reset(string root,ScanEntry[] preview,CancellationToken cancel){
        int count=0;
        foreach(var item in preview){
            cancel.ThrowIfCancellationRequested();
            if(!Known.Any(k=>IsCache(k.Key)&&string.Equals(FileGuard.NormalizePath(Path.Combine(root,k.File)),
                    FileGuard.NormalizePath(item.Path),StringComparison.OrdinalIgnoreCase)))continue;
            try{
                using var file=FileGuard.OpenForQuarantine(item.Path,item,allowReadOnly:false);
                FileGuard.DeleteOpenHandle(file.Handle);
                count++;
            }catch(Exception e) when(IsIo(e)){System.Diagnostics.Debug.WriteLine(e.GetType().Name);}
        }
        return count;
    }
}
