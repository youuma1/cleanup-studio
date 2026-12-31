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
        ("registry","registry-undo.json",JsonValueKind.Object,null),
        ("relocations","ai-relocations.json",JsonValueKind.Object,null),
        ("updates","update-center-cache.json",JsonValueKind.Object,"Sources"),
        ("duplicates","dup-hash-cache.json",JsonValueKind.Object,"Entries"),
        ("vault",@"Quarantine\manifest.json",JsonValueKind.Object,"Entries")
    ];

    internal sealed record Row(
        [property:JsonPropertyName("key")] string Key,
        [property:JsonPropertyName("state")] string State,
        [property:JsonPropertyName("bytes")] long Bytes,
        [property:JsonPropertyName("count")] int Count,
        [property:JsonPropertyName("resettable")] bool Resettable);

    static bool IsCache(string key)=>key is "updates" or "duplicates";
    static bool IsIo(Exception e)=>e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    static Row Read(string path,string key,JsonValueKind shape,string collection,DateTime now){
        long bytes=0;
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
            if(collection!=null&&(!root.TryGetProperty(collection,out root)||root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)))
                return new(key,"corrupt",bytes,0,IsCache(key));
            int count=root.ValueKind==JsonValueKind.Array?root.GetArrayLength():root.EnumerateObject().Count();
            if(key=="vault"){
                // Manifest accounting only. Never open quarantined payloads.
                if(root.ValueKind!=JsonValueKind.Array)return new(key,"corrupt",bytes,0,false);
                foreach(var entry in root.EnumerateArray())
                    if(entry.ValueKind==JsonValueKind.Object&&entry.TryGetProperty("SizeBytes",out var size)&&
                        size.ValueKind==JsonValueKind.Number&&size.TryGetInt64(out long n)&&n>=0&&bytes<=long.MaxValue-n)bytes+=n;
            }
            return new(key,"valid",bytes,count,IsCache(key)&&File.GetLastWriteTimeUtc(file.Stream.SafeFileHandle)<now.AddDays(-1));
        }catch(JsonException){return new(key,"corrupt",bytes,0,IsCache(key));}
        catch(Exception e) when(IsIo(e)){
            bool missing=e is FileNotFoundException or DirectoryNotFoundException or System.ComponentModel.Win32Exception {NativeErrorCode:2 or 3};
            return new(key,missing?"missing":"unavailable",bytes,0,false);
        }
    }

    internal static Row[] Inspect(string root,DateTime now,CancellationToken cancel,string settingsFile=null,string healthDir=null){
        var rows=new List<Row>(Known.Length+1);
        foreach(var (key,file,shape,collection) in Known){
            cancel.ThrowIfCancellationRequested();
            string path=key=="settings"&&settingsFile!=null?settingsFile:Path.Combine(key=="health"?healthDir??root:root,file);
            rows.Add(Read(path,key,shape,collection,now));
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
            }catch(Exception e) when(IsIo(e)){}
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
            }catch(Exception e) when(IsIo(e)){}
        }
        return count;
    }
}
