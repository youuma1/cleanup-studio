using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CleanupStudio;

internal static class SprintNineteenTests {
    internal static void Run(Action<bool,string> check){
        var root=Directory.CreateTempSubdirectory("CleanupS19-");
        try{
            var path=Path.Combine(root.FullName,$"task-backup-{Guid.NewGuid():N}.xml");
            string State()=>SelfDiagnostics.Inspect(root.FullName,DateTime.UtcNow,default).Single(r=>r.Key=="tasks").State;
            foreach(string xml in new[]{"<Task/>","<Task><Settings/></Task>","<task/>","<Task>","<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///canary'>]><Task>&x;</Task>"}){
                File.WriteAllText(path,xml);
                check(State()==(xml is "<Task/>" or "<Task><Settings/></Task>"?"legacy-unhashed":"corrupt"),"Legacy XML "+xml.Length);
            }
            foreach(int n in new[]{0,1,4095,4096,4097,8192,int.MaxValue})
                check((LeftoverScanner.ShellDataLimit(n)!=null)==(n>4096),"ShellNew binary limit "+n);
            foreach(char c in new[]{'\u202e','\u2067','\u200f','\u0001','\r','\n','\0'})
                check(AuthenticodeVerifier.CatalogName(['A',c,'\0'],3)==null,"Catalog publisher rejects U+"+((int)c).ToString("X4"));
            check(AuthenticodeVerifier.CatalogName(new char[512],513)==null,"Catalog truncated long name");
            check(CleanupStudio.Program.Preflight(["--sig-check","relative.exe"],()=>throw new InvalidOperationException())==2,
                "Signature diagnostics reject relative paths before portable settings initialization");
            var now=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc);
            File.WriteAllText(Path.Combine(root.FullName,"disk-bookmarks.json"),JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string,string>{{"a",root.FullName},{"b",Path.Combine(root.FullName,"missing")}}));
            File.WriteAllText(Path.Combine(root.FullName,"github-tracked.json"),"""[{"Repo":"sample/project"},{"Repo":"https://canary@example.test/secret"}]""");
            var health=SelfDiagnostics.Inspect(root.FullName,now,default);
            foreach(string key in new[]{"bookmarks","github"})
                check(health.Single(x=>x.Key==key) is {State:"stale-reference",Count:1,Resettable:false},"Private stale reference count "+key);
            var secret=new[]{"C:\\Users\\PrivateUser\\token.txt","S-1-5-21-8796134","https://ghp_canary@github.com","?token=CANARY","=HYPERLINK(1)","private\u202e"};
            var random=new Random(1901);
            foreach(var (kind,section) in new[]{("cleanup","cleanup"),("update-check","updates"),("vault","quarantine"),("shellnew","registry"),("startup","startup"),("ai","ai"),("rules","rules"),("undo","other")}){
                foreach(int days in new[]{0,7,30,90}){
                    var utc=now.AddDays(-8);
                    var entry=new AuditEntry{Kind=kind,Status="ok",Utc=utc.ToString("O"),Count=1,Bytes=42,Detail=string.Join(" ",secret),Id=secret[1]};
                    foreach(string format in new[]{"csv","json","html"}){
                        var result=AuditLogStore.TimelineExport([entry],section,kind=="undo"?"restored":"ok",days,format,now);
                        check(!secret.Any(result.Contains)&&result.Contains("42")==(days!=7)&&(format!="html"||result.Contains("default-src 'none'")),
                            $"Filtered private audit {kind} {days} {format}");
                    }
                }
            }
            for(int i=0;i<256;i++){
                string canary="CANARY"+random.Next()+"\u202e";
                var e=new AuditEntry{Utc=now.ToString("O"),Detail=canary,Id=canary,Kind=canary,Status=canary};
                var output=AuditLogStore.TimelineExport([e],"","",0,"json",now);
                if(output.Contains(canary,StringComparison.Ordinal)||output.Contains("CANARY",StringComparison.Ordinal))throw new InvalidDataException();
            }
            check(true,"Audit exporter rejects 256 seeded metadata canaries");
            var packages=new[]{new Package{Manager="npm",Id="demo"},new Package{Manager="pip",Id="pip"},new Package{Manager="WinGet",Id="Demo.App"},new Package{Manager="Cargo",Id="demo"}};
            check(packages.OrderBy(UpdateAdvisor.QueueRank).Select(x=>x.Manager).SequenceEqual(["pip","WinGet","Cargo","npm"]),"Queue uses execution tier and prioritizes pip");
            foreach(string id in new[]{"-x","abc;echo","abc&echo","https://example.test/a","abc\r\nx","abc$(echo)"}){
                check(UpdateAdvisor.PreviewCommand(new Package{Manager="npm",Id=id})==null,"Queue command rejects shell metacharacters");
            }
            check(UpdateAdvisor.PreviewCommand(packages[2])=="winget upgrade --id Demo.App --exact","Queue command is exact");
            RpcContractTests.VerifyDuplicate(new Shell.DuplicateGroupDto("hash",[new(Guid.NewGuid(),"fixture",1,true,false,null,false)]));
            check(true,"Duplicate group and nested row match the UI schema");
            RpcContractTests.Verify("Hub","ShellNewRow",new ShellNewRow(".big","Data",reason:LeftoverScanner.ShellDataLimit(4097)));
            check(true,"Oversized ShellNew row matches the UI schema");
            RpcContractTests.Verify("Hub","SendToRow",new LeftoverScanner.SendToRow("Example.lnk","Signed","Example"));
            check(true,"Signed SendTo row matches the UI schema");
            var row=Shell.PackageRow(packages[2],Guid.NewGuid());
            var response=JsonSerializer.SerializeToElement(row);
            foreach(string name in new[]{"id","manager","name","pinned","localPin","reviewDue","ignoredVersion"}){
                check(response.TryGetProperty(name,out _)&&!response.TryGetProperty(name.ToUpperInvariant(),out _),"Update policy output casing "+name);
            }
        }finally{root.Delete(true);}
    }
}
