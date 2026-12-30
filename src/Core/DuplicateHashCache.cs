using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal sealed class DuplicateHashCache {
    const int MaxEntries=50_000;
    const long MaxFileBytes=8L*1024*1024;
    const int CurrentVersion=1;

    internal sealed record Entry(long Length,long WrittenTicks,long CreatedTicks,string Sha256,long SeenUtcTicks);
    sealed class StoreDto {
        public int Version {get;set;}=CurrentVersion;
        public Dictionary<string,Entry> Entries {get;set;}=new(StringComparer.Ordinal);
    }

    readonly string path;
    readonly ConcurrentDictionary<string,Entry> items=new(StringComparer.Ordinal);
    int dirty;

    internal DuplicateHashCache(string filePath){
        path=filePath;
        Load();
    }

    internal static DuplicateHashCache Default(string localAppData)=>new(Path.Combine(AppSettings.AppDataDirectory(localAppData),"dup-hash-cache.json"));

    internal int Count=>items.Count;

    internal bool TryGet(ScanEntry entry,out string sha256){
        sha256=null;
        if(entry==null||!entry.HasIdentity||!entry.Id.Valid||entry.Length<=0)return false;
        string key=entry.Id.Key;
        if(!items.TryGetValue(key,out var cached)||cached==null||string.IsNullOrEmpty(cached.Sha256))return false;
        if(cached.Length!=entry.Length||cached.WrittenTicks!=entry.Written.Ticks||cached.CreatedTicks!=entry.Created.Ticks)
            return false;
        items[key]=cached with {SeenUtcTicks=DateTime.UtcNow.Ticks};
        sha256=cached.Sha256;
        return true;
    }

    internal void Put(ScanEntry entry,string sha256){
        if(entry==null||!entry.HasIdentity||!entry.Id.Valid||entry.Length<=0||string.IsNullOrEmpty(sha256))return;
        items[entry.Id.Key]=new Entry(entry.Length,entry.Written.Ticks,entry.Created.Ticks,sha256,DateTime.UtcNow.Ticks);
        System.Threading.Interlocked.Exchange(ref dirty,1);
    }

    void Load(){
        if(string.IsNullOrWhiteSpace(path))return;
        try{
            if(!File.Exists(path))return;
            var fi=new FileInfo(path);
            if(fi.Length<=0||fi.Length>MaxFileBytes)return;
            using var verified=FileGuard.OpenRegularRead(path);
            var dto=JsonSerializer.Deserialize<StoreDto>(verified.Stream);
            if(dto==null||dto.Version!=CurrentVersion||dto.Entries==null)return;
            int loaded=0;
            foreach(var kv in dto.Entries){
                if(loaded>=MaxEntries)break;
                if(string.IsNullOrWhiteSpace(kv.Key)||kv.Value==null||kv.Value.Length<=0||string.IsNullOrWhiteSpace(kv.Value.Sha256))continue;
                items[kv.Key]=kv.Value;
                loaded++;
            }
        }catch(Exception ex){
            Debug.WriteLine("DuplicateHashCache.Load: "+ex.GetType().Name);
        }
    }

    internal void Save(){
        if(string.IsNullOrWhiteSpace(path)||System.Threading.Interlocked.Exchange(ref dirty,0)==0)return;
        try{
            string dir=Path.GetDirectoryName(path);
            if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
            Dictionary<string,Entry> snapshot;
            if(items.Count<=MaxEntries){
                snapshot=new Dictionary<string,Entry>(items,StringComparer.Ordinal);
            }else{
                snapshot=items.OrderByDescending(kv=>kv.Value.SeenUtcTicks).Take(MaxEntries)
                    .ToDictionary(kv=>kv.Key,kv=>kv.Value,StringComparer.Ordinal);
            }
            var dto=new StoreDto{Version=CurrentVersion,Entries=snapshot};
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(dto));
            File.Move(temp,path,overwrite:true);
        }catch(Exception ex){
            Debug.WriteLine("DuplicateHashCache.Save: "+ex.GetType().Name);
        }
    }
}
