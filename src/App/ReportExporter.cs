using System.Collections.Generic;
using System.Net;
namespace CleanupStudio;
internal static class ReportExporter {
    internal record Row(string Name,string Detail);
    static Row[] TryRows(Func<Row[]> read){
        try { return read(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception or System.Security.SecurityException){
            System.Diagnostics.Debug.WriteLine("ReportExporter: "+ex.GetType().Name);
            return [];
        }
    }
    internal static string Export(bool privacy,bool json,StorageForecastResult forecast,AiRadarResult ai,System.Threading.CancellationToken token=default){
        var d=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
        var samples=DiagnosticsService.ReadSpaceSnapshots(Workflow.Local,d.Name,d.TotalSize,DateTime.Today).Samples;
        var reserves=SystemStorageAnalyzer.ReportReserves(token);
        return Render(privacy,json,samples,reserves,new(){
            ["Startup"]=TryRows(()=>new StartupManager().LoadAll().Select(x=>new Row(x.Name,L.T(x.Enabled?"Enabled":"Disabled"))).ToArray()),
            ["WinGet"]=TryRows(()=>WinGet.ReadHistory().Select(x=>new Row(x.Name,$"{x.Utc:u} · {x.Success}")).ToArray()),
            ["Quarantine"]=TryRows(()=>QuarantineStore.Default().ListEntries(out _,presentOnly:true).Select(x=>new Row(x.OriginalPath,$"{x.QuarantinedAtUtc} · {x.SizeBytes} B")).ToArray())
        },forecast,ai);
    }
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    internal static string Render(bool privacy,bool json,IEnumerable<SpaceSample> samples,Dictionary<string,long> reserves,Dictionary<string,Row[]> data,StorageForecastResult forecast=null,AiRadarResult ai=null){
        var today=DateTime.Today;
        var days=samples.Where(x=>x.Date>=today.AddDays(-29)&&x.Date<=today).OrderBy(x=>x.Date)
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
        var points=days.Select(x=>$"{12+15*(29-(today-x.date).Days)},{126-(int)(116d*x.free/max)}").ToArray();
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
        var grid="<line x1='12' y1='10' x2='592' y2='10' stroke='currentColor' stroke-opacity='.14' stroke-width='1'/>"
            +"<line x1='12' y1='68' x2='592' y2='68' stroke='currentColor' stroke-opacity='.14' stroke-width='1'/>"
            +"<line x1='12' y1='126' x2='592' y2='126' stroke='currentColor' stroke-opacity='.18' stroke-width='1'/>";
        var html=new System.Text.StringBuilder();
        html.Append(System.Globalization.CultureInfo.InvariantCulture,$$$"""
        <!doctype html><html lang="{{{H(L.Code)}}}"><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>Cleanup Studio</title>
        <style>:root{--bg:#f5f8fa;--panel:#fff;--line:#d4dde7;--ink:#132131;--muted:#4a5d73;--accent:#007865;--tint:#dcf4ee;--row:#f2f6fa;--chart:#2656c7}@media (prefers-color-scheme:dark){:root{--bg:#0e1218;--panel:#161c25;--line:#2e3947;--ink:#eef4fc;--muted:#9aa8bc;--accent:#63e1c4;--tint:#163331;--row:#1b2330;--chart:#6e94ff}}*{box-sizing:border-box}body{margin:0 auto;max-width:880px;padding:36px 24px 56px;font:15px/1.5 "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif;font-variant-numeric:tabular-nums;color:var(--ink);background:var(--bg)}.hero{display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:12px;padding:22px 24px;background:var(--panel);border:1px solid var(--line);border-radius:16px;margin-bottom:20px}h1{margin:0;font-size:22px;font-weight:650;letter-spacing:-.02em}.badge{display:inline-flex;align-items:center;padding:5px 12px;border-radius:999px;background:var(--tint);color:var(--accent);font-size:13px;font-weight:600}h2{margin:28px 0 10px;font-size:15px;font-weight:650;color:var(--muted);letter-spacing:-.005em}.card{background:var(--panel);border:1px solid var(--line);border-radius:16px;overflow:hidden}.chart{padding:16px 20px}svg{display:block;width:100%;height:auto;color:var(--muted)}table{width:100%;border-collapse:collapse}td{padding:11px 18px;overflow-wrap:anywhere;border-bottom:1px solid var(--line)}tr:last-child td{border-bottom:0}tr:nth-child(even) td{background:var(--row)}td:last-child{text-align:right;color:var(--muted);white-space:nowrap}.meta{margin-top:8px;font-size:13px;color:var(--muted)}@media print{:root{--bg:#fff;--panel:#fff;--line:#cbd5e1;--ink:#0f172a;--muted:#475569;--tint:#eef2f6;--row:#f8fafc;--chart:#2656c7}body{padding:0;max-width:none}.hero,.card{box-shadow:none}tr,h2,.card{break-inside:avoid}h2{break-after:avoid}}</style>
        <div class="hero"><h1>Cleanup Studio · {{{today:yyyy-MM-dd}}}</h1><span class="badge">{{{H(L.T("Privacy Mode"))}}} · {{{H(L.T(privacy?"Enabled":"Disabled"))}}}</span></div>
        <h2>{{{H(L.T("Free space"))}}} · {{{H(L.T("Samples"))}}} {{{days.Length}}}</h2>
        <div class="card chart"><svg role="img" aria-label="{{{H(L.T("Free space"))}}}" viewBox="0 0 604 140" fill="var(--chart)">{{{grid}}}<polyline fill="none" stroke="var(--chart)" stroke-width="3" stroke-linecap="round" stroke-linejoin="round" points="{{{string.Join(" ",points)}}}"/>{{{dots}}}{{{projection}}}</svg>
        <div class="meta">{{{H(days.Length==0?L.T("No measurements"):$"{days[0].date:d} → {days[^1].date:d} · {days[^1].free:N0} B")}}}</div></div>
        """);
        foreach(var (label,rows) in sections.Reverse()){
            html.Append("<h2>").Append(H(L.T(label))).Append(" · ").Append(rows.Length).Append("</h2><div class=\"card\"><table>");
            foreach(var row in rows)
                html.Append("<tr><td>").Append(H(row.Name)).Append("</td><td>").Append(H(row.Detail)).Append("</td></tr>");
            html.Append("</table></div>");
        }
        return html.Append("</html>").ToString();
    }
}
