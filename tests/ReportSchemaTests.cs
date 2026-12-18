using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using CleanupStudio;

internal static class ReportSchemaTests {
    internal static void Benchmark(){
        var rows=Enumerable.Range(0,10000).Select(i=>new ReportExporter.Row(
            $@"C:\Synthetic\Archive & Backup\file-{i}.zip","2026-01-01 · 1024 B")).ToArray();
        foreach(bool privacy in new[]{false,true}){
            var runs=new (double ms,long bytes)[25];
            for(int i=-5;i<runs.Length;i++){
                long before=GC.GetAllocatedBytesForCurrentThread();
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                string html=ReportExporter.Render(privacy,false,[],new(),new(){["Quarantine"]=rows});
                var elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(start);
                long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
                Require(html.Contains(privacy?"#10000":"file-9999.zip"),"benchmark missing last row");
                if(i>=0)runs[i]=(elapsed.TotalMilliseconds,allocated);
            }
            Console.WriteLine($"privacy={privacy} median ms={runs.OrderBy(r=>r.ms).ElementAt(12).ms:F3} allocated={runs.OrderBy(r=>r.bytes).ElementAt(12).bytes}");
        }
    }

    static void Require(bool ok,string message){
        if(!ok)throw new InvalidOperationException("Report v2: "+message);
    }

    internal static void Run(){
        const string user="ReportUser137",model="ModelSecret23",error="DeniedSecret61";
        const string path=@"C:\Users\ReportUser137\ModelSecret23";
        const long weight=7_135_789_123,loss=123_456_789;
        var today=DateTime.Today;
        var history=Enumerable.Range(0,8).Select(i=>new SpaceSample{
            Date=today.AddDays(-i),Free=(47+i)*loss+1000
        }).ToArray();
        var forecast=StorageForecast.Compute(path,history[0].Free,500L<<30,history,model,today);
        Require(forecast.Status=="declining"&&forecast.DaysUntilFull==47,"invalid fixture");
        var ai=new AiRadarResult{
            TotalBytes=2*weight,DuplicateBytes=weight,Errors=1,Skipped=1,
            Items=[new(){Name=model,Path=path,SizeBytes=weight},new(){Name=model,Path=path+"2",SizeBytes=weight}],
            ErrorDetails=[new("Ollama",path,error)]
        };
        using(var absent=JsonDocument.Parse(ReportExporter.Render(true,true,[],new(),new()))){
            Require(absent.RootElement.GetProperty("aiRadar").GetProperty("status").GetString()=="notScanned",
                "missing AI scan must not look like a successful scan");
        }

        foreach(bool json in new[]{true,false})
            Require(!ReportExporter.Render(true,json,[],new(),new(),forecast with {Status=user}).Contains(user),
                "unknown forecast status disclosed");
        string previous=L.Code;
        try{
            foreach(var lang in L.Languages.Keys){
                L.Use(lang);
                foreach(bool mask in new[]{true,false}){
                    string page=ReportExporter.Render(mask,false,[],new(),new());
                    Require(page.Contains($"<html lang=\"{lang}\">")&&page.Contains("default-src 'none'")&&
                        page.Contains("role=\"img\"")&&System.Net.WebUtility.HtmlDecode(page).Contains(L.T("Privacy Mode")+" · "+L.T(mask?"Enabled":"Disabled")),
                        "localized privacy indicator and offline policy "+lang);
                }
            }
        }finally{L.Use(previous);}
        foreach(bool privacy in new[]{true,false}){
            string Render(bool json)=>ReportExporter.Render(privacy,json,history,new(){["pagefile.sys"]=87654321},
                new(){["Startup"]=[new(path,"<script>alert(1)</script>")]},forecast,ai);
            string json=Render(true),html=Render(false);
            using var doc=JsonDocument.Parse(json);
            var root=doc.RootElement;
            Require(root.GetProperty("schemaVersion").GetInt32()==2,"schema version");
            var radar=root.GetProperty("aiRadar");
            var trend=root.GetProperty("forecast");
            Require(radar.GetProperty("status").GetString()=="partial","partial AI scan");
            Require(trend.GetProperty("status").GetString()=="declining","forecast status");
            if(privacy)foreach(string secret in new[]{user,model,error})
                Require(!json.Contains(secret)&&!html.Contains(secret),"disclosed "+secret);
            Require(!Regex.IsMatch(html,@"<(script|iframe|object|embed|link)\b|\s(src|href|on\w+)\s*=|url\s*\(|@import",
                RegexOptions.IgnoreCase),"active or externally loaded content");
            Require(html.Contains("<svg")&&Regex.Matches(html,@"<(polyline|line|path)\b").Count>=2,
                "expected inline history and projection");

            void Match(JsonElement section,string key,long expected){
                var number=section.GetProperty(key);
                Require(number.GetInt64()==expected,"incorrect JSON "+key);
                Require(Regex.IsMatch(html,$@"(?<![-0-9]){number.GetRawText()}(?![0-9])"),"HTML differs for "+key);
            }
            Match(radar,"totalBytes",ai.TotalBytes);
            Match(radar,"duplicateBytes",ai.DuplicateBytes);
            Match(trend,"currentFreeBytes",history[0].Free);
            Match(trend,"bytesPerWeek",-7*loss);
            Match(trend,"daysUntilFull",47);
            Match(root.GetProperty("reserves"),"pagefile.sys",87654321);
            var days=root.GetProperty("days");
            Require(days.GetArrayLength()==history.Length,"history count");
            for(int i=0;i<history.Length;i++)Match(days[i],"free",history[^(i+1)].Free);
        }
        Console.WriteLine("PASS ReportSchemaTests");
    }
}
