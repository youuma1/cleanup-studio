using JObj = System.Collections.Generic.Dictionary<string, object>;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace CleanupStudio;

internal static class SnapshotCli {
    internal static int Run(
        string[] args,
        string snapshotRoot=null,
        bool defaultPrivacy=false,
        AiRadarOptions aiOptionsOverride=null,
        Func<string,DiskScanResult> diskScannerOverride=null,
        string[] aiFolders=null){
        if(args.Length<2){
            Console.Error.WriteLine("Missing --snapshot subcommand (scan|diff|ai-report).");
            return 2;
        }
        string sub=args[1];
        if(sub is not ("scan" or "diff" or "ai-report")){
            Console.Error.WriteLine("Unknown --snapshot subcommand. Expected: scan, diff, or ai-report.");
            return 2;
        }

        string format="json",outputPath=null,rootArg=null,aArg=null,bArg=null;
        bool redact=defaultPrivacy,silent=false;
        int top=15;

        for(int i=2;i<args.Length;i++){
            switch(args[i]){
                case "--format":
                    if(++i>=args.Length){Console.Error.WriteLine("Missing value for --format.");return 2;}
                    format=args[i].ToLowerInvariant();
                    break;
                case "--output":
                    if(!Cli.ReadOutput(args,ref i,ref outputPath)){
                        Console.Error.WriteLine("Expected a single --output path.");return 2;
                    }
                    break;
                case "--root":
                    if(++i>=args.Length){Console.Error.WriteLine("Missing value for --root.");return 2;}
                    rootArg=args[i];
                    break;
                case "--a":
                    if(++i>=args.Length){Console.Error.WriteLine("Missing value for --a.");return 2;}
                    aArg=args[i];
                    break;
                case "--b":
                    if(++i>=args.Length){Console.Error.WriteLine("Missing value for --b.");return 2;}
                    bArg=args[i];
                    break;
                case "--top":
                    if(++i>=args.Length||!int.TryParse(args[i],NumberStyles.Integer,CultureInfo.InvariantCulture,out top)||top is <1 or >100){
                        Console.Error.WriteLine("Invalid value for --top (expected integer 1..100).");
                        return 2;
                    }
                    break;
                case "--redact":
                case "--privacy":
                    redact=true;
                    break;
                case "--silent":
                    silent=true;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown option for --snapshot {sub}.");
                    return 2;
            }
        }

        if(format is not ("json" or "markdown")){
            Console.Error.WriteLine("Unsupported --format. Expected: json or markdown.");
            return 2;
        }
        if(sub=="diff"&&(string.IsNullOrWhiteSpace(aArg)||string.IsNullOrWhiteSpace(bArg))){
            Console.Error.WriteLine("--snapshot diff requires both --a <id|name> and --b <id|name>.");
            return 2;
        }
        if(sub!="diff"&&(!string.IsNullOrEmpty(aArg)||!string.IsNullOrEmpty(bArg))){
            Console.Error.WriteLine("--a and --b are only valid with --snapshot diff.");
            return 2;
        }
        if(sub=="ai-report"&&!string.IsNullOrEmpty(rootArg)){
            Console.Error.WriteLine("--root is not valid with --snapshot ai-report.");
            return 2;
        }

        string effectiveRoot=rootArg??Path.GetPathRoot(Environment.SystemDirectory);
        string ext=format=="json"?".json":".md";
        string body;

        try{
            switch(sub){
                case "scan":
                    if(string.IsNullOrWhiteSpace(effectiveRoot)||!Directory.Exists(effectiveRoot)){
                        Console.Error.WriteLine("Target root directory does not exist.");
                        return 2;
                    }
                    string normRoot=NormalizeRoot(effectiveRoot);
                    var scan=diskScannerOverride!=null
                        ?diskScannerOverride(normRoot)
                        :DiskAnalyzer.Analyze(normRoot,CancellationToken.None,null,null,
                            Path.Combine(AppSettings.AppDataDirectory(snapshotRoot??Workflow.Local),"disk-snapshots"),
                            DiskAnalyzer.DefaultSnapshotMinBytes,top,DiskAnalyzer.DefaultSnapshotFolderLimit,DiskAnalyzer.DefaultMaxSnapshots);
                    if(scan.Totals.RootUnavailable){
                        Console.Error.WriteLine("Target root directory is unavailable.");
                        return 1;
                    }
                    body=format=="json"?FormatScanJson(scan,top,redact):FormatScanMarkdown(scan,top,redact);
                    break;
                case "diff":{
                    if(string.IsNullOrWhiteSpace(effectiveRoot)){
                        Console.Error.WriteLine("Invalid --root path.");
                        return 2;
                    }
                    string diffRoot=NormalizeRoot(effectiveRoot);
                    string profile=snapshotRoot??Workflow.Local;
                    NamedSnapshots store;
                    try{store=new NamedSnapshots(profile,diffRoot);}
                    catch(Exception ex){
                        Console.Error.WriteLine($"Snapshot storage unavailable: {ex.GetType().Name}.");
                        return 3;
                    }
                    SnapshotHeader[] list;
                    try{list=store.List();}
                    catch(Exception ex){
                        Console.Error.WriteLine($"Snapshot storage unavailable: {ex.GetType().Name}.");
                        return 3;
                    }
                    if(!TryResolveSnapshot(list,aArg,"--a",out var snapA))return 2;
                    if(!TryResolveSnapshot(list,bArg,"--b",out var snapB))return 2;
                    var diff=store.Compare(snapA.Id,snapB.Id);
                    body=format=="json"?FormatDiffJson(diffRoot,snapA,snapB,diff,top,redact):FormatDiffMarkdown(diffRoot,snapA,snapB,diff,top,redact);
                    break;
                }
                case "ai-report":{
                    var ai=aiOptionsOverride!=null
                        ?AiRadar.Scan(aiOptionsOverride,CancellationToken.None)
                        :AiRadar.ScanDefault(aiFolders??[],CancellationToken.None);
                    body=format=="json"?FormatAiJson(ai,redact):FormatAiMarkdown(ai,redact);
                    break;
                }
                default:
                    return 2;
            }

            if(!string.IsNullOrEmpty(outputPath)){
                FileGuard.WriteNewText(Path.GetFullPath(outputPath),ext,body);
                return 0;
            }
            if(!silent)Console.WriteLine(body);
            return 0;
        }catch(UnauthorizedAccessException){
            Console.Error.WriteLine("Access denied.");
            return 1;
        }catch(IOException ex){
            Console.Error.WriteLine(redact?"Snapshot I/O error.":$"I/O error: {ex.Message}");
            return 1;
        }catch(Exception ex){
            Console.Error.WriteLine($"Error: {ex.GetType().Name}");
            return 1;
        }
    }

