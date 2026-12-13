using System.Collections.Generic;
using System.Net;
namespace CleanupStudio;
internal static class ReportExporter {
    internal record Row(string Name,string Detail);
    internal static string Export(bool privacy,bool json){
        var d=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        var samples=DiagnosticsService.ReadSpaceSnapshots(Workflow.Local,d.Name,d.TotalSize,DateTime.Today).Samples;
        var s=SystemStorageAnalyzer.Analyze(default,false);
        var reserves=new Dictionary<string,long>{{"hiberfil.sys",s.HiberfilBytes},{"pagefile.sys",s.PagefileBytes},{"swapfile.sys",s.SwapfileBytes},{"Windows.old",s.WindowsOldBytes},{"WER",s.WerBytes}};
        return Render(privacy,json,samples,reserves,new(){
            ["Startup"]=new StartupManager().LoadAll().Select(x=>new Row(x.Name,x.Enabled?"On":"Off")).ToArray(),
            ["WinGet"]=WinGet.ReadHistory().Select(x=>new Row(x.Name,$"{x.Utc:u} · {x.Success}")).ToArray(),
            ["Quarantine"]=QuarantineStore.Default().ListEntries().Select(x=>new Row(x.OriginalPath,$"{x.QuarantinedAtUtc:u} · {x.SizeBytes} B")).ToArray()
        });
    }
    internal static string Render(bool privacy,bool json,IEnumerable<SpaceSample> samples,Dictionary<string,long> reserves,Dictionary<string,Row[]> data){
        var days=samples.Where(x=>x.Date>=DateTime.Today.AddDays(-29)&&x.Date<=DateTime.Today).OrderBy(x=>x.Date)
            .Select(x=>new {date=x.Date,free=x.Free}).ToArray();
        // Treat every free-form field, including future section labels, as private.
        if(privacy)reserves=reserves.Where(x=>x.Key is "hiberfil.sys" or "pagefile.sys" or "swapfile.sys" or "Windows.old" or "WER")
            .ToDictionary(x=>x.Key,x=>x.Value);
        var sections=new Dictionary<string,Row[]>();
        foreach(var (label,rows) in data){
            string key=!privacy||label is "Startup" or "WinGet" or "Quarantine"?label:"Section "+sections.Count;
            sections[key]=privacy?rows.Select((_,i)=>new Row("#"+(i+1),"—")).ToArray():rows;
        }
        if(json)return JsonSerializer.Serialize(new {privacy,days,reserves,sections},new JsonSerializerOptions{WriteIndented=true});
        string H(string s)=>WebUtility.HtmlEncode(s);
        long max=Math.Max(1,days.Select(x=>x.free).DefaultIfEmpty().Max());
        var points=days.Select(x=>$"{12+20*(29-(DateTime.Today-x.date).Days)},{126-(int)(116d*x.free/max)}").ToArray();
        var dots=string.Concat(points.Select((p,i)=>$"<circle cx='{p.Split(',')[0]}' cy='{p.Split(',')[1]}' r='4'><title>{H(days[i].date.ToString("yyyy-MM-dd"))} · {days[i].free} B</title></circle>"));
        sections["System reserves (bytes)"]=reserves.Select(x=>new Row(x.Key,x.Value.ToString())).ToArray();
        var tables=string.Concat(sections.Reverse().Select(x=>$"<h2>{H(x.Key)} · {x.Value.Length}</h2><table>"+
            string.Concat(x.Value.Select(r=>$"<tr><td>{H(r.Name)}</td><td>{H(r.Detail)}</td></tr>"))+"</table>"));
        return $$$"""
        <!doctype html><meta charset="utf-8"><title>Cleanup Studio</title>
        <style>body{margin:4% auto;max-width:850px;padding:20px;font:16px system-ui;color:#172444;background:#f5f8ff}h2{margin-top:2em}table,svg{width:100%;background:white;border-radius:14px}td{padding:10px;overflow-wrap:anywhere;border-bottom:1px solid #dde4ef}td:last-child{text-align:right}@media print{body{background:white;margin:0}tr,h2{break-inside:avoid}h2{break-after:avoid}}</style>
        <h1>Cleanup Studio · {{{DateTime.Today:yyyy-MM-dd}}}</h1>Privacy · {{{privacy}}}
        <h2>Free space · 30 days · {{{days.Length}}} samples</h2>
        <svg viewBox="0 0 604 140" fill="#3654cf"><polyline fill="none" stroke="#3654cf" stroke-width="3" points="{{{string.Join(" ",points)}}}"/>{{{dots}}}</svg>
        {{{H(days.Length==0?"No measurements":$"{days[0].date:d} → {days[^1].date:d} · {days[^1].free:N0} B")}}}{{{tables}}}
        """;
    }
}