using System.Threading;
using System.Text.Json.Serialization;
namespace CleanupStudio;
internal sealed partial class Shell {
    internal record PackagePolicy(string Id,string Version,string Manager);
    internal record PortableRule(string Mask,int Days,bool Enabled);
    internal record EnvironmentData(int Schema,string[] Packages,PackagePolicy[] Pins,PackagePolicy[] Skips,
        PortableRule[] Rules,string[][] Selections,string[] Profiles);
    internal static bool Profiles(string[] ids)=>ids is {Length:<=6}&&ids.Distinct().Count()==ids.Length&&
        ids.All(x=>x is "clean" or "dev" or "gaming" or "privacy" or "minimal" or "battery");
    static bool Atom(string s)=>s is {Length:>0 and <=128}&&s.All(c=>char.IsAsciiLetterOrDigit(c)||"._-+".Contains(c));
    static bool PackagePolicyOk(PackagePolicy p)=>p!=null&&Atom(p.Id)&&Atom(p.Manager)&&(p.Version==""||p.Version=="*"||Atom(p.Version?.TrimEnd('*')));
    static bool MaskOk(string mask)=>mask is {Length:>=3 and <=14}&&mask.StartsWith("*.",StringComparison.Ordinal)&&mask[2..].All(char.IsAsciiLetterOrDigit);
    internal static EnvironmentData CheckEnvironment(EnvironmentData data){
        if(data is not {Schema:1,Packages.Length:<=5000,Pins.Length:<=5000,Skips.Length:<=5000,Rules.Length:<=32,Selections.Length:4}||
            !Profiles(data.Profiles)||!data.Packages.All(x=>Atom(x)&&WinGet.IsValidPackageId(x))||
            data.Packages.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.Packages.Length||
            !data.Pins.Concat(data.Skips).All(PackagePolicyOk)||data.Rules.Any(r=>r==null||!MaskOk(r.Mask)||r.Days is <1 or >36500)||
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
    async Task<object> EnvironmentProfile(Request req,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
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
            data=CheckEnvironment(JsonSerializer.Deserialize<EnvironmentData>(input.Stream,options));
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
            var rules=filters.Load().Values.Where(x=>MaskOk(x.Mask)).Select(x=>new PortableRule(x.Mask,x.Days,x.Enabled)).ToArray();
            data=CheckEnvironment(new(1,packages,pins,skips.Where(PackagePolicyOk).ToArray(),rules,prefs.Selections,
                req.Data.GetProperty("profiles").Deserialize<string[]>(options)));
            FileGuard.WriteNewText(dialog.FileName,".json",JsonSerializer.Serialize(data,options));
        }
        var installed=packages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new {items=data.Packages.Select(id=>new{id,status=PackageState(id,installed.Contains(id),pins,data.Pins)}).ToArray(),
            profiles=data.Profiles,rules=data.Rules.Select(x=>new{mask=x.Mask,days=x.Days}),sets=data.Selections.Count(x=>x.Length>0),
            pins=data.Pins.Select(x=>x.Id+" "+x.Version),skips=data.Skips.Select(x=>x.Manager+" "+x.Id+" "+x.Version)};
    }
}
