using System.Threading;
using System.Text.Json.Serialization;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal record PackagePolicy(string Id,string Version,string Manager);
    internal record PortableRule(string Mask,int Days,bool Enabled,int Depth=0);
    internal record EnvironmentData(int SchemaVersion,string[] Packages,PackagePolicy[] Pins,PackagePolicy[] Skips,
        PortableRule[] Rules,string[][] Selections,string[] Profiles);
    internal static bool Profiles(string[] ids)=>ids is {Length:<=6}&&ids.Distinct().Count()==ids.Length&&
        ids.All(x=>x is "clean" or "dev" or "gaming" or "privacy" or "minimal" or "battery");
    static bool Atom(string s)=>s is {Length:>0 and <=128}&&s.All(c=>char.IsAsciiLetterOrDigit(c)||"._-+".Contains(c));
    static bool PackagePolicyOk(PackagePolicy p)=>p!=null&&Atom(p.Id)&&Atom(p.Manager)&&(p.Version==""||p.Version=="*"||Atom(p.Version?.TrimEnd('*')));
    static bool MaskOk(string mask)=>mask is {Length:>=3 and <=14}&&mask.StartsWith("*.",StringComparison.Ordinal)&&mask[2..].All(char.IsAsciiLetterOrDigit);
    internal static EnvironmentData CheckEnvironment(EnvironmentData data){
        if(data is not {SchemaVersion:2,Packages.Length:<=5000,Pins.Length:<=5000,Skips.Length:<=5000,Rules.Length:<=32,Selections.Length:4}||
            !Profiles(data.Profiles)||!data.Packages.All(x=>Atom(x)&&WinGet.IsValidPackageId(x))||
            data.Packages.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Packages.Length||
            !data.Pins.Concat(data.Skips).All(PackagePolicyOk)||data.Rules.Any(r=>r==null||!MaskOk(r.Mask)||r.Depth is <0 or >8||r.Days is <1 or >36500)||
            !Enumerable.Range(0,4).All(i=>AppSettings.ValidSelection(data.Selections[i],i)))throw new FormatException();
        return data;
    }
    internal static string[] PackageIds(JsonElement root)=>root.GetProperty("Sources").EnumerateArray()
        .SelectMany(s=>s.GetProperty("Packages").EnumerateArray()).Select(p=>p.GetProperty("PackageIdentifier").GetString())
        .Where(x=>Atom(x)&&WinGet.IsValidPackageId(x)).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
    internal static string PackageState(string id,bool installed,PackagePolicy[] pins,PackagePolicy[] desired){
        bool Matches(PackagePolicy x)=>x.Id.Equals(id,StringComparison.OrdinalIgnoreCase);
        var wanted=desired.FirstOrDefault(Matches);
        if(pins.Any(x=>Matches(x)&&x.Version!=wanted?.Version))return "Conflict";
        return installed?"Installed":"Missing locally";
    }
    string[] migrationCandidates=[];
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
    async Task<object> EnvironmentProfile(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        migrationCandidates=[];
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
        if(await WinGet.ExportPackagesAsync(temp,token)!=null)throw new IOException();
        string[] packages;
        try{
            using var file=FileGuard.OpenRegularRead(temp);
            if(file.Stream.Length>16777216)throw new FormatException();
            using var doc=JsonDocument.Parse(file.Stream);
            packages=PackageIds(doc.RootElement);
        }finally{FileGuard.RemoveFileSafe(temp);}
        var list=await WinGet.ListPinnedAsync(token);
        if(!list.Supported||list.Incomplete)throw new IOException();
        var pins=list.Pins.Select(x=>new PackagePolicy(x.Id,x.Version??"","winget")).ToArray();
        if(export){
            var skips=updateIgnores.Load().Select(x=>new PackagePolicy(x.Id,x.Version??"",x.Manager)).ToArray();
            var rules=filters.Load().Values.Where(x=>MaskOk(x.Mask)).Select(x=>new PortableRule(x.Mask,x.Days,x.Enabled,x.Depth)).ToArray();
            data=CheckEnvironment(new(2,packages,pins,skips.Where(PackagePolicyOk).ToArray(),rules,prefs.Selections,
                req.Data.GetProperty("profiles").Deserialize<string[]>(options)));
            FileGuard.WriteNewText(dialog.FileName,".json",JsonSerializer.Serialize(data,options));
        }
        var installed=packages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var items=data.Packages.Select(id=>new{id,status=PackageState(id,installed.Contains(id),pins,data.Pins)}).ToArray();
        if(!export)migrationCandidates=items.Where(x=>x.status=="Missing locally").Select(x=>x.id).ToArray();
        return new {items,
            profiles=data.Profiles,rules=data.Rules.Select(x=>new{mask=x.Mask,days=x.Days,depth=x.Depth}),sets=data.Selections.Count(x=>x.Length>0),
            pins=data.Pins.Select(x=>x.Id+" "+x.Version),skips=data.Skips.Select(x=>x.Manager+" "+x.Id+" "+x.Version)};
    }
}