    internal static string NormalizeRoot(string path){
        string full=FileGuard.StripExtendedPrefix(Path.GetFullPath(path));
        string root=Path.GetPathRoot(full);
        if(!string.IsNullOrEmpty(root)&&string.Equals(full.TrimEnd('\\'),root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))
            return root.TrimEnd('\\')+"\\";
        return full.TrimEnd('\\');
    }

    static bool TryResolveSnapshot(SnapshotHeader[] list,string query,string flag,out SnapshotHeader match){
        match=null;
        if(Guid.TryParse(query,out var id)){
            match=list.FirstOrDefault(x=>x.Id==id);
            if(match!=null)return true;
            Console.Error.WriteLine($"No snapshot found for {flag} by id.");
            return false;
        }
        var matches=list.Where(x=>string.Equals(x.Name,query,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length==1){match=matches[0];return true;}
        if(matches.Length==0){
            Console.Error.WriteLine($"No snapshot found for {flag} by name.");
            return false;
        }
        Console.Error.WriteLine($"Ambiguous snapshot name for {flag}: matches {matches.Length} snapshots. Pass a snapshot GUID instead.");
        return false;
    }

    static string MaskFolder(string path,int index,bool redact)=>redact?$"Folder #{index+1}":path;
    static string MaskRoot(string path,bool redact)=>redact?"••••":path;
    static string MaskSnapName(SnapshotHeader h,bool redact)=>redact?$"Snapshot {h.Id.ToString("N")[..8]}":h.Name;
    static string MaskAiName(AiRadarItem item,int index,bool redact)=>redact?$"{(item.Kind=="model"?"Model":"Item")} #{index+1}":item.Name;

    static string FormatScanJson(DiskScanResult scan,int top,bool redact){
        var topFolders=(scan.Root?.Children??[])
            .OrderByDescending(c=>c.TotalBytes)
            .Take(top)
            .Select((c,i)=>new JObj{
                ["name"]=redact?$"Folder #{i+1}":c.Name,
                ["path"]=MaskFolder(c.FullPath,i,redact),
                ["bytes"]=c.TotalBytes,
                ["files"]=c.FileCount
            }).ToArray();
        var topFiles=(scan.TopFiles??[])
            .OrderByDescending(f=>f.SizeBytes)
            .Take(top)
            .Select((f,i)=>new JObj{
                ["name"]=redact?$"File #{i+1}":f.Name,
                ["path"]=redact?$"File #{i+1}":f.FullPath,
                ["bytes"]=f.SizeBytes,
                ["lastWriteUtc"]=f.LastWriteUtc
            }).ToArray();
        string json=JsonSerializer.Serialize(new JObj{
            ["schemaVersion"]=2,
            ["mode"]="snapshot.scan",
            ["redacted"]=redact,
            ["rootPath"]=scan.RootPath,
            ["totalBytes"]=scan.Root?.TotalBytes??0,
            ["fileCount"]=scan.Root?.FileCount??0,
            ["directoryCount"]=scan.Root?.DirectoryCount??0,
            ["topFolders"]=topFolders,
            ["topFiles"]=topFiles
        });
        return redact?PrivacyPolicy.FilterJson(json):json;
    }

    static string FormatScanMarkdown(DiskScanResult scan,int top,bool redact){
        var sb=new StringBuilder();
        sb.AppendLine("# Cleanup Studio - Disk Scan");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Root: `{EscapeMd(MaskRoot(scan.RootPath,redact))}`");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Total: **{FormatSize(scan.Root?.TotalBytes??0)}** ({(scan.Root?.FileCount??0).ToString(CultureInfo.InvariantCulture)} files)");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Redacted: {(redact?"yes":"no")}");
        sb.AppendLine();
        sb.AppendLine("## Top Folders");
        sb.AppendLine();
        sb.AppendLine("| Folder | Size | Files |");
        sb.AppendLine("| --- | ---: | ---: |");
        var folders=(scan.Root?.Children??[]).OrderByDescending(c=>c.TotalBytes).Take(top).ToArray();
        for(int i=0;i<folders.Length;i++){
            var c=folders[i];
            sb.AppendLine(CultureInfo.InvariantCulture,$"| `{EscapeMd(MaskFolder(c.FullPath,i,redact))}` | {FormatSize(c.TotalBytes)} | {c.FileCount.ToString(CultureInfo.InvariantCulture)} |");
        }
        if((scan.TopFiles?.Count??0)>0){
            sb.AppendLine();
            sb.AppendLine("## Largest Files");
            sb.AppendLine();
            sb.AppendLine("| File | Size |");
            sb.AppendLine("| --- | ---: |");
            var files=scan.TopFiles.OrderByDescending(f=>f.SizeBytes).Take(top).ToArray();
            for(int i=0;i<files.Length;i++){
                var f=files[i];
                string label=redact?$"File #{i+1}":f.FullPath;
                sb.AppendLine(CultureInfo.InvariantCulture,$"| `{EscapeMd(label)}` | {FormatSize(f.SizeBytes)} |");
            }
        }
        return sb.ToString();
    }

