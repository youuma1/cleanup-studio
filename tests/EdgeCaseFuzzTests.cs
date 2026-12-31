using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using CleanupStudio;
using Microsoft.Win32;

internal static class EdgeCaseFuzzTests {
    internal static void Run(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        RunIsolated(sandbox,check,reject);
        CheckStartupCommandEdgeCases(check);
        CheckTweakAndLeftoverEdgeCases(sandbox,check,reject);
    }

    internal static void RunIsolated(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        FuzzRpcParse(check);
        CheckWindowsPathEdgeCases(sandbox,check,reject);
        CheckWinGetEdgeCases(check);
    }

    static bool IsExpectedRpcError(Exception ex)=>
        ex is FormatException or JsonException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException;

    static void FuzzRpcParse(Action<bool,string> check){
        string[] corpus=[
            "",
            "   ",
            "null",
            "[]",
            "{}",
            "{\"jsonrpc\":\"2.0\"}",
            "{\"jsonrpc\":\"1.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":-5,\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":99999999999999999999,\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{},\"extra\":true}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"id\":2,\"method\":\"settings.get\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{\"a\":1}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.analyze\",\"params\":{\"drive\":\"C:\\\\\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.analyze\",\"params\":{\"drive\":123}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.getNode\",\"params\":{\"offset\":-1,\"id\":\"00000000-0000-0000-0000-000000000000\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.saveSnapshot\",\"params\":{\"name\":\"   \"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"cancel\",\"params\":{\"operationId\":0}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"unknown.method\",\"params\":{\"x\":1}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\""+new string('a',41)+"\",\"params\":{}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.saveSnapshot\",\"params\":{\"name\":\""+new string('x',70000)+"\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{\"s\":\"\uD800\"}}",
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{\"s\":\"\\uD800\"}}",
            new string('{',40)+new string('}',40),
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"disk.getLargest\",\"params\":{\"offset\":10000001}}"
        ];

        // Wrong origin must always reject.
        bool originRejected=false;
        try{Rpc.Parse("https://evil.example/","{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"settings.get\",\"params\":{}}",out _);}
        catch(FormatException){originRejected=true;}
        check(originRejected,"Fuzz: Rpc.Parse rejects foreign origin");

        int checkedCount=0;
        foreach(var sample in corpus){
            try{
                Rpc.Parse(Rpc.Page,sample,out _);
                throw new Exception("Rpc.Parse unexpectedly accepted malformed input: "+sample);
            }catch(Exception ex) when(IsExpectedRpcError(ex)){
                checkedCount++;
            }
        }

        // Deterministic seeded mutation fuzzing (120 cases).
        const string seed="{\"jsonrpc\":\"2.0\",\"id\":42,\"method\":\"disk.getNode\",\"params\":{\"offset\":0,\"id\":\"11111111-1111-1111-1111-111111111111\"}}";
        const string alphabet="{}[]:,.\"\\0123456789-eE+truefalsn \t\r\n\uD800\uDC00\uFFFD";
        var rng=new Random(20261225);
        int mutatedOk=0,mutatedRejected=0;
        for(int i=0;i<120;i++){
            var sb=new StringBuilder(seed);
            int mode=i%4;
            if(mode==0){
                int cut=rng.Next(0,sb.Length);
                sb.Length=cut;
            }else if(mode==1){
                int mutations=1+rng.Next(4);
                for(int m=0;m<mutations;m++){
                    int pos=rng.Next(sb.Length);
                    sb[pos]=alphabet[rng.Next(alphabet.Length)];
                }
            }else if(mode==2){
                int pos=rng.Next(sb.Length);
                sb.Insert(pos,new string('[',rng.Next(1,12))+new string(']',rng.Next(0,12)));
            }else{
                sb.Append(new string('"',rng.Next(1,5)));
                if(rng.Next(2)==0)sb.Insert(0,"\"id\":1,");
            }
            string payload=sb.ToString();
            try{
                Rpc.Parse(Rpc.Page,payload,out _);
                mutatedOk++;
            }catch(Exception ex) when(IsExpectedRpcError(ex)){
                mutatedRejected++;
            }
        }
        check(checkedCount==corpus.Length&&mutatedRejected>0&&mutatedOk+mutatedRejected==120,
            $"Fuzz: Rpc.Parse handled {checkedCount} malformed + 120 seeded mutations cleanly");
    }

    static void CheckWindowsPathEdgeCases(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string[] rejected=[
            @"\\?\UNC\server\share\file.txt",
            @"\\server\share\file.txt",
            @"C:\safe\CON",
            @"C:\safe\NUL.txt",
            @"C:\safe\AUX",
            @"C:\safe\PRN.log",
            @"C:\safe\COM1",
            @"C:\safe\LPT1.dat",
            @"C:\safe\CONIN$",
            @"C:\safe\CONOUT$",
            @"C:\safe\trail.",
            @"C:\safe\trail ",
            @"C:\safe\dir \file.txt",
            @"C:\safe\dir.\file.txt",
            @"relative\path.txt",
            ""
        ];
        foreach(var bad in rejected)
            reject(()=>FileGuard.NormalizePath(bad),"Path guard rejects "+bad);

        string unicode=@"\\?\C:\Тестовая_папка\日本語_모델\data.bin";
        check(FileGuard.NormalizePath(unicode)==unicode,"Path guard preserves extended Cyrillic+CJK+Hangul path");
        check(FileGuard.StripExtendedPrefix(unicode)==@"C:\Тестовая_папка\日本語_모델\data.bin","StripExtendedPrefix removes prefix on Unicode path");
        check(FileGuard.StripExtendedPrefix(@"\\?\UNC\server\share\file.txt")==@"\\?\UNC\server\share\file.txt","StripExtendedPrefix keeps UNC extended path intact");

        // Real junction loop in sandbox: FastScanner.Walk must terminate and FileGuard must block reparse deletion.
        string loopRoot=Directory.CreateDirectory(Path.Combine(sandbox,"loop-root")).FullName;
        string sub=Directory.CreateDirectory(Path.Combine(loopRoot,"sub")).FullName;
        string file=Path.Combine(sub,"keep.bin");
        File.WriteAllText(file,"keep");
        string junction=Path.Combine(sub,"cycle");
        SprintBTests.CreateJunction(junction,loopRoot);
        var totals=new ScanTotals();
        var entries=FastScanner.Walk(loopRoot,totals,default,false,false,DateTime.MinValue,false).ToList();
        check(entries.Any(e=>string.Equals(e.Path,file,StringComparison.OrdinalIgnoreCase))&&
              !entries.Any(e=>e.Path.Contains(@"\cycle\sub",StringComparison.OrdinalIgnoreCase)),
              "FastScanner.Walk terminates on junction cycle without recursing");
        var fi=new FileInfo(file);
        bool blockedJunctionDelete=false;
        try{blockedJunctionDelete=!FileGuard.TryRemoveEmptyDirectory(junction,DateTime.UtcNow);}
        catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){blockedJunctionDelete=true;}
        check(blockedJunctionDelete&&Directory.Exists(loopRoot)&&File.Exists(file),"FileGuard blocks removing junction target loop");

        // DiskAnalyzer.NormalizeFilePath / NormalizeDirKey canonical fast-path and fallback cases.
        check(DiskAnalyzer.NormalizeFilePath(@"C:\Users\Demo\file.bin")==@"C:\Users\Demo\file.bin",
            "DiskAnalyzer.NormalizeFilePath keeps canonical local path");
        check(DiskAnalyzer.NormalizeFilePath(@"\\?\C:\Тест\file.bin")==@"C:\Тест\file.bin",
            "DiskAnalyzer.NormalizeFilePath strips extended prefix on canonical path");
        check(DiskAnalyzer.NormalizeFilePath(@"C:\a\..\b\file.bin")==@"C:\b\file.bin",
            "DiskAnalyzer.NormalizeFilePath resolves dot-dot segments");
        check(DiskAnalyzer.NormalizeFilePath(@"C:/a/b/file.bin")==@"C:\a\b\file.bin",
            "DiskAnalyzer.NormalizeFilePath converts forward slashes");
        check(DiskAnalyzer.NormalizeFilePath(@"C:\a\\b\file.bin")==@"C:\a\b\file.bin",
            "DiskAnalyzer.NormalizeFilePath collapses double separators");
        check(DiskAnalyzer.NormalizeDirKey(@"C:\a\b\")==@"C:\a\b"&&DiskAnalyzer.NormalizeDirKey(@"C:\")==@"C:\",
            "DiskAnalyzer.NormalizeDirKey trims trailing slash except drive root");
        foreach(string path in new[]{@"C:\.\data",@"C:\..\data",@"C:\data\..\archive",@"C:\.config\data"}){
            check(DiskAnalyzer.NormalizeDirKey(path)==Path.GetFullPath(path),"Disk directory key matches Windows normalization for "+path);
        }
        bool invalidKeyRejected=false;
        try{DiskAnalyzer.NormalizeDirKey("C:\\bad\0path");}catch(ArgumentException){invalidKeyRejected=true;}
        check(invalidKeyRejected,"Disk directory key rejects embedded NUL");
        string longPath=@"C:\"+string.Join('\\',Enumerable.Repeat("segmentname",25));
        check(longPath.Length>248&&DiskAnalyzer.NormalizeFilePath(longPath.Replace('\\','/'))==longPath,
            "DiskAnalyzer.NormalizeFilePath normalizes slashes on >248 char path");
    }

    static void CheckWinGetEdgeCases(Action<bool,string> check){
        var ansiTable=
            "\x1B[32mName                Id                     Version   Available  Source\x1B[0m\r\n"+
            "-----------------------------------------------------------------------\r\n"+
            "\x1B[1mDemo App\x1B[0m            Vendor.DemoApp         1.0.0     1.2.0      winget\r\n"+
            "Evil Pkg            bad;calc.exe           1.0.0     2.0.0      winget\r\n"+
            "Bad Source          Vendor.BadSrc          1.0.0     2.0.0      win;get\r\n"+
            "Truncated";
        var scan=WinGet.Parse(ansiTable,0,truncated:true);
        check(scan.Packages.Count==1&&scan.Packages[0].Id=="Vendor.DemoApp"&&scan.Status.Contains("Часть списка",StringComparison.Ordinal),
            "WinGet.Parse strips ANSI, drops unsafe IDs/sources, flags truncated output");

        var negativeCode=WinGet.Parse("",unchecked((int)0x8A150099));
        check(negativeCode.Packages.Count==0&&negativeCode.Status.Contains("0x8A150099",StringComparison.Ordinal),
            "WinGet.Parse formats negative/unknown exit code");

        var pinBad=WinGet.ParsePinList("Unrecognized command",unchecked((int)0x80070001));
        check(!pinBad.Supported,"WinGet.ParsePinList marks unsupported command");
        var pinNegative=WinGet.ParsePinList("",unchecked((int)0x8A150077));
        check(pinNegative.Status.Contains("0x8A150077",StringComparison.Ordinal),"WinGet.ParsePinList formats unknown error code");

        var pinTable=
            "Name        Id                  Version   Source   Pin type\r\n"+
            "------------------------------------------------------------\r\n"+
            "Sample      Vendor.Sample       2.0.0     winget   Blocking\r\n"+
            "Unsafe      ../evil             1.0.0     winget   Blocking\r\n";
        var pins=WinGet.ParsePinList(pinTable,0);
        check(pins.Pins.Count==1&&pins.Pins[0].Id=="Vendor.Sample","WinGet.ParsePinList filters unsafe package IDs");

        var showCjk=WinGet.ParseShowOutput("Vendor.Cjk",
            "\x1B[36mバージョン：2.3.4\x1B[0m\r\n発行元：Example Corp\r\nホームページ：https://example.invalid\r\nライセンス：MIT\r\n説明：テスト\r\n",0);
        check(showCjk.Success&&showCjk.Version=="2.3.4"&&showCjk.Publisher=="Example Corp"&&
              showCjk.License=="MIT"&&showCjk.Description=="テスト",
              "WinGet.ParseShowOutput handles ANSI and fullwidth CJK colon");
    }

    static void CheckStartupCommandEdgeCases(Action<bool,string> check){
        string sysRoot=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string localApp=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        check(StartupManager.ExtractExecutablePath("cmd /c echo hello")=="cmd",
            "StartupManager isolates bare cmd interpreter");
        check(StartupManager.ExtractExecutablePath("rundll32.exe shell32.dll,Control_RunDLL")=="rundll32.exe",
            "StartupManager isolates rundll32 interpreter");
        check(StartupManager.ExtractExecutablePath(@"C:\Program Files\My App\launcher.exe --silent --profile test")==
              @"C:\Program Files\My App\launcher.exe",
              "StartupManager parses unquoted path with spaces");
        check(string.Equals(StartupManager.ExtractExecutablePath("\"%SystemRoot%\\System32\\notepad.exe\" C:\\doc.txt"),
              Path.Combine(sysRoot,"System32","notepad.exe"),StringComparison.OrdinalIgnoreCase),
              "StartupManager expands %SystemRoot%");
        check(string.Equals(StartupManager.ExtractExecutablePath("%LOCALAPPDATA%\\Demo Tool\\app.exe /bg"),
              Path.Combine(localApp,"Demo Tool","app.exe"),StringComparison.OrdinalIgnoreCase),
              "StartupManager expands %LOCALAPPDATA%");
        check(StartupManager.ExtractExecutablePath("\"C:\\Program Files\\Broken Quote\\tool.exe --flag")==
              @"C:\Program Files\Broken Quote\tool.exe",
              "StartupManager recovers from unbalanced leading quote");
        check(StartupManager.ExtractExecutablePath("   ")=="","StartupManager returns empty for whitespace command");
    }

    static void CheckTweakAndLeftoverEdgeCases(string sandbox,Action<bool,string> check,Action<Action,string> reject){
        string[] badTweakJsons=[
            "",
            "{bad",
            "{}",
            "{\"schema\":2,\"catalog\":1,\"ids\":[\"extensions\"]}",
            "{\"schema\":1,\"catalog\":9,\"ids\":[\"extensions\"]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":\"extensions\"}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\"extensions\",\"extensions\"]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\"ai.recall\"]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\"no.such.tweak\"]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\"extensions\"],\"extra\":1}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\"extensions\"],\"ids\":[\"hidden\"]}",
            "{\"schema\":1,\"catalog\":1,\"ids\":[\""+new string('a',33000)+"\"]}"
        ];
        foreach(var bad in badTweakJsons){
            bool threw=false;
            try{TweakCatalog.Import(bad);}
            catch(Exception ex) when(ex is FormatException or InvalidDataException or InvalidOperationException or JsonException){threw=true;}
            check(threw,"TweakCatalog.Import rejects malformed payload");
        }
        check(TweakCatalog.Import(TweakCatalog.Export(["extensions","hidden"])).SequenceEqual(["extensions","hidden"]),
            "TweakCatalog export/import round-trip");

        // Corrupt tweak journal in isolated sandbox folder.
        string tweakDir=Path.Combine(sandbox,"tweak-fuzz");
        string historyDir=AppSettings.AppDataDirectory(tweakDir);
        Directory.CreateDirectory(historyDir);
        string journalPath=Path.Combine(historyDir,"tweaks-v2.json");
        var store=new TweakHistoryStore(tweakDir,@"Software\CleanupStudioTest\Fuzz_"+Guid.NewGuid().ToString("N"));
        File.WriteAllText(journalPath,"{corrupt-json");
        reject(()=>store.Operations(),"TweakHistoryStore rejects corrupt journal JSON");
        File.WriteAllText(journalPath,"{\"extensions\":{\"operationId\":\"00000000-0000-0000-0000-000000000000\",\"batchId\":\"00000000-0000-0000-0000-000000000000\",\"revision\":1,\"osBuild\":{\"build\":26100,\"ubr\":0},\"utc\":\"2026-01-01T00:00:00Z\",\"entries\":[],\"stage\":\"prepared\",\"checksum\":\"BAD\"}}");
        reject(()=>store.Operations(),"TweakHistoryStore rejects bad checksum");

        // LeftoverScanner key/path helpers & unexpected registry value types (temp HKCU key only).
        check(LeftoverScanner.IsProtected("Microsoft")&&LeftoverScanner.IsGenericOrProtectedKey("common","Common"),
            "LeftoverScanner protects generic/vendor keys");
        check(LeftoverScanner.InstallPath("\"C:\\Apps\\Demo App\\\"")==@"C:\Apps\Demo App",
            "LeftoverScanner normalizes quoted InstallLocation");
        check(LeftoverScanner.InstallPath("not-a-path")==null&&LeftoverScanner.InstallPath(@"C:\")==null,
            "LeftoverScanner rejects non-rooted or root-only InstallLocation");
        string regPath=@"Software\CleanupStudioTest\LeftoverFuzz_"+Guid.NewGuid().ToString("N");
        try{
            using(var key=Registry.CurrentUser.CreateSubKey(regPath)){
                key.SetValue("DisplayName",42,RegistryValueKind.DWord);
                key.SetValue("InstallLocation",new byte[]{1,2,3},RegistryValueKind.Binary);
                key.SetValue("UninstallString",new[]{"a","b"},RegistryValueKind.MultiString);
                check(key.GetValue("DisplayName") is int,"Temp HKCU test key stores unexpected value types");
            }
            var app=new InstalledAppEntry{DisplayName="CleanupStudioFuzzMissingApp_XYZ",Publisher="Fuzz"};
            var res=LeftoverScanner.ScanForRemovedApp(app,_=>false,CancellationToken.None);
            check(res!=null&&res.Candidates.Length==0,"LeftoverScanner returns empty cleanly for absent app");
        }finally{
            Registry.CurrentUser.DeleteSubKeyTree(regPath,throwOnMissingSubKey:false);
        }

        // NamedSnapshots corrupt line / null key / negative size / duplicate key hardening.
        string snapProfile=Path.Combine(sandbox,"named-snap-fuzz");
        string snapRoot=Path.Combine(sandbox,"named-snap-root");
        Directory.CreateDirectory(snapRoot);
        var snaps=new NamedSnapshots(snapProfile,snapRoot);
        DiskScanResult MakeScan(long total,params (string Name,long Bytes)[] kids){
            var rootNode=new DiskNode{Name="root",FullPath=snapRoot,TotalBytes=total};
            foreach(var (n,b) in kids)rootNode.Children.Add(new DiskNode{Name=n,FullPath=Path.Combine(snapRoot,n),TotalBytes=b});
            return new DiskScanResult{RootPath=snapRoot,Root=rootNode};
        }
        var s1=snaps.Save(MakeScan(300,("a",100),("b",200)),"First");
        var s2=snaps.Save(MakeScan(450,("a",250),("c",200)),"Second");
        var okDiff=snaps.Compare(s1.Id,s2.Id);
        check(okDiff.Delta==150&&okDiff.Changes.Any(c=>c.Added&&c.Path.EndsWith(@"\c"))&&okDiff.Changes.Any(c=>c.Removed&&c.Path.EndsWith(@"\b")),
            "NamedSnapshots compares added, grown and removed folders");
        string snapHashDir=Path.Combine(AppSettings.AppDataDirectory(snapProfile),"named-snapshots",
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(snapRoot.ToUpperInvariant()))));
        string s1File=Path.Combine(snapHashDir,s1.Id.ToString("N")+".jsonl");
        string headerLine=File.ReadLines(s1File).First();
        foreach(var badBody in new[]{
            "{truncated",
            "{\"Key\":null,\"Value\":10}",
            "{\"Key\":\"C:\\\\x\",\"Value\":-5}",
            "{\"Key\":\"C:\\\\dup\",\"Value\":1}\n{\"Key\":\"C:\\\\dup\",\"Value\":2}"
        }){
            File.WriteAllText(s1File,headerLine+"\n"+badBody+"\n");
            bool invalidData=false;
            try{snaps.Compare(s1.Id,s2.Id);}catch(InvalidDataException){invalidData=true;}
            check(invalidData,"NamedSnapshots.Compare rejects malformed snapshot line with InvalidDataException");
        }
    }
}
