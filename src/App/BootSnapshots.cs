using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal record BootEntry(string Key,string Name,string Source,string Digest,bool Enabled);
    static string Digest(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    internal static BootEntry BootRow(StartupItem x)=>new(
        Digest(new JObj{["Source"]=x.Source,["Location"]=x.Location,["ApprovedValueName"]=x.ApprovedValueName,["Name"]=x.Name}),x.Name,x.Source.ToString(),Identity(x),x.Enabled);

    static IEnumerable<BootEntry> Services(CancellationToken token){
        using var rootKey=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services")??throw new IOException();
        foreach(var name in rootKey.GetSubKeyNames()){
            token.ThrowIfCancellationRequested();
            using var k=rootKey.OpenSubKey(name);
            if(k?.GetValue("Type") is not int type||(type&48)==0||k.GetValue("Start") is not int start||
                k.GetValue("ImagePath") is not string command)continue;
            string exe=StartupManager.ExtractExecutablePath(command);
            if(!Path.IsPathFullyQualified(exe)||ProtectedPaths.IsUnderRoot(exe,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))continue;
            yield return new(Digest(new JObj{["service"]=name}),name,"Service",Digest(new JObj{["command"]=command,["start"]=start,["delay"]=k.GetValue("DelayedAutoStart")}),start==2);
        }
    }
    internal sealed record BootChange(string name,string source,bool? before,bool? after,string change);
    internal sealed record BootTimelineRow(string date,bool pinned,int added,int removed,int changed);

    internal static BootTimelineRow[] BootTimeline(Dictionary<string,BootEntry[]> log){
        BootEntry[] previous=null;
        var rows=new List<BootTimelineRow>();
        foreach(var pair in log.OrderBy(x=>x.Key.TrimStart('!'),StringComparer.Ordinal)){
            string date=pair.Key.TrimStart('!');
            if(!DateTime.TryParseExact(date,"O",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,out _))continue;
            var diff=previous==null?[]:BootDiff(previous,pair.Value);
            rows.Add(new(date,pair.Key.StartsWith('!'),diff.Count(r=>r.change=="New"),
                diff.Count(r=>r.change=="Removed"),diff.Count(r=>r.change=="Changed")));
            previous=pair.Value;
        }
        return rows.ToArray();
    }

    internal static string ExportBootDiff(BootChange[] changes,bool markdown){
        // Per-entry aliases are stable within this export. Names may contain paths or credentials.
        var safe=changes.Select((r,i)=>new Dictionary<string,object>{
            ["item"]=i+1,["change"]=r.change switch {"New"=>"New","Removed"=>"Removed",_=>"Changed"},
            ["before"]=r.before,["after"]=r.after
        }).ToArray();
        if(!markdown)return JsonSerializer.Serialize(safe);
        return "# Startup snapshot comparison\n\n| Item | Change | Before | After |\n| --- | --- | --- | --- |\n"+
            string.Join("\n",safe.Select(r=>$"| {r["item"]} | {r["change"]} | {r["before"]??"—"} | {r["after"]??"—"} |"))+"\n";
    }
    internal static BootChange[] BootDiff(BootEntry[] first,BootEntry[] second){
        var a=first.ToDictionary(x=>x.Key);
        var b=second.ToDictionary(x=>x.Key);
        return a.Keys.Union(b.Keys).Order(StringComparer.Ordinal).Select(key=>{
            a.TryGetValue(key,out var before);b.TryGetValue(key,out var after);
            var row=after??before;
            return new BootChange(row.Name,row.Source,before?.Enabled,after?.Enabled,
                before==null?"New":after==null?"Removed":before!=after?"Changed":null);
        }).Where(x=>x.change!=null).ToArray();
    }

    internal static object BootDriftBadge(BootEntry[] baseline,BootEntry[] current){
        if(baseline==null)return new Dictionary<string,object>{["status"]="missing",["added"]=0,["removed"]=0,["changed"]=0};
        var changes=BootDiff(baseline,current);
        return new Dictionary<string,object>{["status"]="ready",["added"]=changes.Count(c=>c.change=="New"),
            ["removed"]=changes.Count(c=>c.change=="Removed"),["changed"]=changes.Count(c=>c.change=="Changed")};
    }

    static BootEntry[] ReadBoot(CancellationToken token){
        var rows=new StartupManager().LoadAll(enrich:false).Select(BootRow).Concat(Services(token)).Concat(ExplorerCommands()).ToArray();
        token.ThrowIfCancellationRequested();
        if(rows.Length==0||rows.Select(x=>x.Key).Distinct().Count()!=rows.Length)throw new InvalidDataException();
        return rows;
    }
    internal static void Rotate(Dictionary<string,BootEntry[]> log,string pin=null){
        if(pin!=null){
            var selected=log[pin];
            if(pin.StartsWith('!'))return;
            foreach(var key in log.Keys.Where(k=>k.StartsWith('!')).ToArray()){
                log.Add(key[1..],log[key]);log.Remove(key);
            }
            log.Remove(pin);log.Add("!"+pin,selected);
        }
        while(log.Count>12)log.Remove(log.Keys.Where(k=>!k.StartsWith('!')).Order(StringComparer.Ordinal).First());
    }
    static IEnumerable<BootEntry> ExplorerCommands(){
        foreach(var type in new[]{"*","Directory","Directory\\Background","Drive"}){
            using var root=Registry.CurrentUser.OpenSubKey(@"Software\Classes\"+type+@"\shell");
            if(root==null)continue;
            foreach(var verb in root.GetSubKeyNames()){
                using var key=root.OpenSubKey(verb);
                using var command=key?.OpenSubKey("command");
                if(command?.GetValue(null,null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string text)continue;
                yield return new(Digest(new JObj{["type"]=type,["verb"]=verb}),verb,"Explorer",Digest(text),key.GetValue("LegacyDisable")==null);
            }
        }
    }
    async Task<object> Boot(Request req,CancellationToken token){
        if(prefs.Privacy&&req.Method!="boot.exportCurrent")throw new InvalidOperationException();
        var store=new HistoryFile<BootEntry[]>(AppSettings.AppDataDirectory(Workflow.Local),"startup-snapshots.json");
        if(req.Method is "boot.export" or "boot.exportCurrent"){
            bool markdown=req.Data.GetProperty("markdown").GetBoolean();
            string ext=markdown?".md":".json";
            string text=await Task.Run(()=>{
                var saved=store.Load();
                if(req.Method=="boot.exportCurrent"){
                    var baseline=saved.FirstOrDefault(e=>e.Key.StartsWith('!')).Value??throw new InvalidOperationException();
                    return ExportBootDiff(BootDiff(baseline,ReadBoot(token)),markdown);
                }
                return ExportBootDiff(BootDiff(saved[req.Data.GetProperty("a").GetString()],
                    saved[req.Data.GetProperty("b").GetString()]),markdown);
            },token);
            using var dialog=new SaveFileDialog{FileName="startup-diff"+ext,Filter="*"+ext+"|*"+ext,DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return false;
            token.ThrowIfCancellationRequested();
            FileGuard.WriteNewText(dialog.FileName,ext,text);
            return true;
        }
        return await Task.Run<object>(()=>{
            var log=store.Load();
            if(req.Method=="boot.timeline")return BootTimeline(log);
            if(req.Method is "boot.drift" or "boot.driftDiff"){
                var baseline=log.FirstOrDefault(e=>e.Key.StartsWith('!')).Value;
                var current=baseline==null?[]:ReadBoot(token);
                return req.Method=="boot.drift"?BootDriftBadge(baseline,current):baseline==null?[]:BootDiff(baseline,current);
            }
            if(req.Method=="boot.compare")return BootDiff(log[req.Data.GetProperty("a").GetString()],log[req.Data.GetProperty("b").GetString()]);
            if(req.Method=="boot.pin"){
                Rotate(log,req.Data.GetProperty("date").GetString());store.Save(log);
            }
            if(req.Method=="boot.save"){
                var rows=ReadBoot(token);
                log.Add(DateTime.UtcNow.ToString("O"),rows);
                Rotate(log);
                store.Save(log);
            }
            return log.Keys.Order(StringComparer.Ordinal).ToArray();
        },token);
    }
}
