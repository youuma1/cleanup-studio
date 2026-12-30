using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CleanupStudio;

internal sealed class SweeperItem {
    internal ScanEntry Expected;
    internal Guid Id {get;set;}=Guid.NewGuid();
    internal string Name {get;set;}
    internal string Path {get;set;}
    internal string Extension {get;set;}
    internal string Category {get;set;} // "installer" | "image" | "archive"
    internal long SizeBytes {get;set;}
    internal DateTime LastWriteUtc {get;set;}
    internal int AgeDays {get;set;}
}

internal sealed class SweeperScanResult {
    internal string Folder {get;set;}
    internal List<SweeperItem> Items {get;set;}=new();
    internal long InspectedBytes;
    internal long TotalBytes {get;set;}
    internal long Skipped {get;set;}
    internal long Errors {get;set;}
}

internal sealed record SweeperOutcome(long FreedBytes,int QuarantinedCount,int Skipped);

internal static class DownloadsSweeper {
    internal const int DefaultMinAgeDays=30;
    internal const int DefaultMinSizeMiB=50;

    static readonly Dictionary<string,string> AllowedExtensions=new(StringComparer.OrdinalIgnoreCase){
        [".exe"]="installer",
        [".msi"]="installer",
        [".msix"]="installer",
        [".msixbundle"]="installer",
        [".appx"]="installer",
        [".appxbundle"]="installer",
        [".iso"]="image",
        [".img"]="image",
        [".zip"]="archive",
        [".7z"]="archive",
        [".rar"]="archive",
        [".tar"]="archive",
        [".gz"]="archive",
        [".tgz"]="archive",
        [".xz"]="archive",
        [".bz2"]="archive",
        [".zst"]="archive"
    };

    internal static bool IsAllowedExtension(string fileName){
        if(string.IsNullOrWhiteSpace(fileName))return false;
        string ext=Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext)&&AllowedExtensions.ContainsKey(ext);
    }

    internal static SweeperScanResult Scan(
        string downloadsFolder,
        int minAgeDays,
        long minSizeBytes,
        Func<string,bool> excluded,
        CancellationToken token,
        DateTime? utcNowOverride=null){
        token.ThrowIfCancellationRequested();
        var result=new SweeperScanResult{Folder=downloadsFolder??""};
        if(string.IsNullOrWhiteSpace(downloadsFolder)||!Directory.Exists(downloadsFolder))return result;
        if(!FileGuard.SafeDirectory(downloadsFolder)){result.Skipped++;return result;}

        DateTime now=utcNowOverride??DateTime.UtcNow;
        int safeDays=Math.Max(0,Math.Min(3650,minAgeDays));
        long safeMinBytes=Math.Max(1,minSizeBytes);
        var totals=new ScanTotals();

        foreach(var entry in FastScanner.Walk(downloadsFolder,totals,token,false,false,DateTime.MinValue,false)){
            token.ThrowIfCancellationRequested();
            if(entry.Directory)continue;
            result.InspectedBytes+=entry.Length;
            string ext=Path.GetExtension(entry.Name);
            if(string.IsNullOrEmpty(ext)||!AllowedExtensions.TryGetValue(ext,out var category))continue;
            if(entry.Length<safeMinBytes)continue;
            int ageDays=Math.Max(0,(int)Math.Floor((now-entry.Written).TotalDays));
            if(ageDays<safeDays)continue;
            if(excluded!=null&&excluded(entry.Path)){result.Skipped++;continue;}

            result.Items.Add(new SweeperItem{
                Name=entry.Name,
                Expected=entry,Path=entry.Path,
                Extension=ext.ToLowerInvariant(),
                Category=category,
                SizeBytes=entry.Length,
                LastWriteUtc=entry.Written,
                AgeDays=ageDays
            });
        }

        result.Skipped+=totals.Skipped;
        result.Errors+=totals.Errors;
        result.Items.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
        result.TotalBytes=result.Items.Sum(x=>x.SizeBytes);
        return result;
    }

    internal static SweeperOutcome QuarantineSelected(
        SweeperItem[] selected,
        Exclusions rules,
        QuarantineStore store,
        CancellationToken token,
        Action<int,int,long,long,string> onProgress=null){
        if(selected==null||selected.Length==0)return new(0,0,0);
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException("Exclusions unavailable.");
        long freed=0;
        long totalPlanned=selected.Sum(x=>x.SizeBytes);
        int doneItems=0;
        int moved=0;
        int skipped=0;
        long lastReportTick=0;
        void Report(string label,long currentBytes,bool force=false){
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(!force&&now-lastReportTick<120)return;
            lastReportTick=now;
            onProgress(doneItems,selected.Length,currentBytes,totalPlanned,label);
        }

        using var batch=store.BeginBatch();
        foreach(var item in selected){
            token.ThrowIfCancellationRequested();
            Report(item.Name,freed,force:true);
            if(!IsAllowedExtension(item.Path)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            string path=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(item.Path));
            if(!File.Exists(FileGuard.NativePath(path))||rules.Matches(path)){skipped++;doneItems++;Report(item.Name,freed,force:true);continue;}
            long baseBytes=freed;
            var rec=store.QuarantineFile(item.Expected,null,QuarantineKind.Downloads,token,onBytesProgress:(copied,_)=>Report(item.Name,baseBytes+copied));
            freed+=rec.SizeBytes;
            moved++;
            doneItems++;
            Report(item.Name,freed,force:true);
        }
        return new(freed,moved,skipped);
    }
}
