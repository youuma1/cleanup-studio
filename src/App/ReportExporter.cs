using System.Collections.Generic;
using System.Globalization;
using System.Net;
using JObj = System.Collections.Generic.Dictionary<string, object>;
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
    static JObj Day(DateTime date,long free)=>new(){["date"]=date,["free"]=free};
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    internal static string Render(bool privacy,bool json,IEnumerable<SpaceSample> samples,Dictionary<string,long> reserves,Dictionary<string,Row[]> data,StorageForecastResult forecast=null,AiRadarResult ai=null){
        var today=DateTime.Today;
        var days=samples.Where(x=>x.Date>=today.AddDays(-29)&&x.Date<=today).OrderBy(x=>x.Date)
            .Select(x=>(date:x.Date,free:x.Free)).ToArray();
        // Treat every free-form field, including future section labels, as private.
        if(privacy)reserves=reserves.Where(x=>x.Key is "hiberfil.sys" or "pagefile.sys" or "swapfile.sys" or "Windows.old" or "WER")
            .ToDictionary(x=>x.Key,x=>x.Value);
        var sections=new Dictionary<string,Row[]>();
        foreach(var (label,rows) in data){
            string key=!privacy||label is "Startup" or "WinGet" or "Quarantine"?label:"Section "+sections.Count;
            sections[key]=privacy?rows.Select((_,i)=>new Row(PrivacyPolicy.Ordinal(i),"—")).ToArray():rows;
        }
        string state=forecast?.Status is "declining" or "stable" or "insufficient" or "full"?forecast.Status:"notScanned";
        var trend=new JObj{["status"]=state,["currentFreeBytes"]=forecast?.CurrentFreeBytes,["bytesPerWeek"]=forecast?.BytesPerWeek,["daysUntilFull"]=forecast?.DaysUntilFull};
        var aiStatus=ai==null?"notScanned":ai.Errors+ai.Skipped>0?"partial":"completed";
        var radar=new JObj{["status"]=aiStatus,["totalBytes"]=ai?.TotalBytes,["duplicateBytes"]=ai?.DuplicateBytes};
        if(json)return JsonSerializer.Serialize(new JObj{["schemaVersion"]=2,
            ["privacy"]=privacy,
            ["days"]=days.Select(x=>Day(x.date,x.free)),
            ["reserves"]=reserves,
            ["sections"]=sections,
            ["forecast"]=trend,
            ["aiRadar"]=radar},PrettyJson);

        string H(string s)=>WebUtility.HtmlEncode(SupportDiagnostics.DisplayLine(s));
        string SafeText(string s)=>privacy?s:SupportDiagnostics.MaskPaths(s??"");
        long max=Math.Max(Math.Max(1,forecast?.CurrentFreeBytes??0),days.Select(x=>x.free).DefaultIfEmpty().Max());
        var points=days.Select(x=>$"{12+15*(29-(today-x.date).Days)},{126-(int)(116d*x.free/max)}").ToArray();
        var dots=string.Concat(points.Select((p,i)=>$"<circle cx='{p.Split(',')[0]}' cy='{p.Split(',')[1]}' r='4'><title>{H(days[i].date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture))} · {days[i].free} B</title></circle>"));
        string areaPoly="";
        if(points.Length>=2){
            string firstX=points[0].Split(',')[0];
            string lastX=points[^1].Split(',')[0];
            areaPoly=$"<polygon fill='var(--chart)' fill-opacity='.12' points='{firstX},126 {string.Join(" ",points)} {lastX},126'/>";
        }
        string Status(string status)=>L.T(status switch{"notScanned"=>"Not scanned","completed"=>"Completed","partial"=>"Partial","full"=>"Disk full",
            "declining"=>"Declining","insufficient"=>"Insufficient data","stable"=>"Stable",_=>status});
        string Number(long? value)=>value?.ToString(CultureInfo.InvariantCulture)??"—";
        string FmtBytes(long? value)=>value.HasValue?Engine.Size(Math.Max(0,value.Value)):"—";

        // Compute summary KPI metrics before adding meta sections
        int startupCount=sections.TryGetValue("Startup",out var stRows)?stRows.Length:0;
        int quarantineCount=sections.TryGetValue("Quarantine",out var qRows)?qRows.Length:0;
        int wingetCount=sections.TryGetValue("WinGet",out var wgRows)?wgRows.Length:0;
        long totalReserves=reserves.Values.Where(v=>v>0).Sum();
        long? latestFree=forecast?.CurrentFreeBytes??(days.Length>0?days[^1].free:(long?)null);

        sections["AI Radar"]=[new(L.T("Status"),Status(aiStatus)),new(L.T("Total bytes"),Number(ai?.TotalBytes)),new(L.T("Duplicate bytes"),Number(ai?.DuplicateBytes))];
        sections["Storage Forecast"]=[new(L.T("Status"),Status(state)),new(L.T("Free space")+" (B)",Number(forecast?.CurrentFreeBytes)),new(L.T("Bytes per week"),Number(forecast?.BytesPerWeek)),new(L.T("Days until full"),Number(forecast?.DaysUntilFull))];
        string projection="";
        if(forecast is {Status:"declining"} f){
            int horizon=Math.Min(10,f.DaysUntilFull??10);
            int Y(double free)=>126-(int)(116*Math.Clamp(free/max,0,1));
            projection=$"<line x1='447' y1='{Y(f.CurrentFreeBytes)}' x2='{447+15*horizon}' y2='{Y(f.CurrentFreeBytes+f.BytesPerWeek*(horizon/7d))}' stroke='#be5300' stroke-width='3' stroke-dasharray='5 3'/>";
        }
        sections["System reserves (bytes)"]=reserves.Select(x=>new Row(x.Key,x.Value.ToString(CultureInfo.InvariantCulture))).ToArray();

        // Build inline SVG bar chart for non-zero system reserves
        var nonZeroReserves=reserves.Where(x=>x.Value>0).OrderByDescending(x=>x.Value).Take(6).ToArray();
        var reserveSvg=new System.Text.StringBuilder();
        if(nonZeroReserves.Length>0){
            long maxRes=Math.Max(1,nonZeroReserves[0].Value);
            int svgH=nonZeroReserves.Length*28+10;
            reserveSvg.Append(CultureInfo.InvariantCulture,$"<svg role='img' aria-label='{H(L.T("System reserves"))}' viewBox='0 0 600 {svgH}'>");
            for(int i=0;i<nonZeroReserves.Length;i++){
                int y=6+i*28;
                int barW=(int)Math.Max(6,Math.Round(340d*nonZeroReserves[i].Value/maxRes));
                reserveSvg.Append(CultureInfo.InvariantCulture,
                    $"<text x='4' y='{y+15}' font-size='12' fill='currentColor'>{H(nonZeroReserves[i].Key)}</text>"+
                    $"<rect x='150' y='{y+3}' width='{barW}' height='16' rx='4' fill='var(--accent)' fill-opacity='.82'/>"+
                    $"<text x='{158+barW}' y='{y+15}' font-size='11.5' fill='var(--muted)'>{H(Engine.Size(nonZeroReserves[i].Value))}</text>");
            }
            reserveSvg.Append("</svg>");
        }

        // Build honest data-driven recommendations
        var recs=new List<string>();
        if(state is "declining" or "full")recs.Add(L.T("Free space is declining — review large files and caches."));
        if((ai?.DuplicateBytes??0)>0)recs.Add(L.T("Confirmed duplicate AI models can be reclaimed safely.")+" ("+Engine.Size(ai.DuplicateBytes)+")");
        if(quarantineCount>0)recs.Add(L.T("Quarantine holds recoverable items waiting for review.")+" ("+quarantineCount+")");
        if(recs.Count==0)recs.Add(L.T("No immediate action needed."));

        var grid="<line x1='12' y1='10' x2='592' y2='10' stroke='currentColor' stroke-opacity='.14' stroke-width='1'/>"
            +"<line x1='12' y1='68' x2='592' y2='68' stroke='currentColor' stroke-opacity='.14' stroke-width='1'/>"
            +"<line x1='12' y1='126' x2='592' y2='126' stroke='currentColor' stroke-opacity='.18' stroke-width='1'/>";
        var html=new System.Text.StringBuilder(4096);
        html.Append(CultureInfo.InvariantCulture,$$$"""
        <!doctype html><html lang="{{{H(L.Code)}}}"><meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
        <meta name="viewport" content="width=device-width, initial-scale=1"><title>Cleanup Studio</title>
        <style>@page{size:A4;margin:14mm}:root{--bg:#f5f8fa;--panel:#fff;--line:#d4dde7;--ink:#132131;--muted:#4a5d73;--accent:#007865;--tint:#dcf4ee;--row:#f2f6fa;--chart:#2656c7;--warn:#be5300}@media (prefers-color-scheme:dark){:root{--bg:#0e1218;--panel:#161c25;--line:#2e3947;--ink:#eef4fc;--muted:#9aa8bc;--accent:#63e1c4;--tint:#163331;--row:#1b2330;--chart:#6e94ff;--warn:#f59e0b}}*{box-sizing:border-box}body{margin:0 auto;max-width:900px;padding:32px 24px 56px;font:14.5px/1.5 "Segoe UI Variable Text","Segoe UI",system-ui,sans-serif;font-variant-numeric:tabular-nums;color:var(--ink);background:var(--bg)}.hero{display:flex;align-items:center;justify-content:space-between;flex-wrap:wrap;gap:12px;padding:20px 24px;background:var(--panel);border:1px solid var(--line);border-radius:16px;margin-bottom:16px}h1{margin:0;font-size:21px;font-weight:650;letter-spacing:-.02em}.badge{display:inline-flex;align-items:center;padding:5px 12px;border-radius:999px;background:var(--tint);color:var(--accent);font-size:12.5px;font-weight:600}.kpi-grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:10px;margin:0 0 18px}.kpi{padding:14px 16px;background:var(--panel);border:1px solid var(--line);border-radius:14px}.kpi small{display:block;font-size:12px;color:var(--muted);margin-bottom:4px}.kpi b{font-size:17px;font-weight:650}h2{margin:24px 0 8px;font-size:14.5px;font-weight:650;color:var(--muted);letter-spacing:-.005em}.card{background:var(--panel);border:1px solid var(--line);border-radius:16px;overflow:hidden}.chart{padding:16px 20px}.recs{margin:0;padding:14px 18px 14px 34px}.recs li{margin:4px 0}svg{display:block;width:100%;height:auto;color:var(--ink)}table{width:100%;border-collapse:collapse}td{padding:10px 18px;overflow-wrap:anywhere;border-bottom:1px solid var(--line)}tr:last-child td{border-bottom:0}tr:nth-child(even) td{background:var(--row)}td:last-child{text-align:right;color:var(--muted);white-space:nowrap}.meta{margin-top:8px;font-size:12.5px;color:var(--muted)}@media print{:root{--bg:#fff;--panel:#fff;--line:#cbd5e1;--ink:#0f172a;--muted:#475569;--tint:#eef2f6;--row:#f8fafc;--chart:#2656c7}body{padding:0;max-width:none}.hero,.card,.kpi{box-shadow:none}tr,h2,.card,.kpi-grid{break-inside:avoid}h2{break-after:avoid}}</style>
        <div class="hero"><h1>Cleanup Studio · {{{today:yyyy-MM-dd}}}</h1><span class="badge">{{{H(L.T("Privacy Mode"))}}} · {{{H(L.T(privacy?"Enabled":"Disabled"))}}}</span></div>
        <div class="kpi-grid" role="region" aria-label="{{{H(L.T("Summary"))}}}">
         <div class="kpi"><small>{{{H(L.T("Free space"))}}}</small><b>{{{H(FmtBytes(latestFree))}}}</b></div>
         <div class="kpi"><small>{{{H(L.T("Space trend"))}}}</small><b>{{{H(Status(state))}}}</b></div>
         <div class="kpi"><small>{{{H(L.T("System reserves"))}}}</small><b>{{{H(Engine.Size(totalReserves))}}}</b></div>
         <div class="kpi"><small>{{{H(L.T("AI Radar"))}}}</small><b>{{{H(ai==null?Status("notScanned"):Engine.Size(ai.TotalBytes))}}}</b></div>
         <div class="kpi"><small>{{{H(L.T("Health overview"))}}}</small><b>{{{startupCount}}} / {{{wingetCount}}} / {{{quarantineCount}}}</b></div>
        </div>
        <h2>{{{H(L.T("Free space"))}}} · {{{H(L.T("Samples"))}}} {{{days.Length}}}</h2>
        <div class="card chart"><svg role="img" aria-label="{{{H(L.T("Free space"))}}}" viewBox="0 0 604 140" fill="var(--chart)">{{{grid}}}{{{areaPoly}}}<polyline fill="none" stroke="var(--chart)" stroke-width="3" stroke-linecap="round" stroke-linejoin="round" points="{{{string.Join(" ",points)}}}"/>{{{dots}}}{{{projection}}}</svg>
        <div class="meta">{{{H(days.Length==0?L.T("No measurements"):$"{days[0].date:d} → {days[^1].date:d} · {days[^1].free:N0} B")}}}</div></div>
        """);
        if(reserveSvg.Length>0){
            html.Append("<h2>").Append(H(L.T("System reserves"))).Append("</h2><div class=\"card chart\">").Append(reserveSvg).Append("</div>");
        }
        html.Append("<h2>").Append(H(L.T("Recommendations"))).Append("</h2><div class=\"card\"><ul class=\"recs\">");
        foreach(var rec in recs)html.Append("<li>").Append(H(rec)).Append("</li>");
        html.Append("</ul></div>");
        foreach(var (label,rows) in sections.Reverse()){
            html.Append("<h2>").Append(H(L.T(label))).Append(" · ").Append(rows.Length).Append("</h2><div class=\"card\"><table>");
            foreach(var row in rows)
                html.Append("<tr><td>").Append(H(SafeText(row.Name))).Append("</td><td>").Append(H(SafeText(row.Detail))).Append("</td></tr>");
            html.Append("</table></div>");
        }
        return html.Append("</html>").ToString();
    }
}
