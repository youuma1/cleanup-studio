using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CleanupStudio;

internal static class SprintEighteenTests {
    internal static void Run(Action<bool,string> check,Action<Action,string> reject){
        RpcContractTests.Inventory(check);
        var folder=Directory.CreateTempSubdirectory("Аудит (студия) ");
        try{
            string root=folder.FullName,id=Guid.NewGuid().ToString("N");
            string FileAt(string name)=>Path.Combine(root,name);
            string State(string key)=>SelfDiagnostics.Inspect(root,DateTime.UtcNow,default).Single(x=>x.Key==key).State;
            void Write(string file,object value)=>File.WriteAllText(FileAt(file),JsonSerializer.Serialize(value));
            void Index(string file,string sha)=>Write(file,new Dictionary<string,Shell.RegBackup>{{id,new(DateTime.UtcNow,sha)}});
            foreach(var (kind,value) in new[]{("FileName","Example.tpl"),("Data","0001AFFF"),("Command","\"C:\\SampleVendor\\Writer.exe\" \"%1\"")}){
                var r=new Shell.Remnant(@"Software\Classes\.fixture\ShellNew",value,kind,"shellnew");
                string path=FileAt(kind+".reg");
                bool removed=false;
                Shell.BackupValue(r,path,()=>true,()=>removed=true,sha=>Index("registry-undo.json",sha));
                var bytes=File.ReadAllBytes(path);
                check(removed&&bytes[0]==255&&bytes[1]==254,kind+" backed up before removal");
                check(Shell.ParseBackup(bytes,Shell.HashReg(bytes))==r,kind+" exact restore");
                int reads=0;
                reject(()=>Shell.BackupValue(r,FileAt(kind+"-race.reg"),()=>++reads<3,()=>throw new Exception()),kind+" rejects stale value");
                string indexed=FileAt("restore-"+id+".reg");
                File.Copy(path,indexed,true);
                check(State("registry")=="valid",kind+" journal digest");
                File.WriteAllBytes(indexed,bytes[..^2]);
                check(State("registry")=="hash-mismatch",kind+" truncation");
            }
            foreach(var (kind,value) in new[]{("FileName",@"..\bad"),("Command","cmd /c echo"),("Data","gg"),("Data","A"),("Command","\"C:\\Windows\\cmd.exe\" \"%1\"")})
                check(!LeftoverScanner.SafeShellValue(kind,value),"Reject unsafe "+kind+" "+value.Length);
            string task=FileAt("task-backup-"+id+".xml");
            Index("task-undo.json",new string('A',64));
            check(State("tasks")=="missing","Missing XML backup");
            foreach(string xml in new[]{"<Task/>","<Task>","<Other/>","<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///S18-canary'>]><Task>&x;</Task>"}){
                File.WriteAllText(task,xml);
                Index("task-undo.json",Shell.HashReg(File.ReadAllBytes(task)));
                check(State("tasks")== (xml=="<Task/>"?"valid":"corrupt"),"Task XML shape "+xml.Length);
            }
            File.WriteAllText(task,"<Task/>");
            check(State("tasks")=="hash-mismatch","Substituted XML");
            string model=Directory.CreateDirectory(FileAt("S18-canary")).FullName;
            Write("ai-relocations.json",new Dictionary<string,Shell.RelocationEntry>{{id,new(FileAt("link"),model,null,"Example","S18-canary",1,1,new string('A',64),"committed",DateTime.UtcNow)}});
            check(State("relocations")=="missing","Missing model junction");
            FileGuard.CreateJunction(FileAt("link"),model);
            try{check(State("relocations")=="valid","Model junction and target accessible");}
            finally{FileGuard.DeleteJunction(FileAt("link"));}
            Directory.Delete(model);
            check(State("relocations")=="missing","Model directory missing");
            File.WriteAllText(FileAt("ai-relocations.json"),"{");
            check(State("relocations")=="corrupt","Broken relocation JSON");
            var items=Directory.CreateDirectory(FileAt(@"Quarantine\items"));
            var entry=new QuarantineEntry{Id=id,OriginalPath="S18-canary",FileCount=1,SizeBytes=1};
            void Vault(params QuarantineEntry[] entries)=>Write(@"Quarantine\manifest.json",new QuarantineManifest{Version=1,Entries=entries});
            Vault(entry);
            check(State("vault")=="missing","Absent quarantine payload");
            File.WriteAllBytes(Path.Combine(items.FullName,id),[1]);
            check(State("vault")=="valid","Quarantine metadata matches payload");
            File.WriteAllBytes(Path.Combine(items.FullName,id),[]);
            check(State("vault")=="corrupt","Truncated quarantine payload");
            Vault();
            check(State("vault")=="corrupt","Unindexed quarantine payload");
            Vault(entry,entry);
            check(State("vault")=="corrupt","Duplicate quarantine id");
            entry.Id="../other";
            Vault(entry);
            check(State("vault")=="corrupt","Traversal in quarantine id");
            check(SelfDiagnostics.PreviewReset(root,DateTime.UtcNow).Length==0,"No rollback journal can be reset");
            string json=JsonSerializer.Serialize(SelfDiagnostics.Inspect(root,DateTime.UtcNow,default));
            check(!json.Contains("S18-canary")&&!json.Contains(id)&&!json.Contains(root),"Self-check emits no private identifiers");
            File.WriteAllText(FileAt("registry-undo.json"),"{");
            check(State("registry")=="corrupt","Invalid registry journal");
            Index("registry-undo.json",new string('A',64));
            File.Delete(FileAt("restore-"+id+".reg"));
            check(State("registry")=="missing","Missing registry copy");
            var rules=new UpdateIgnoreStore(root);
            var pkg=new Package{Manager="Scoop",Id="git",Name="git"};
            foreach(string version in new[]{"","2.1"}){
                rules.Set(pkg,version,"S18",14);
                foreach(int days in new[]{30,90,0}){
                    var old=rules.Load().Single();
                    rules.Review(old,days);
                    var next=rules.Load().Single();
                    check(next.Version==version&&next.Reason=="S18"&&next.ReviewOn==(days==0?(DateOnly?)null:DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days)),"Review preserves restriction "+version+" "+days);
                    reject(()=>rules.Review(old,14),"Stale policy "+version+" "+days);
                }
            }
            var random=new Random(1801);
            var reg=File.ReadAllBytes(FileAt("Command.reg"));
            for(int i=0;i<256;i++){
                var bytes=(byte[])reg.Clone();
                bytes[random.Next(bytes.Length)]^=(byte)random.Next(1,256);
                try{Shell.ParseBackup(bytes,Shell.HashReg(bytes));}
                catch(Exception e) when(e is IOException or FormatException or ArgumentException){}
                var name=new[]{(char)random.Next(1,32),'x','\0'};
                if(AuthenticodeVerifier.CatalogName(name,(uint)random.Next(8))!=null)throw new InvalidDataException();
            }
            check(AuthenticodeVerifier.CatalogName(['A','B','\0'],3)=="AB","Catalog publisher and 256 seeded mutations");
            string script=FileAt("Сценарий (проверка).ps1");
            FileGuard.WriteNewText(script,".ps1",MaintenanceAudit.Script);
            foreach(string mode in new[]{"ok","fail"}){
                string output=Directory.CreateDirectory(FileAt(mode)).FullName;
                var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root,RedirectStandardOutput=true,RedirectStandardError=true,
                    ArgumentList={"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script,"-Executable",Environment.ProcessPath,"-OutputDirectory",output}
                };
                start.Environment["CLEANUP_AUDIT_FIXTURE"]=mode;
                using var process=Process.Start(start);
                if(!process.WaitForExit(30000)){process.Kill(true);throw new TimeoutException();}
                check(process.ExitCode==(mode=="ok"?0:1)&&process.StandardError.ReadToEnd().Length==0,"PowerShell audit exit "+mode);
                var reports=Directory.GetFiles(Directory.GetDirectories(output).Single());
                check(reports.Length==3,"Only three audit reports "+mode);
                foreach(var path in reports){
                    var report=File.ReadAllText(path);
                    using var doc=JsonDocument.Parse(report);
                    check(!report.Contains("S18-canary")&&doc.RootElement.GetProperty("privacy").GetBoolean()&&
                        doc.RootElement.GetProperty("report").GetString()=="--"+Path.GetFileNameWithoutExtension(path)+(path.EndsWith("self-check.json",StringComparison.Ordinal)?"":"-json"),"Private report "+Path.GetFileName(path));
                }
            }
        }finally{folder.Delete(true);}
    }
}