    static string FormatDiffJson(string root,SnapshotHeader a,SnapshotHeader b,SnapshotDiff diff,int top,bool redact){
        var changes=diff.Changes.Take(top).Select((c,i)=>new JObj{
            ["path"]=MaskFolder(c.Path,i,redact),
            ["deltaBytes"]=c.Delta,
            ["added"]=c.Added,
            ["removed"]=c.Removed
        }).ToArray();
        string json=JsonSerializer.Serialize(new JObj{
            ["schemaVersion"]=2,
            ["mode"]="snapshot.diff",
            ["redacted"]=redact,
            ["rootPath"]=root,
            ["from"]=new JObj{["id"]=a.Id,["name"]=MaskSnapName(a,redact),["dateUtc"]=a.Date,["bytes"]=a.Bytes},
            ["to"]=new JObj{["id"]=b.Id,["name"]=MaskSnapName(b,redact),["dateUtc"]=b.Date,["bytes"]=b.Bytes},
            ["deltaBytes"]=diff.Delta,
            ["changeCount"]=diff.Changes.Length,
            ["changes"]=changes
        });
        return redact?PrivacyPolicy.FilterJson(json):json;
    }

    static string FormatDiffMarkdown(string root,SnapshotHeader a,SnapshotHeader b,SnapshotDiff diff,int top,bool redact){
        var sb=new StringBuilder();
        sb.AppendLine("# Cleanup Studio - Snapshot Diff");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Root: `{EscapeMd(MaskRoot(root,redact))}`");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- From: `{EscapeMd(MaskSnapName(a,redact))}` ({a.Date:u}, {FormatSize(a.Bytes)})");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- To: `{EscapeMd(MaskSnapName(b,redact))}` ({b.Date:u}, {FormatSize(b.Bytes)})");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Delta: **{(diff.Delta>=0?"+":"")}{FormatSize(diff.Delta)}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Redacted: {(redact?"yes":"no")}");
        sb.AppendLine();
        sb.AppendLine("| Path | Delta | Status |");
        sb.AppendLine("| --- | ---: | --- |");
        var changes=diff.Changes.Take(top).ToArray();
        for(int i=0;i<changes.Length;i++){
            var c=changes[i];
            string status=c.Added?"added":c.Removed?"removed":c.Delta>0?"grew":"shrank";
            sb.AppendLine(CultureInfo.InvariantCulture,$"| `{EscapeMd(MaskFolder(c.Path,i,redact))}` | {(c.Delta>=0?"+":"")}{FormatSize(c.Delta)} | {status} |");
        }
        return sb.ToString();
    }

    static string FormatAiJson(AiRadarResult ai,bool redact){
        var sharedNodes=ai.BlobGraph?.SharedOrLinkedNodes()??[];
        var items=ai.Items.Select((x,i)=>new JObj{
            ["id"]=x.Id,
            ["platform"]=x.Platform,
            ["kind"]=x.Kind,
            ["format"]=x.Format,
            ["name"]=MaskAiName(x,i,redact),
            ["path"]=redact?"••••":x.Path,
            ["relation"]=x.RelationKind,
            ["logicalBytes"]=x.LogicalBytes,
            ["uniqueBytes"]=x.UniqueBytes,
            ["exclusiveBytes"]=x.ExclusiveBytes,
            ["sharedBlobs"]=x.SharedBlobCount,
            ["files"]=x.IsDirectory?0:1+(x.Blocks?.Length??0),
            ["otherModelRefs"]=x.OtherModelRefs,
            ["linked"]=x.Linked,
            ["reviewable"]=x.Reviewable,
            ["safeReclaimSingleBytes"]=ai.BlobGraph?.EstimateReclaimable([x.Id])??0
        }).ToArray();
        var sharedGraph=sharedNodes.Select((b,i)=>new JObj{
            ["key"]=$"blob-{i+1}",
            ["bytes"]=b.Bytes,
            ["linkCount"]=b.LinkCount,
            ["externalLinks"]=b.ExternalLinkCount,
            ["relation"]=b.RelationKind,
            ["modelIds"]=b.ModelIds
        }).ToArray();
        string json=JsonSerializer.Serialize(new JObj{
            ["schemaVersion"]=2,
            ["mode"]="snapshot.ai-report",
            ["redacted"]=redact,
            ["totalModels"]=ai.TotalModels,
            ["logicalBytes"]=ai.LogicalBytes,
            ["totalBytes"]=ai.TotalBytes,
            ["sharedBytes"]=ai.SharedBytes,
            ["duplicateBytes"]=ai.DuplicateBytes,
            ["duplicateGroupCount"]=ai.DuplicateGroupCount,
            ["crossEcosystemDuplicateGroups"]=ai.CrossEcosystemDuplicateGroups,
            ["skipped"]=ai.Skipped,
            ["errors"]=ai.Errors,
            ["activeProcesses"]=ai.ActiveProcesses,
            ["items"]=items,
            ["sharedBlobs"]=sharedGraph
        });
        return redact?PrivacyPolicy.FilterJson(json):json;
    }

    static string FormatAiMarkdown(AiRadarResult ai,bool redact){
        var sb=new StringBuilder();
        sb.AppendLine("# Cleanup Studio - AI Radar Report");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Models: **{ai.TotalModels}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Logical size: **{FormatSize(ai.LogicalBytes)}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Unique on disk: **{FormatSize(ai.TotalBytes)}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Shared / linked: **{FormatSize(ai.SharedBytes)}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Confirmed duplicate reclaimable: **{FormatSize(ai.DuplicateBytes)}**");
        sb.AppendLine(CultureInfo.InvariantCulture,$"- Redacted: {(redact?"yes":"no")}");
        sb.AppendLine();
        sb.AppendLine("| Platform | Model | Relation | Logical | Exclusive | Other Refs | Safe Single Reclaim |");
        sb.AppendLine("| --- | --- | --- | ---: | ---: | ---: | ---: |");
        for(int i=0;i<ai.Items.Count;i++){
            var x=ai.Items[i];
            long single=ai.BlobGraph?.EstimateReclaimable([x.Id])??0;
            sb.AppendLine(CultureInfo.InvariantCulture,$"| {EscapeMd(x.Platform)} | `{EscapeMd(MaskAiName(x,i,redact))}` | {x.RelationKind} | {FormatSize(x.LogicalBytes)} | {FormatSize(x.ExclusiveBytes)} | {x.OtherModelRefs} | {FormatSize(single)} |");
        }
        return sb.ToString();
    }

    static string EscapeMd(string value)=>(value??"").Replace("|","\\|").Replace("`","'").Replace("\r"," ").Replace("\n"," ");

    static string FormatSize(long bytes){
        bool neg=bytes<0;
        double v=Math.Abs((double)bytes);
        string[] units=["B","KiB","MiB","GiB","TiB"];
        int u=0;
        while(v>=1024&&u<units.Length-1){v/=1024;u++;}
        string formatted=u==0?((long)v).ToString(CultureInfo.InvariantCulture):v.ToString("0.00",CultureInfo.InvariantCulture);
        return (neg?"-":"")+formatted+" "+units[u];
    }
}
