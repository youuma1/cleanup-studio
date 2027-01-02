using JObj = System.Collections.Generic.Dictionary<string, object>;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json.Serialization;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal record PackagePolicy(string Id,string Version,string Manager);
    internal record PortableRule(string Mask,int Days,bool Enabled,int Depth=0);
    internal record EnvironmentData(int SchemaVersion,string[] Packages,PackagePolicy[] Pins,PackagePolicy[] Skips,
        PortableRule[] Rules,string[][] Selections,string[] Profiles,Dictionary<string,string> Versions=null);
    sealed record MigrationItem(string id,string status,string localPin,string profilePin);
    internal sealed record MigrationDifference(string id,string before,string after);
    internal record MigrationItemResult(string Id,string Status,string Reason,bool Retryable,string Detail=null);
    internal record MigrationQueueReport(int Total,int Installed,int Failed,int Cancelled,MigrationItemResult[] Results);

    internal static bool Profiles(string[] ids)=>ids is {Length:<=6}&&ids.Distinct().Count()==ids.Length&&
        ids.All(x=>x is "clean" or "dev" or "gaming" or "privacy" or "minimal" or "battery");
    static bool Atom(string s)=>s is {Length:>0 and <=128}&&!SupportBundle.ContainsSecret(s)&&s.All(c=>char.IsAsciiLetterOrDigit(c)||"._-+".Contains(c));
    static bool PackagePolicyOk(PackagePolicy p)=>p!=null&&Atom(p.Id)&&Atom(p.Manager)&&(p.Version==""||p.Version=="*"||Atom(p.Version?.TrimEnd('*')));
    static bool MaskOk(string mask)=>mask is {Length:>=3 and <=14}&&mask.StartsWith("*.",StringComparison.Ordinal)&&mask[2..].All(char.IsAsciiLetterOrDigit);
    internal static EnvironmentData CheckEnvironment(EnvironmentData data){
        if(data is not {SchemaVersion:2,Packages.Length:<=5000,Pins.Length:<=5000,Skips.Length:<=5000,Rules.Length:<=32,Selections.Length:4}||
            !Profiles(data.Profiles)||!data.Packages.All(x=>Atom(x)&&WinGet.IsValidPackageId(x))||
            data.Versions!=null&&(data.Versions.Count>5000||data.Versions.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Versions.Count||
                data.Versions.Any(x=>!Atom(x.Value)||!data.Packages.Contains(x.Key,StringComparer.OrdinalIgnoreCase)))||
            data.Packages.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Packages.Length||
            !data.Pins.Concat(data.Skips).All(PackagePolicyOk)||data.Rules.Any(r=>r==null||!MaskOk(r.Mask)||r.Depth is <0 or >8||r.Days is <1 or >36500)||
            !Enumerable.Range(0,4).All(i=>AppSettings.ValidSelection(data.Selections[i],i)))throw new FormatException();
        return data;
    }
    internal static string[] PackageIds(JsonElement root)=>root.GetProperty("Sources").EnumerateArray()
        .SelectMany(s=>s.GetProperty("Packages").EnumerateArray()).Select(p=>p.GetProperty("PackageIdentifier").GetString())
        .Where(x=>Atom(x)&&WinGet.IsValidPackageId(x)).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
    internal static Dictionary<string,string> PackageVersions(JsonElement root)=>root.GetProperty("Sources").EnumerateArray()
        .SelectMany(s=>s.GetProperty("Packages").EnumerateArray())
        .Where(p=>p.TryGetProperty("Version",out var version)&&version.ValueKind==JsonValueKind.String)
        .Select(p=>(Id:p.GetProperty("PackageIdentifier").GetString(),Version:p.GetProperty("Version").GetString()))
        .Where(x=>Atom(x.Id)&&WinGet.IsValidPackageId(x.Id)&&Atom(x.Version)).GroupBy(x=>x.Id,StringComparer.OrdinalIgnoreCase)
        .Where(g=>g.Select(x=>x.Version).Distinct(StringComparer.OrdinalIgnoreCase).Count()==1)
        .ToDictionary(g=>g.Key,g=>g.First().Version,StringComparer.OrdinalIgnoreCase);

    internal static MigrationDifference[] MigrationDiff(EnvironmentData saved,string[] installed,Dictionary<string,string> versions){
        var known=saved.Packages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prior=new Dictionary<string,string>(saved.Versions??new(),StringComparer.OrdinalIgnoreCase);
        var diff=new List<MigrationDifference>();
        foreach(string id in installed){
            versions.TryGetValue(id,out var current);
            if(!known.Contains(id))diff.Add(new(id,null,current));
            else if(current!=null&&prior.TryGetValue(id,out var before)&&!string.Equals(before,current,StringComparison.OrdinalIgnoreCase))
                diff.Add(new(id,before,current));
        }
        return diff.ToArray();
    }
    internal static string PackageState(string id,bool installed,PackagePolicy[] pins,PackagePolicy[] desired){
        bool Matches(PackagePolicy x)=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase);
        var wanted=desired.FirstOrDefault(Matches);
        if(pins.Any(x=>Matches(x)&&x.Version!=wanted?.Version))return "Conflict";
        return installed?"Installed":"Missing locally";
    }
    string[] migrationCandidates=[];
    string[] migrationAllIds=[];

    internal static async Task<MigrationQueueReport> RunMigrationQueueAsync(
        string[] ids,
        Func<string,CancellationToken,Task<MigrationItemResult>> installer,
        Action<int,int,string,string> onProgress,
        Action<CancellationToken> wait,
        CancellationToken token){
        if(ids is not {Length:>0 and <=100}||ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=ids.Length||
            ids.Any(x=>!Atom(x)||!WinGet.IsValidPackageId(x)))throw new FormatException();
        var results=new List<MigrationItemResult>(ids.Length);
        int installed=0,failed=0,cancelled=0;
        for(int i=0;i<ids.Length;i++){
            string id=ids[i];
            if(token.IsCancellationRequested){
                results.Add(new(id,"Cancelled","cancelled",true));
                cancelled++;
                continue;
            }
            try{
                wait?.Invoke(token);
            }catch(OperationCanceledException){
                results.Add(new(id,"Cancelled","cancelled",true));
                cancelled++;
                continue;
            }
            onProgress?.Invoke(i+1,ids.Length,id,"installing");
            try{
                var outcome=await installer(id,token);
                results.Add(outcome);
                if(outcome.Status is "Completed" or "RebootRequired")installed++;
                else if(outcome.Status=="Cancelled")cancelled++;
                else failed++;
            }catch(OperationCanceledException){
                results.Add(new(id,"Cancelled","cancelled",true));
                cancelled++;
            }
        }
        return new(ids.Length,installed,failed,cancelled,results.ToArray());
    }

    internal static EnvironmentData ReadProfile(Stream stream,JsonSerializerOptions options){
        var json=System.Text.Json.Nodes.JsonNode.Parse(stream,documentOptions:new(){MaxDepth=5,AllowDuplicateProperties=false})?.AsObject()??throw new FormatException();
        if(json.ContainsKey("Schema")){
            if(json.ContainsKey("SchemaVersion")||json["Schema"]?.GetValue<int>()!=1)throw new FormatException();
            json.Remove("Schema");
            json["SchemaVersion"]=2;
        }
        return CheckEnvironment(json.Deserialize<EnvironmentData>(options));
    }
    internal static string MigrationScript(string[] ids){
        if(ids is not {Length:>0 and <=500}||ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=ids.Length||
            ids.Any(x=>!Atom(x)||!char.IsAsciiLetterOrDigit(x[0])||!WinGet.IsValidPackageId(x)))throw new FormatException();
        return """
            # Cleanup Studio - review each package before installation.
            $ErrorActionPreference = 'Stop'
            $winget = (Get-Command winget.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
            $packages = @(
            """+"\r\n"+string.Join("\r\n",ids.Select(x=>"    '"+x+"'"))+"\r\n"+"""
            )
            foreach ($package in $packages) {
                if ((Read-Host "Install $package from winget? [y/N]") -ne 'y') { continue }
                & $winget install --id $package --exact --source winget
                if ($LASTEXITCODE -ne 0) { Write-Warning "$package failed with exit code $LASTEXITCODE" }
            }
            """;
    }
    object SaveMigrationScript(Request req){
        var ids=req.Data.GetProperty("ids").Deserialize<string[]>(Rpc.Options);
        if(prefs.Privacy||ids.Any(id=>!migrationCandidates.Contains(id)))throw new InvalidOperationException();
        var script=MigrationScript(ids);
        using var save=new SaveFileDialog{FileName="Install-reviewed.ps1",Filter="PowerShell|*.ps1",CreatePrompt=false,DereferenceLinks=false};
        if(save.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
        FileGuard.WriteNewText(save.FileName,".ps1",script);
        return true;
    }

    async Task<object> CheckMigrationAvailability(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var ids=req.Data.GetProperty("ids").Deserialize<string[]>(Rpc.Options);
        if(ids is not {Length:>0 and <=50}||ids.Any(id=>!migrationAllIds.Contains(id,StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException();
        var rows=new List<object>(ids.Length);
        for(int i=0;i<ids.Length;i++){
            token.ThrowIfCancellationRequested();
            string id=ids[i];
            Notify("env.queue",new JObj{["step"]=i+1,["total"]=ids.Length,["id"]=id,["stage"]="checking",["percent"]=(int?)null},req.Id);
            var info=await WinGet.ShowPackageAsync(id,token);
            rows.Add(new JObj {["id"]=id,["available"]=info.Success,["version"]=info.Version,["publisher"]=info.Publisher});
        }
        return new JObj {["checkedItems"]=rows.ToArray()};
    }

    async Task<object> InstallMigrationQueue(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var ids=req.Data.GetProperty("ids").Deserialize<string[]>(Rpc.Options);
        if(ids is not {Length:>0 and <=100}||ids.Any(id=>!migrationCandidates.Contains(id,StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException();
        if(!Ask($"{L.T("Install selected packages")} ({ids.Length})\n{string.Join("\n",ids.Take(12))}{(ids.Length>12?"\n…":"")}"))
            throw new OperationCanceledException();
        using var gate=new UpdateQueueGate();
        activeGate=gate;
        try{
            var report=await RunMigrationQueueAsync(ids,async (id,ct)=>{
                var res=await WinGet.InstallPackageAsync(id,ct,live=>{
                    if(live!=null&&operations.Active(req.Id))
                        Notify("env.queue",new JObj{["step"]=Array.IndexOf(ids,id)+1,["total"]=ids.Length,["id"]=id,["stage"]=live.Stage??"installing",["percent"]=live.Percent},req.Id);
                });
                return new MigrationItemResult(id,res.Status,res.Reason,res.Retryable,res.Detail);
            },(step,total,id,stage)=>{
                if(operations.Active(req.Id))Notify("env.queue",new JObj{["step"]=step,["total"]=total,["id"]=id,["stage"]=stage,["percent"]=(int?)null},req.Id);
            },gate.Wait,token);
            var session=Guid.NewGuid().ToString();
            try{
                await Task.Run(()=>WinGet.AppendHistory(report.Results.Where(r=>r.Status!="Cancelled").Select(r=>new WinGetHistoryEntry{
                    Utc=DateTime.UtcNow.ToString("O"),SessionId=session,Id=r.Id,Name=r.Id,
                    FromVersion="—",ToVersion="latest",Manager="WinGet",Source="winget",
                    Success=r.Status is "Completed" or "RebootRequired",Message=r.Reason
                })),CancellationToken.None);
            }catch(Exception ex){System.Diagnostics.Debug.WriteLine("AppendHistory: "+ex.GetType().Name);}
            auditLog.Append("migration",report.Installed,0,report.Failed==0&&report.Cancelled==0?"ok":"partial",false,"install");
            return MigrationWire(report);
        }finally{activeGate=null;}
    }

    internal static object MigrationWire(MigrationQueueReport report)=>new JObj {
                ["total"]=report.Total,["installed"]=report.Installed,["failed"]=report.Failed,["cancelled"]=report.Cancelled,
                ["results"]=report.Results.Select(r=>new JObj{["id"]=r.Id,["status"]=r.Status,["reason"]=r.Reason,["retryable"]=r.Retryable,["detail"]=r.Detail}).ToArray()
            };

    async Task<object> EnvironmentProfile(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        migrationCandidates=[];
        migrationAllIds=[];
        bool export=req.Method=="env.export";
        using FileDialog dialog=export?new SaveFileDialog{FileName="Cleanup-environment.json",CreatePrompt=false}:new OpenFileDialog();
        dialog.Filter="JSON|*.json";
        dialog.DereferenceLinks=false;
        if(dialog.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
        var options=new JsonSerializerOptions(Rpc.Options){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,WriteIndented=true};
        EnvironmentData data=null;
        if(!export){
            using var input=FileGuard.OpenRegularRead(dialog.FileName);
            if(input.Stream.Length>4194304)throw new FormatException();
            data=ReadProfile(input.Stream,options);
        }
        var temp=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        if(await WinGet.ExportPackagesAsync(temp,token,includeVersions:true)!=null)throw new IOException();
        string[] packages;
        Dictionary<string,string> versions;
        try{
            using var file=FileGuard.OpenRegularRead(temp);
            if(file.Stream.Length>16777216)throw new FormatException();
            using var doc=JsonDocument.Parse(file.Stream);
            packages=PackageIds(doc.RootElement);
            versions=PackageVersions(doc.RootElement);
        }finally{FileGuard.RemoveFileSafe(temp);}
        var list=await WinGet.ListPinnedAsync(token);
        if(!list.Supported||list.Incomplete)throw new IOException();
        var pins=list.Pins.Select(x=>new PackagePolicy(x.Id,x.Version??"","winget")).ToArray();
        if(export){
            var skips=updateIgnores.Load().Select(x=>new PackagePolicy(x.Id,x.Version??"",x.Manager)).ToArray();
            var rules=filters.Load().Values.Where(x=>MaskOk(x.Mask)).Select(x=>new PortableRule(x.Mask,x.Days,x.Enabled,x.Depth)).ToArray();
            data=CheckEnvironment(new(2,packages,pins,skips.Where(PackagePolicyOk).ToArray(),rules,prefs.Selections,
                req.Data.GetProperty("profiles").Deserialize<string[]>(options),versions));
            FileGuard.WriteNewText(dialog.FileName,".json",JsonSerializer.Serialize(data,options));
        }
        var installed=packages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items=data.Packages.Select(id=>{
            var localPin=pins.FirstOrDefault(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase))?.Version;
            var profilePin=data.Pins.FirstOrDefault(x=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase))?.Version;
            return new MigrationItem(id,PackageState(id,installed.Contains(id),pins,data.Pins),localPin,profilePin);
        }).ToArray();
        if(!export){
            migrationCandidates=items.Where(x=>x.status=="Missing locally").Select(x=>x.id).ToArray();
            migrationAllIds=items.Select(x=>x.id).ToArray();
        }
        return new Dictionary<string,object>{["items"]=items,["differences"]=MigrationDiff(data,packages,versions),
            ["profiles"]=data.Profiles,["rules"]=data.Rules.Select(x=>new Dictionary<string,object>{["mask"]=x.Mask,["days"]=x.Days,["depth"]=x.Depth}),
            ["sets"]=data.Selections.Count(x=>x.Length>0),["pins"]=data.Pins.Select(x=>x.Id+" "+x.Version),
            ["skips"]=data.Skips.Select(x=>x.Manager+" "+x.Id+" "+x.Version)};
    }
}
