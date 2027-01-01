using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.IO.Enumeration;
using System.Collections.Generic;
using System.Threading;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal static object RuleWire(string id,Filter rule)=>new JObj{["id"]=id,["name"]=rule.Name,["path"]=rule.Path,["mask"]=rule.Mask,["depth"]=rule.Depth,["days"]=rule.Days,["enabled"]=rule.Enabled};
    internal record Filter(string Name,string Path,string Mask,int Days,bool Enabled,int Depth=0);
    readonly HistoryFile<Filter> filters=new(AppSettings.AppDataDirectory(Workflow.Local),"cleanup-filters.json");
    internal static void ValidateFolder(string path,string[] roots=null){
        if(!Path.IsPathFullyQualified(path)||!char.IsAsciiLetter(path[0])||path[1]!=':'||
            Path.TrimEndingDirectorySeparator(path).Length<=3||DevSpace.Protected(path)||
            path.Split('\\').Any(x=>new[]{"Windows","AppData","ProgramData","Program Files","Program Files (x86)",".git","System Volume Information","$Recycle.Bin"}.Contains(x,StringComparer.OrdinalIgnoreCase))||
            !FileGuard.SafeDirectory(path))throw new IOException();
        ProtectedPaths.EnsureDirectoryAllowed(path,roots);
        using var lease=FileGuard.HoldDirectory(path);
    }
    internal static void ValidateFilter(Filter f){
        if(f.Mask is not {Length:>0 and <=64}||SupportDiagnostics.DisplayLine(f.Mask)!=f.Mask||
           SupportDiagnostics.DisplayLine(f.Name)!=f.Name)throw new FormatException();
        var patterns=f.Mask.Split(';');
        if(patterns.Length>9||patterns[0].StartsWith('!')||patterns.Skip(1).Any(x=>!x.StartsWith('!'))||
           patterns.Any(x=>x.TrimStart('!') is "" or "." or ".."||x!=x.Trim()||x.StartsWith("! ",StringComparison.Ordinal)))throw new FormatException();
        if(f.Depth is <0 or >8||f.Name is not {Length:>0 and <=48}||string.IsNullOrWhiteSpace(f.Name)||f.Name.Any(char.IsControl)||
            f.Mask.Any(c=>char.IsControl(c)||"\\/:\"<>|".Contains(c))||
            f.Mask is "." or ".."||f.Days is <1 or >36500)throw new FormatException();
    }
    internal record FilterPlan(Filter Rule, ScanEntry[] Items,long Skipped,bool Limited){
        internal int ExcludedCount {get;init;}
        internal string[] ExcludedExamples {get;init;}=[];
        internal int Count=>Items.Length;
        internal long Bytes=>Items.Sum(x=>x.Length);
    }
    (Guid Id,FilterPlan Plan,long Until)? filterPlan;
    internal static FilterPlan PreviewFilter(Filter f,DateTime now,CancellationToken token,string[] roots=null,Func<string,bool> excluded=null){
        ValidateFilter(f);
        if(!f.Enabled)throw new InvalidOperationException();
        if(roots==null){
            var snapshot=ProtectedPaths.DiscoverVirtualDiskRoots();
            if(!snapshot.Complete)throw new IOException();
            roots=snapshot.Roots;
        }
        var masks=f.Mask.Split(';');
        var exceptions=masks.Skip(1).Select(x=>x[1..]).ToArray();
        int excludedCount=0;
        var excludedExamples=new List<string>();
        var items=new List<ScanEntry>();
        int skipped=0,visited=0;
        var cutoff=now.AddDays(-f.Days);
        bool Walk(string path,int depth){
            ValidateFolder(path,roots);
            if(excluded?.Invoke(path)==true){skipped++;return true;}
            using var lease=FileGuard.HoldDirectory(path);
            foreach(var file in new DirectoryInfo(path).EnumerateFileSystemInfos()){
                token.ThrowIfCancellationRequested();
                if(++visited>20000||items.Count>=500)return false;
                try{
                    var a=file.Attributes;
                    if((a&(FileAttributes.System|FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Hidden))!=0||
                        FileGuard.IsCloud((uint)a)||excluded?.Invoke(file.FullName)==true){skipped++;continue;}
                    if(file is DirectoryInfo){
                        if(depth<f.Depth&&!Walk(file.FullName,depth+1))return false;
                        continue;
                    }
                    if(!FileSystemName.MatchesSimpleExpression(masks[0],file.Name,true)||file.LastWriteTimeUtc>=cutoff)continue;
                    if(Array.Exists(exceptions,x=>FileSystemName.MatchesSimpleExpression(x,file.Name,true))){
                        excludedCount++;
                        if(excludedExamples.Count<25)excludedExamples.Add(Path.GetRelativePath(f.Path,file.FullName));
                        continue;
                    }
                    ProtectedPaths.EnsureFileAllowed(file.FullName,roots);
                    var entry=FileGuard.Capture(file.FullName);
                    using var verified=FileGuard.OpenVerifiedRead(entry,true);
                    if(!entry.HasIdentity||entry.Links!=1||entry.Streams!=StreamState.DefaultOnly||entry.Written>=cutoff||
                        entry.CloudOnly||entry.Directory||entry.Length<0||(a&FileAttributes.ReadOnly)!=0){skipped++;continue;}
                    items.Add(entry);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){skipped++;}
            }
            return true;
        }
        bool complete=Walk(f.Path,0);
        return new(f,items.ToArray(),skipped,!complete){ExcludedCount=excludedCount,ExcludedExamples=excludedExamples.ToArray()};
    }
    internal static int MoveFilter(FilterPlan plan,QuarantineStore store,Func<string,bool> excluded,CancellationToken token,string[] roots=null){
        if(plan.Limited||!plan.Rule.Enabled||plan.Count is <1 or >500)throw new InvalidOperationException();
        int moved=0;
        foreach(var item in plan.Items){
            token.ThrowIfCancellationRequested();
            try{
                var parent=Path.GetDirectoryName(item.Path);
                ValidateFolder(parent,roots);
                if(excluded(item.Path)||excluded(parent))continue;
                using var lease=FileGuard.HoldDirectory(parent);
                string hash;
                using(var file=FileGuard.OpenVerifiedRead(item,true,true))
                    hash=Convert.ToBase64String(SHA256.HashData(file.Stream));
                store.QuarantineFile(item,hash,QuarantineKind.Leftover,token,resolveLockOwner:false);
                moved++;
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){continue;}
        }
        return moved;
    }
    async Task<object> Workspace(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var p=req.Data;
        string S(string key)=>p.GetProperty(key).GetString();
        switch(req.Method){
            case "filters.move":{
                var plan=filterPlan??throw new InvalidOperationException();
                filterPlan=null;
                var batch=plan.Plan;
                if(plan.Id!=p.GetProperty("plan").GetGuid()||plan.Until<=Environment.TickCount64||batch.Limited||
                    !filters.Load().ContainsValue(batch.Rule)||batch.Count==0)throw new InvalidOperationException();
                if(!Ask($"{L.T("Move to Quarantine")} · {batch.Count} · {batch.Bytes:N0} B\n{batch.Rule.Path}\n{L.T("Quarantined · space is freed after permanent deletion")}"))throw new OperationCanceledException();
                var rules=new Exclusions(Workflow.Local,home);
                if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                var moved=await Task.Run(()=>MoveFilter(batch,QuarantineStore.Default(),x=>rules.Matches(x),token),token);
                auditLog.Append("cleanup",moved,0,moved==batch.Count?"ok":"partial",moved>0,"filters");
                return new JObj {["moved"]=moved};
            }
            case "filters.list":case "filters.save":case "filters.remove":case "filters.preview":{
                filterPlan=null;
                var rows=filters.Load();
                if(req.Method!="filters.list"){
                    var id=S("id");
                    var old=id==""?null:rows[id];
                    if(req.Method=="filters.preview"){
                        var rules=new Exclusions(Workflow.Local,home);
                        if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                        var result=await Task.Run(()=>PreviewFilter(old,DateTime.UtcNow,token,null,x=>rules.Matches(x)),token);
                        if(prefs.Privacy)throw new OperationCanceledException();
                        var plan=Guid.NewGuid();
                        filterPlan=(plan,result,Environment.TickCount64+300000);
                        return new JObj {["plan"]=plan,["count"]=result.Count,["bytes"]=result.Bytes,["skipped"]=result.Skipped,["limited"]=result.Limited,
                            ["excludedCount"]=result.ExcludedCount,["excludedExamples"]=result.ExcludedExamples,
                            ["examples"]=result.Items.Select(x=>Path.GetRelativePath(old.Path,x.Path)).ToArray()};
                    }
                    if(req.Method=="filters.remove"){
                        if(old==null||!Ask(L.T("Remove")+" · "+old.Name))throw new OperationCanceledException();
                        rows.Remove(id);
                    }else{
                        if(old==null&&rows.Count>=32)throw new InvalidOperationException();
                        var path=old?.Path??PickRoot()??throw new OperationCanceledException();
                        var f=new Filter(S("name"),path,S("mask"),p.GetProperty("days").GetInt32(),p.GetProperty("enabled").GetBoolean(),p.GetProperty("depth").GetInt32());
                        ValidateFilter(f);
                        if(f.Enabled||old==null)ValidateFolder(path);
                        if(!Ask($"{L.T("Dry run")} · {f.Name}\n{path}\n{f.Mask} · {L.T("Older than (days)")} {f.Days}"))throw new OperationCanceledException();
                        rows[old==null?Guid.NewGuid().ToString("N"):id]=f;
                    }
                    filters.Save(rows);
                }
                return rows.Select(x=>RuleWire(x.Key,x.Value)).ToArray();
            }
            default:throw new FormatException();
        }
    }
}
