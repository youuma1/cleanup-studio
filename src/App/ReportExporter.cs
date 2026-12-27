using System.Collections.Generic;
using System.Net;
namespace CleanupStudio;
internal static class ReportExporter {
    internal record Row(string Name,string Detail);
    internal static string Export(bool privacy,bool json,StorageForecastResult forecast,AiRadarResult ai){
        var d=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        var samples=DiagnosticsService.ReadSpaceSnapshots(Workflow.Local,d.Name,d.TotalSize,DateTime.Today).Samples;
        var s=SystemStorageAnalyzer.Analyze(default,false);
        var reserves=new Dictionary<string,long>{{"hiberfil.sys",s.HiberfilBytes},{"pagefile.sys",s.PagefileBytes},{"swapfile.sys",s.SwapfileBytes},{"Windows.old",s.WindowsOldBytes},{"WER",s.WerBytes}};
        return Render(privacy,json,samples,reserves,new(){
            ["Startup"]=new StartupManager().LoadAll().Select(x=>new Row(x.Name,L.T(x.Enabled?"Enabled":"Disabled"))).ToArray(),
            ["WinGet"]=WinGet.ReadHistory().Select(x=>new Row(x.Name,$"{x.Utc:u} · {x.Success}")).ToArray(),
            ["Quarantine"]=QuarantineStore.Default().ListEntries(out _).Select(x=>new Row(x.OriginalPath,$"{x.QuarantinedAtUtc:u} · {x.SizeBytes} B")).ToArray()
        },forecast,ai);
    }
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    internal static string Render(bool privacy,bool json,IEnumerable<SpaceSample> samples,Dictionary<string,long> reserves,Dictionary<string,Row[]> data,StorageForecastResult forecast=null,AiRadarResult ai=null){
        var days=samples.Where(x=>x.Date>=DateTime.Today.AddDays(-29)&&x.Date<=DateTime.Today).OrderBy(x=>x.Date)
            .Select(x=>new {date=x.Date,free=x.Free}).ToArray();
        // Treat every free-form field, including future section labels, as private.
        if(privacy)reserves=reserves.Where(x=>x.Key is "hiberfil.sys" or "pagefile.sys" or "swapfile.sys" or "Windows.old" or "WER")
            .ToDictionary(x=>x.Key,x=>x.Value);
        var sections=new Dictionary<string,Row[]>();
        foreach(var (label,rows) in data){
            string key=!privacy||label is "Startup" or "WinGet" or "Quarantine"?label:"Section "+sections.Count;
            sections[key]=privacy?rows.Select((_,i)=>new Row(PrivacyPolicy.Ordinal(i),"—")).ToArray():rows;
        }
        string state=forecast?.Status is "declining" or "stable" or "insufficient" or "full"?forecast.Status:"notScanned";
        var trend=new {status=state,currentFreeBytes=forecast?.CurrentFreeBytes,bytesPerWeek=forecast?.BytesPerWeek,daysUntilFull=forecast?.DaysUntilFull};
        var radar=new {status=ai==null?"notScanned":ai.Errors+ai.Skipped>0?"partial":"completed",totalBytes=ai?.TotalBytes,duplicateBytes=ai?.DuplicateBytes};
        if(json)return JsonSerializer.Serialize(new {schemaVersion=2,privacy,days,reserves,sections,forecast=trend,aiRadar=radar},PrettyJson);
        string H(string s)=>WebUtility.HtmlEncode(s);
        long max=Math.Max(Math.Max(1,forecast?.CurrentFreeBytes??0),days.Select(x=>x.free).DefaultIfEmpty().Max());
        var points=days.Select(x=>$"{12+15*(29-(DateTime.Today-x.date).Days)},{126-(int)(116d*x.free/max)}").ToArray();
        var dots=string.Concat(points.Select((p,i)=>$"<circle cx='{p.Split(',')[0]}' cy='{p.Split(',')[1]}' r='4'><title>{H(days[i].date.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture))} · {days[i].free} B</title></circle>"));
        string Status(string status)=>L.T(status switch{"notScanned"=>"Not scanned","completed"=>"Completed","partial"=>"Partial","full"=>"Disk full",
            "declining"=>"Declining","insufficient"=>"Insufficient data","stable"=>"Stable",_=>status});
        string Number(long? value)=>value?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"—";
        sections["AI Radar"]=[new(L.T("Status"),Status(radar.status)),new(L.T("Total bytes"),Number(radar.totalBytes)),new(L.T("Duplicate bytes"),Number(radar.duplicateBytes))];
        sections["Storage Forecast"]=[new(L.T("Status"),Status(trend.status)),new(L.T("Free space")+" (B)",Number(trend.currentFreeBytes)),new(L.T("Bytes per week"),Number(trend.bytesPerWeek)),new(L.T("Days until full"),Number(trend.daysUntilFull))];
        string projection="";
        if(forecast is {Status:"declining"} f){
            int horizon=Math.Min(10,f.DaysUntilFull??10);
            int Y(double free)=>126-(int)(116*Math.Clamp(free/max,0,1));
            projection=$"<line x1='447' y1='{Y(f.CurrentFreeBytes)}' x2='{447+15*horizon}' y2='{Y(f.CurrentFreeBytes+f.BytesPerWeek*(horizon/7d))}' stroke='#be5300' stroke-width='3' stroke-dasharray='5 3'/>";
        }
        sections["System reserves (bytes)"]=reserves.Select(x=>new Row(x.Key,x.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        var html=new System.Text.StringBuilder();
        html.Append(System.Globalization.CultureInfo.InvariantCulture,$$$"""
        <!doctype html><html lang="{{{H(L.Code)}}}"><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>Cleanup Studio</title>
        <style>body{margin:4% auto;max-width:850px;padding:20px;font:16px system-ui;color:#172444;background:#f5f8ff}h2{margin-top:2em}table,svg{width:100%;background:white;border-radius:14px}td{padding:10px;overflow-wrap:anywhere;border-bottom:1px solid #dde4ef}td:last-child{text-align:right}@media print{body{background:white;margin:0}tr,h2{break-inside:avoid}h2{break-after:avoid}}</style>
        <h1>Cleanup Studio · {{{DateTime.Today:yyyy-MM-dd}}}</h1>{{{H(L.T("Privacy Mode"))}}} · {{{H(L.T(privacy?"Enabled":"Disabled"))}}}
        <h2>{{{H(L.T("Free space"))}}} · {{{H(L.T("Samples"))}}} {{{days.Length}}}</h2>
        <svg role="img" aria-label="{{{H(L.T("Free space"))}}}" viewBox="0 0 604 140" fill="#3654cf"><polyline fill="none" stroke="#3654cf" stroke-width="3" points="{{{string.Join(" ",points)}}}"/>{{{dots}}}{{{projection}}}</svg>
        {{{H(days.Length==0?L.T("No measurements"):$"{days[0].date:d} → {days[^1].date:d} · {days[^1].free:N0} B")}}}
        """);
        foreach(var (label,rows) in sections.Reverse()){
            html.Append("<h2>").Append(H(L.T(label))).Append(" · ").Append(rows.Length).Append("</h2><table>");
            foreach(var row in rows)
                html.Append("<tr><td>").Append(H(row.Name)).Append("</td><td>").Append(H(row.Detail)).Append("</td></tr>");
            html.Append("</table>");
        }
        return html.Append("</html>").ToString();
    }
}
