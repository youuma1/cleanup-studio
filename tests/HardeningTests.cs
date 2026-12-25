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
        check(Program.ShouldShowElevatedNotice([],true,"alice")&&Program.ShouldShowElevatedNotice(["--portable"],true,"alice"),
            "elevated notice shown for interactive GUI launches");
        check(!Program.ShouldShowElevatedNotice(["--probe"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["--timing"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["--version"],true,"alice")&&
            !Program.ShouldShowElevatedNotice(["scan"],true,"alice")&&
            !Program.ShouldShowElevatedNotice([],false,"alice")&&
            !Program.ShouldShowElevatedNotice([],true,"WDAGUtilityAccount"),
            "elevated notice suppressed for CLI, probe, non-interactive, and sandbox accounts");
        var vault=new QuarantineStore(Path.Combine(dir,"hardening"));
        FileGuard.CreateSettingsDirectory(vault.RootDirectory);
        foreach(var bad in new[]{""," ",manifest[..^2],manifest.Replace("4294967297","false"),
            """{"Version":1,"Entries":[null]}""","""{"Version":1,"Entries":{}}"""}){
            File.WriteAllText(vault.ManifestPath,bad);
            reject(()=>{
                try{vault.ListEntries();}
                catch(ArgumentException e) when(e.InnerException is System.Text.Json.JsonException){throw new InvalidDataException("JSON",e);}
            },"invalid quarantine manifest");
            check(StorageChanges.LoadSaved(dir,"last",null,Path.Combine(dir,"absent"),vault).QuarantineCount==null,"Unreadable vault is not empty");
            check(File.ReadAllText(vault.ManifestPath)==bad,"bad manifest unchanged");
        }
        File.WriteAllText(vault.ManifestPath,"""{"Version":1,"Entries":[]}""");
        foreach(string log in new[]{"pending.log","restore.log"}){
            string path=Path.Combine(vault.RootDirectory,log);
            foreach(string record in new[]{"Prepared {","Prepared null","Unknown 1","Prepared {\"Id\":\"abc\"}","Prepared {\"Id\":\"abc\",\"Id\":\"def\"}"}){
                File.WriteAllText(path,record);
                reject(()=>vault.ListEntries(),"refuse malformed "+log);
                check(File.ReadAllText(path)==record,"retain malformed "+log);
            }
            File.Delete(path);
        }
        string startup=Path.Combine(vault.RootDirectory,"startup-history.json");
        var history=new HistoryFile<Shell.Previous>(vault.RootDirectory,"startup-history.json");
        foreach(var content in new[]{"{\"a\":null}","{\"x\":{},\"x\":{}}","null","{"}){
            File.WriteAllText(startup,content);
            reject(()=>history.Load(),"malformed startup history");
        }
        foreach(var suffix in new byte[][]{[0xC3],[0xE2,0x82],[0xFF]}){
            File.WriteAllBytes(startup,suffix);
            reject(()=>history.Load(),"truncated or invalid UTF-8 history");
        }
        check(!DiskAnalyzer.ValidSnapshot(new(){Version=2,RootPath=dir,Folders=[]})&&
            !DiskAnalyzer.ValidSnapshot(new(){Version=1,RootPath=dir,Folders=[null]}),"unsupported snapshot schema or null folder");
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
        string zone=file+":Zone.Identifier";
        File.WriteAllText(zone,"[ZoneTransfer]\r\nZoneId=3");
        File.SetAttributes(file,FileAttributes.ReadOnly|FileAttributes.Hidden);
        try{
            reject(()=>vault.QuarantineFile(FileGuard.NativePath(file),QuarantineKind.Downloads,default,forceCrossVolume:true),
                "protected long extended Unicode file blocked before cross-volume copy");
            check(File.ReadAllText(zone).EndsWith("ZoneId=3")&&File.ReadAllText(file)=="☃","blocked file retains ADS and contents");
        }finally{File.SetAttributes(file,FileAttributes.Normal);}
        reject(()=>FileGuard.TryRecycleDuplicate(entry,"",default),"Shell duplicate transfer remains disabled");
        using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None))
            Locked(()=>FileGuard.OpenRegularRead(file,false).Dispose(),"locked long path");
        var item=vault.QuarantineFile(file,QuarantineKind.DiskAnalyzer,default,resolveLockOwner:false);
        check(!File.Exists(file)&&vault.ListEntries().Single().OriginalPath==file,"long Unicode quarantine");
        string purge=Path.Combine(vault.RootDirectory,"purge.log");
        foreach(var malformed in new[]{"[","null","[null]","[{\"Id\":\"abc\",\"Files\":{\"..\":\"1\"}}]"}){
            File.WriteAllText(purge,malformed);
            reject(()=>vault.PurgeEntry(item.Id,default),"invalid purge journal blocks deletion");
            check(File.Exists(Path.Combine(vault.ItemsDirectory,item.Id)),"purge failure preserves payload");
        }
        File.Delete(purge);
        vault.RestoreEntry(item.Id,default);
        check(File.ReadAllText(file)=="☃"&&vault.ListEntries().Length==0,"long Unicode restore");
    }
}
