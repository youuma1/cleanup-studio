using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;

namespace CleanupStudio;

internal sealed class SweeperItem {
    internal ScanEntry Expected;
    internal Guid Id {get;set;}=Guid.NewGuid();
    internal string Name {get;set;}
    internal string Path {get;set;}
    internal string Match;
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

    static string Product(string name)=>Regex.Replace(name.ToLowerInvariant(),@"[\s._()-]+"," ").Trim();
    static string Arch(string name)=>Regex.Match(name,@"(?i)(?<![a-z0-9])(arm64|x64|x86|64[- ]bit|32[- ]bit)(?![a-z0-9])").Value
        .ToLowerInvariant().Replace("64-bit","x64").Replace("32-bit","x86").Replace("64 bit","x64").Replace("32 bit","x86");
    static string Family(string name)=>Product(Regex.Replace(name,@"(?i)(?<![a-z0-9])(installer|setup|arm64|x64|x86|64[- ]bit|32[- ]bit)(?![a-z0-9])"," "));
    internal static void MatchInstalled(IEnumerable<SweeperItem> items,InstalledAppEntry[] apps){
        var index=apps.Where(a=>a.DisplayName is {Length:>=3 and <=256}).ToLookup(a=>Family(a.DisplayName));
        foreach(var item in items){
            item.Match=null;
            if(item.Category!="installer"&&item.Extension!=".zip")continue;
            string name=Path.GetFileNameWithoutExtension(item.Name);
            var versions=Regex.Matches(name,@"(?i)(?<![a-z0-9])v?(\d+(?:\.\d+){1,3})(?![a-z0-9])");
            if(versions.Count!=1||!Version.TryParse(versions[0].Groups[1].Value,out var candidate))continue;
            string family=Family(name.Remove(versions[0].Index,versions[0].Length));
            if(family.Length<3)continue;
            var hits=index[family].Take(2).ToArray();
            if(hits.Length!=1||!Version.TryParse(hits[0].DisplayVersion,out var installed))continue;
            string arch=Arch(name),other=Arch(hits[0].DisplayName);
            if(arch!=""&&arch!=other)continue;
            static Version Normalize(Version v)=>new(v.Major,v.Minor,Math.Max(0,v.Build),Math.Max(0,v.Revision));
            item.Match=Normalize(installed)>=Normalize(candidate)?"current":"older";
        }
    }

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
