using System;
using System.ComponentModel;
using System.IO;
using System.Linq;

namespace CleanupStudio;
internal static class HardeningTests {
    internal static void Run(string dir,string manifest,Action<bool,string> check,Action<Action,string> reject){
        foreach(var flag in new[]{"--help","--version"})
            check(Program.Preflight([flag],()=>throw new Exception("unexpected privilege check"))==0,flag+" before elevation guard");
        foreach(string[] args in new string[][]{[],["--probe"],["--portable"],["--visible-timing"],["--help","--portable"],["--version","--probe"]})
            check(Program.Preflight(args,()=>true)==5,"elevated UI blocked "+string.Join(" ",args));

        check(Program.Preflight([],()=>false)==null,"normal UI allowed");
        check(Program.Preflight([],()=>throw new UnauthorizedAccessException())==5,"unknown token blocks UI");
        var vault=new QuarantineStore(Path.Combine(dir,"hardening"));
        FileGuard.CreateSettingsDirectory(vault.RootDirectory);
        foreach(var bad in new[]{""," ",manifest[..^2],manifest.Replace("4294967297","false"),
            """{"Version":1,"Entries":[null]}""","""{"Version":1,"Entries":{}}"""}){
            File.WriteAllText(vault.ManifestPath,bad);
            reject(()=>{
                try{vault.ListEntries();}
                catch(ArgumentException e) when(e.InnerException is System.Text.Json.JsonException){throw new InvalidDataException("JSON",e);}
            },"invalid quarantine manifest");
            check(File.ReadAllText(vault.ManifestPath)==bad,"bad manifest unchanged");
        }
        File.WriteAllText(vault.ManifestPath,"""{"Version":1,"Entries":[]}""");
        void Locked(Action action,string name){
            try{action();}
            catch(Win32Exception e) when(e.NativeErrorCode==32){check(true,name);return;}
            catch(IOException e) when((e.HResult&65535)==32){check(true,name);return;}
            throw new Exception(name);
        }
        using(var lease=File.Open(vault.ManifestPath,FileMode.Open,FileAccess.Read,FileShare.None))
            Locked(()=>vault.ListEntries(),"locked manifest refuses read");
        var folder=Path.Combine(dir,new string('a',120),new string('b',120));
        Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"東京 [файл] # & %.txt");
        File.WriteAllText(file,"☃");
        var entry=FileGuard.Capture(file);
        reject(()=>FileGuard.TryRecycleDuplicate(entry,"",default),"Shell duplicate transfer remains disabled");
        using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            Locked(()=>FileGuard.OpenRegularRead(file,false).Dispose(),"locked long path");
        var item=vault.QuarantineFile(file,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        check(!File.Exists(file)&&vault.ListEntries().Single().OriginalPath==file,"long Unicode quarantine");
        vault.RestoreEntry(item.Id,default);
        check(File.ReadAllText(file)=="☃"&&vault.ListEntries().Length==0,"long Unicode restore");
    }
}
