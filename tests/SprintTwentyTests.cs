using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Pkcs;
using System.Text.Json;
using CleanupStudio;

internal static class SprintTwentyTests {
    internal static void Run(Action<bool,string> check){
        var temp=Directory.CreateTempSubdirectory("CleanupS20-Fixture-");
        try{
            var data=AppSettings.AppDataDirectory(temp.FullName);
            FileGuard.CreateSettingsDirectory(data);
            string gh=Path.Combine(data,"github-tracked.json");
            File.WriteAllText(gh,"""[{"Repo":"sample/ok","note":"kept"},{"Repo":"https://user:token@example.test"},{"Repo":"bad"}]""");
            var invalid=StoredReferences.Inspect(data,"github");
            check(invalid.Length==2&&invalid.All(x=>x.removable),"GitHub invalid rows are individually reviewable");
            var first=invalid[0];
            File.WriteAllText(gh,"""[{"Repo":"sample/ok"},{"Repo":"sample/new"},{"Repo":"bad"}]""");
            check(!StoredReferences.Remove(data,first),"GitHub changed since confirmation");
            check(StoredReferences.Remove(data,StoredReferences.Inspect(data,"github").Single()),"Remove one invalid GitHub row");
            check(File.ReadAllText(gh).Contains("sample/new"),"Other GitHub entries are preserved");
            string missing=Path.Combine(temp.FullName,"gone");
            string roots=Path.Combine(data,"venv-roots.json");
            StoredReferences.RememberRoot(data,temp.FullName);
            StoredReferences.RememberRoot(data,temp.FullName);
            using(var doc=JsonDocument.Parse(File.ReadAllText(roots)))check(doc.RootElement.GetArrayLength()==1,"Remember venv root without duplicates");
            string RootList()=>JsonSerializer.Serialize(new[]{temp.FullName,missing,temp.FullName});
            File.WriteAllText(roots,RootList());
            var references=StoredReferences.Inspect(data,"venv");
            check(references.Any(r=>r.state=="duplicate"&&!r.removable),"Duplicate venv root reported without auto-removal");
            var stale=references.Single(r=>r.state=="missing");
            Directory.CreateDirectory(missing);
            check(!StoredReferences.Remove(data,stale),"Venv root reappearing after preview is preserved");
            Directory.Delete(missing);
            check(StoredReferences.Remove(data,stale),"Delete exact missing venv reference");
            check(!File.ReadAllText(roots).Contains("gone"),"Removed root is absent from store");
            RpcContractTests.Verify("Trust","Reference",first);
            check(true,"Reference response casing and schema");
            var row=new Shell.UndoRow("reg",Guid.NewGuid().ToString("N"),"Fixture",DateTime.UtcNow);
            string key=Shell.TimelineLink(row);
            RpcContractTests.Verify("Undo","Entry",Shell.TimelineRow(Guid.NewGuid(),row));
            check(key==AuditLogStore.Link("reg",row.Key),"Persistent undo link matches even with fresh RPC row id");
            check(Shell.TimelineLink(row with {Kind="history"})==null,"History rows never resolve as undo targets");
            check(Shell.TimelineLink(row with {Key="other"})!=key,"Removed undo entry cannot match another record");
            RpcContractTests.Verify("RuleEditor","Rule",Shell.RuleWire("fixture",new("Fixture",temp.FullName,"*.tmp",30,false,1)));
            check(true,"Custom rule row casing and types match UI");
            RpcContractTests.Verify("Environment","QueueReport",Shell.MigrationWire(new(1,0,1,0,[new("Fixture","Failed","failed",true)])));
            check(true,"Migration report casing and nested result match UI");
            RpcContractTests.Verify("Hub","StartupRow",Shell.StartupWire(Guid.NewGuid(),new StartupItem{Name="Fixture",Command="sample.exe"}),allowEmptyArrays:true);
            check(true,"Startup response casing and types match UI");
            var packages=new[]{new Package{Manager="npm",Id="demo",Name="Fixture"}};
            RpcContractTests.Verify("Hub","QueuePreview",Shell.QueueWire(packages,false,12345));
            check(true,"Update execution plan matches UI schema");
            var privatePlan=JsonSerializer.SerializeToElement(Shell.QueueWire(packages,true,12345));
            check(privatePlan.GetProperty("commands").GetArrayLength()==0&&!privatePlan.ToString().Contains("Fixture"),"Private update plan suppresses targets and commands");
            var audit=new AuditLogStore(temp.FullName);
            const string canary="=HYPERLINK C:\\Users\\canary S-1-5-21-666 https://token@example.test/?secret=CANARY \u202e";
            audit.Append("cleanup",1,918273,"ok",true,canary,key);
            var events=audit.Load(true);
            check(events.Single().UndoKey==key,"Private audit row retains opaque undo link");
            RpcContractTests.Verify("Trust","AuditRow",Shell.AuditRow(events.Single()));
            check(true,"Audit response casing and schema");
            var cli=new Cli.Inputs(temp.FullName,temp.FullName,temp.FullName,()=>null,(_,_)=>"{}");
            foreach(string format in new[]{"csv","json","html"}){
                foreach(bool privacy in new[]{false,true}){
                    string output=Path.Combine(temp.FullName,"audit-"+privacy+"."+format);
                    string[] args=["--audit-export","--format",format,"--output",output,"--silent"];
                    if(privacy)args=[..args,"--privacy"];
                    check(Cli.Run(args,inputs:cli)==0,"CLI exports "+format+" "+privacy);
                    var content=File.ReadAllText(output);
                    foreach(string part in new[]{"HYPERLINK","canary","S-1-5","example.test","CANARY","\u202e",key})
                        check(!content.Contains(part,StringComparison.Ordinal),"Audit export excludes private field "+format);
                    check(content.Contains("918273")&&(format!="html"||content.Contains("default-src 'none'")),"CLI retains safe audit fields");
                }
            }
            foreach(string[] args in new string[][]{["--audit-export"],["--audit-export","--format","txt"],["--audit-export","--audit-export","--format","csv"],["--audit-export","--format","csv","--apps-json"]})
                check(Cli.Run(args,inputs:cli)==2,"Audit CLI rejects invalid syntax");
            var random=new Random(2001);
            for(int i=0;i<256;i++){
                string secret="CANARY\u202e"+random.Next();
                var input=new AuditEntry{Kind=secret,Status=secret,Detail=secret,UndoKey=secret,Utc=DateTime.UtcNow.ToString("O")};
                var output=AuditLogStore.TimelineExport([input],"","",0,i%2==0?"csv":"html",DateTime.UtcNow);
                if(output.Contains("CANARY",StringComparison.Ordinal))throw new InvalidDataException();
            }
            check(true,"Audit exporter fuzzed with 256 private metadata mutations");
            var now=DateTimeOffset.UtcNow;
            using var rsa=RSA.Create(2048);
            var request=new CertificateRequest("CN="+new string('A',90)+"\u202eExample",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var cert=request.CreateSelfSigned(now.AddDays(-10),now.AddDays(-1));
            using var chain=new X509Chain();
            chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.DisableCertificateDownloads=true;
            chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck;
            check(!chain.Build(cert),"Synthetic expired and untrusted certificate does not verify");
            check(chain.ChainStatus.Any(x=>x.Status.HasFlag(X509ChainStatusFlags.NotTimeValid)),"Synthetic certificate expiration detected");
            check(chain.ChainStatus.Any(x=>x.Status.HasFlag(X509ChainStatusFlags.UntrustedRoot)||x.Status.HasFlag(X509ChainStatusFlags.PartialChain)),"Synthetic root is untrusted");
            using var secondKey=RSA.Create(2048);
            var secondRequest=new CertificateRequest("CN=Cleanup Studio fixture signer",secondKey,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            using var secondCert=secondRequest.CreateSelfSigned(now.AddDays(-1),now.AddDays(1));
            var signed=new SignedCms(new ContentInfo(new byte[]{1,2,3}));
            signed.ComputeSignature(new CmsSigner(cert),silent:true);
            signed.ComputeSignature(new CmsSigner(secondCert),silent:true);
            var decoded=new SignedCms();
            decoded.Decode(signed.Encode());
            decoded.CheckSignature(verifySignatureOnly:true);
            check(decoded.SignerInfos.Count==2,"Synthetic CMS round-trips two verified signatures without OS trust");
            check(decoded.SignerInfos.Cast<SignerInfo>().Select(s=>s.Certificate.Thumbprint).Distinct().Count()==2,
                "Multiple signatures retain independent signer certificates");
            string cn=cert.GetNameInfo(X509NameType.SimpleName,false);
            check(cn.Length>64&&AuthenticodeVerifier.CatalogName((cn+'\0').ToCharArray(),(uint)(cn.Length+1))==null,"Real certificate CN bidi rejected by publisher parser");
        }finally{temp.Delete(true);}
    }
}
