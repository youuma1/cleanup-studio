using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class PrivacyTests {
    internal static void Run(string root){
        const string user="PrivateUser7f8", model="PrivateWeights40", reason="PrivateError532";
        string dir=Directory.CreateDirectory(Path.Combine(root,"privacy")).FullName;
        string profile=Path.Combine(dir,user);
        string models=Directory.CreateDirectory(Path.Combine(profile,".lmstudio","models")).FullName;
        string path=Path.Combine(models,model+".gguf");
        File.WriteAllBytes(path,new byte[4096]);
        var scan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=profile,MinModelBytes=1,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
        },default);
        var item=scan.Items.Single(x=>x.Path==path&&x.Platform=="LM Studio");
        if(!item.Name.Contains(model))throw new InvalidOperationException("Missing model name in privacy fixture");
        string error=new IOException(reason+" "+path).Message;
        void CheckPrivate(string text,string channel){
            foreach(string secret in new[]{user,model,reason})
                if(text.Contains(secret,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Private data in "+channel);
        }

        string raw=JsonSerializer.Serialize(new{
            id=47,result=new{
                rows=new[]{new{id=item.Id,name=item.Name,path=item.Path,bytes=item.SizeBytes}},
                errorCode="fileBusy",errorPath=path,
                errorDetails=new[]{new{path,error,detail=item.Name}}
            }
        });
        string payload=PrivacyPolicy.FilterJson(raw);
        CheckPrivate(payload,"AI response");
        using(var response=JsonDocument.Parse(payload)){
            var res=response.RootElement.GetProperty("result");
            var row=res.GetProperty("rows")[0];
            if(response.RootElement.GetProperty("id").GetInt32()!=47||
               res.GetProperty("errorCode").GetString()!="fileBusy"||
               res.GetProperty("errorPath").GetString()!="••••"||
               row.GetProperty("id").GetGuid()!=item.Id||row.GetProperty("bytes").GetInt64()!=4096)
                throw new InvalidOperationException("Private response lost RPC id, errorCode, model id or size, or missed errorPath redaction");
        }

        var winget=new PackageScan{Failed=true,Status=error,Partial=true};
        string listing=JsonSerializer.Serialize(Shell.WinGetListing(new(),winget));
        if(!listing.Contains(reason))throw new InvalidOperationException("Missing WinGet diagnostic");
        string privateListing=PrivacyPolicy.FilterJson(listing);
        CheckPrivate(privateListing,"WinGet stderr");
        using(var response=JsonDocument.Parse(privateListing)){
            var result=response.RootElement;
            if(result.GetProperty("state").GetString()!="error"||!result.GetProperty("partial").GetBoolean())
                throw new InvalidOperationException("Private WinGet response lost state");
        }
        winget.Failed=false;
        CheckPrivate(JsonSerializer.Serialize(Shell.WinGetListing(new(),winget)),"successful WinGet check");

        var audit=new AuditLogStore(dir);
        audit.Append("ai",1,item.SizeBytes,"ok",true,item.Path);
        audit.Append("ai",0,0,error,false,item.Name);
        audit.Append(item.Name,0,0,"partial",false,error);
        audit.Append("uninstall",1,0,"ok",false,item.Name);
        var entries=audit.Load(privacy:true);
        if(entries.Length!=4||entries.Sum(e=>e.Bytes)!=item.SizeBytes||!entries.Any(e=>e.Kind=="uninstall"))
            throw new InvalidOperationException("Private audit lost entries, uninstall kind or byte counts");
        CheckPrivate(JsonSerializer.Serialize(entries),"audit DTO");
        foreach(bool json in new[]{true,false}){
            string file=Path.Combine(dir,json?"audit.json":"audit.txt");
            audit.SaveExport(file,privacy:true,json:json);
            string body=File.ReadAllText(file);
            if(!body.Contains("4096"))throw new InvalidOperationException("Missing audit totals");
            CheckPrivate(body,"audit "+Path.GetExtension(file));
            string report=ReportExporter.Render(true,json,[],new(){[path]=4096},new(){
                ["Quarantine"]=[new(path,item.Name)],[item.Name]=[new(item.Name,error)]
            });
            if(!report.Contains("Quarantine"))throw new InvalidOperationException("Missing report section");
            CheckPrivate(report,json?"JSON report":"HTML report");
        }
        // Streaming FilterJson edge cases: nested string arrays, errorDetails, escaped keys, dict preservation
        string complex=JsonSerializer.Serialize(new {
            jsonrpc="2.0",id=77,
            dict=new {name="Name",path="Path"},
            activeProcesses=new[]{user,"ollama.exe"},
            errorDetails=new[]{path},
            files=new[]{new[]{path}},
            nested=new {bytes=12345,ok=true,info=error,kind="model"}
        });
        string filtered=PrivacyPolicy.FilterJson(complex);
        CheckPrivate(filtered,"streaming FilterJson complex");
        using(var doc=JsonDocument.Parse(filtered)){
            var r=doc.RootElement;
            if(r.GetProperty("dict").GetProperty("name").GetString()!="Name"||
               r.GetProperty("dict").GetProperty("path").GetString()!="Path"||
               r.GetProperty("activeProcesses")[0].GetString()!="••••"||
               r.GetProperty("errorDetails")[0].GetString()!="••••"||
               r.GetProperty("files")[0][0].GetString()!="••••"||
               r.GetProperty("nested").GetProperty("bytes").GetInt64()!=12345||
               r.GetProperty("nested").GetProperty("kind").GetString()!="model")
                throw new InvalidOperationException("Streaming FilterJson altered structure or missed redaction");
        }
        var diagEnv=new UpdateSources.ProbeEnv(profile,Path.Combine(profile,"AppData","Local"),
            Path.Combine(profile,"AppData","Roaming"),Path.Combine(dir,"PF"),Path.Combine(dir,"PD"),
            Path.Combine(profile,"Documents"),Path.Combine(dir,"Sys32"),_=>null);
        var diag=SupportDiagnostics.Collect("2.0.0","Lite",false,env:diagEnv,winGetAvailable:false);
        CheckPrivate(SupportDiagnostics.FormatText(diag,diagEnv,user,"HOST-"+user),"support diagnostics text");
        CheckPrivate(SupportDiagnostics.FormatJson(diag,diagEnv,user,"HOST-"+user),"support diagnostics json");
        Console.WriteLine("PASS Privacy Mode protects AI responses, audit history and exports");
    }
}
