using System.IO.Enumeration;
using System.Collections.Generic;
using System.Threading;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal record Filter(string Name,string Path,string Mask,int Days,bool Enabled);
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
        if(f.Name is not {Length:>0 and <=48}||string.IsNullOrWhiteSpace(f.Name)||f.Name.Any(char.IsControl)||
            f.Mask is not {Length:>0 and <=64}||f.Mask.Any(c=>char.IsControl(c)||"\\/:\"<>|".Contains(c))||
            f.Mask is "." or ".."||f.Days is <1 or >36500)throw new FormatException();
    }
    internal static (long Count,long Bytes,long Skipped,string[] Examples) PreviewFilter(Filter f,DateTime now,CancellationToken token,string[] roots=null){
        ValidateFilter(f);
        if(!f.Enabled)throw new InvalidOperationException();
        ValidateFolder(f.Path,roots);
        using var lease=FileGuard.HoldDirectory(f.Path);
        var examples=new List<string>();
        long count=0,bytes=0,skipped=0;
        var cutoff=now.AddDays(-f.Days);
        foreach(var file in new DirectoryInfo(f.Path).EnumerateFiles()){
            token.ThrowIfCancellationRequested();
            if(!FileSystemName.MatchesSimpleExpression(f.Mask,file.Name,true))continue;
            try{
                if((file.Attributes&(FileAttributes.System|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0||
                    ProtectedPaths.IsVirtualDiskPath(file.FullName)){skipped++;continue;}
                if(file.LastWriteTimeUtc>=cutoff)continue;
                var entry=FileGuard.Capture(file.FullName);
                if(entry.Written>=cutoff||entry.CloudOnly){skipped++;continue;}
                count++;bytes+=entry.Length;
                if(examples.Count<12)examples.Add(file.Name);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){skipped++;}
        }
        return(count,bytes,skipped,examples.ToArray());
    }
    async Task<object> Workspace(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var p=req.Data;
        string S(string key)=>p.GetProperty(key).GetString();
        switch(req.Method){
            case "filters.list":case "filters.save":case "filters.remove":case "filters.preview":{
                var rows=filters.Load();
                if(req.Method!="filters.list"){
                    var id=S("id");
                    var old=id==""?null:rows[id];
                    if(req.Method=="filters.preview"){
                        var result=await Task.Run(()=>PreviewFilter(old,DateTime.UtcNow,token),token);
                        return new {count=result.Count,bytes=result.Bytes,skipped=result.Skipped,examples=prefs.Privacy?[]:result.Examples};
                    }
                    if(req.Method=="filters.remove"){
                        if(old==null||!Ask(L.T("Remove")+" · "+old.Name))throw new OperationCanceledException();
                        rows.Remove(id);
                    }else{
                        if(old==null&&rows.Count>=32)throw new InvalidOperationException();
                        var path=old?.Path??PickRoot()??throw new OperationCanceledException();
                        var f=new Filter(S("name"),path,S("mask"),p.GetProperty("days").GetInt32(),p.GetProperty("enabled").GetBoolean());
                        ValidateFilter(f);
                        if(f.Enabled||old==null)ValidateFolder(path);
                        if(!Ask($"{L.T("Dry run")} · {f.Name}\n{path}\n{f.Mask} · {L.T("Older than (days)")} {f.Days}"))throw new OperationCanceledException();
                        rows[old==null?Guid.NewGuid().ToString("N"):id]=f;
                    }
                    filters.Save(rows);
                }
                return rows.Select(x=>new {id=x.Key,name=x.Value.Name,path=x.Value.Path,mask=x.Value.Mask,days=x.Value.Days,enabled=x.Value.Enabled}).ToArray();
            }
            default:throw new FormatException();
        }
    }
}
