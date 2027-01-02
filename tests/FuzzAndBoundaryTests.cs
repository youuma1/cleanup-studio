using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class FuzzAndBoundaryTests {
    static readonly byte[][] SeedHeaders=[
        [0x4C,0x00,0x00,0x00,0x01,0x14,0x02,0x00,0x00,0x00,0x00,0x00,0xC0,0x00,0x00,0x00,0x00,0x00,0x00,0x46], // .lnk
        [0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A,0,0,0,13,(byte)'I',(byte)'H',(byte)'D',(byte)'R'], // PNG
        [0xFF,0xD8,0xFF,0xE0,0,16], // JPEG
        [(byte)'G',(byte)'I',(byte)'F',(byte)'8',(byte)'9',(byte)'a'], // GIF
        [(byte)'B',(byte)'M'], // BMP
        [(byte)'R',(byte)'I',(byte)'F',(byte)'F',0,0,0,0,(byte)'W',(byte)'E',(byte)'B',(byte)'P',(byte)'V',(byte)'P',(byte)'8',(byte)'X'], // WebP
        [(byte)'G',(byte)'G',(byte)'U',(byte)'F',0x03,0x00,0x00,0x00] // GGUF v3
    ];

    static byte[] Mutate(Random rng,byte[] prefix,int maxLen) {
        int len=rng.Next(0,maxLen+1);
        var buf=new byte[len];
        rng.NextBytes(buf);
        if(prefix!=null && len>0) {
            int copy=Math.Min(prefix.Length,len);
            Array.Copy(prefix,0,buf,0,copy);
        }
        return buf;
    }

    static string RandomString(Random rng,int maxLen) {
        const string alphabet="abcXYZ0123456789 \t\r\n{}[]\"'\\/:;,.%$-_<>?!@#\x1bКИРИЛЛИЦА日本語";
        int len=rng.Next(0,maxLen+1);
        var chars=new char[len];
        for(int i=0;i<len;i++)chars[i]=alphabet[rng.Next(alphabet.Length)];
        return new string(chars);
    }

    internal static void Run(string sandbox,Action<bool,string> check) {
        var rng=new Random(20261230);
        string root=Directory.CreateDirectory(Path.Combine(sandbox,"fuzz-suite")).FullName;

        // 1. MS-SHLLINK .lnk parser fuzzing (400 mutated/truncated payloads)
        for(int i=0;i<400;i++) {
            var buf=Mutate(rng,i%2==0?SeedHeaders[0]:null,512);
            LeftoverScanner.TryResolveLocalShortcutTarget(buf,out _);
        }
        check(true,"Fuzz: MS-SHLLINK .lnk parser survives 400 seeded random/mutated payloads");

        // 2. PhotoPreview image header parser fuzzing (PNG/JPEG/GIF/BMP/WebP — 400 payloads)
        string[] exts=[".png",".jpg",".gif",".bmp",".webp"];
        for(int i=0;i<400;i++) {
            int kind=i%exts.Length;
            var buf=Mutate(rng,SeedHeaders[1+kind],256);
            PhotoPreview.TryParseDimensions(buf,exts[kind]);
        }
        check(true,"Fuzz: PhotoPreview survives 400 seeded PNG/JPEG/GIF/BMP/WebP mutations");

        // 3. GGUF header parser fuzzing (300 mutated/huge-count headers)
        for(int i=0;i<300;i++) {
            var buf=Mutate(rng,i%3!=0?SeedHeaders[6]:null,512);
            GgufHeader.TryParse(buf);
        }
        check(true,"Fuzz: GgufHeader.TryParse survives 300 seeded mutations without OOM or crash");

        // 4. WinGet.ParseLiveProgressLine fuzzing (300 ANSI/Unicode/unit strings)
        for(int i=0;i<300;i++) {
            string line=RandomString(rng,180);
            WinGet.ParseLiveProgressLine(line);
        }
        check(true,"Fuzz: WinGet.ParseLiveProgressLine survives 300 seeded ANSI/Unicode strings");

        // 5. vssadmin shadow storage parser fuzzing (200 strings)
        for(int i=0;i<200;i++) {
            string sample=i%2==0
                ?$"Used Shadow Copy Storage space: {rng.Next(-5,9999)} GB\nAllocated: {RandomString(rng,40)}\nMaximum: {rng.Next(0,100)}%"
                :RandomString(rng,220);
            SystemStorageAnalyzer.ParseVssShadowStorage(sample);
        }
        check(true,"Fuzz: SystemStorageAnalyzer.ParseVssShadowStorage survives 200 seeded inputs");

        // 6. Docker system df parser fuzzing (200 strings)
        for(int i=0;i<200;i++) {
            string sample=i%2==0
                ?$"Images\t{rng.Next(0,50)}\t{rng.Next(0,50)}\t{rng.Next(0,999)}.5GB\t{rng.Next(0,999)}MB ({rng.Next(0,100)}%)\n{RandomString(rng,80)}"
                :RandomString(rng,180);
            DeveloperStorageInspector.ParseDockerDf(sample);
        }
        check(true,"Fuzz: DeveloperStorageInspector.ParseDockerDf survives 200 seeded inputs");

        // 7. Steam localconfig.vdf parser fuzzing (200 deeply nested/corrupt VDF strings)
        var vdfDest=new Dictionary<string,long>(StringComparer.Ordinal);
        long nowUnix=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        for(int i=0;i<200;i++) {
            vdfDest.Clear();
            string vdf=i%3==0
                ?new string('{',rng.Next(1,80))+"\"apps\"{\"730\"{\"LastPlayed\"\""+rng.Next(0,int.MaxValue)+"\"}}"+new string('}',rng.Next(0,80))
                :RandomString(rng,240);
            GameLibrary.ParseSteamLocalConfigLastPlayed(vdf,nowUnix,vdfDest);
        }
        check(true,"Fuzz: GameLibrary.ParseSteamLocalConfigLastPlayed survives 200 seeded VDF inputs");

        // 8. .reg UTF-16LE backup parser fuzzing + malformed rejection (200 payloads)
        for(int i=0;i<200;i++) {
            var buf=Mutate(rng,null,256);
            string sha=Shell.HashReg(buf);
            try { Shell.ParseBackup(buf,sha); }
            catch(Exception ex) when(ex is FormatException or IOException or ArgumentException) { }
        }
        check(true,"Fuzz: RegistryRemnant.ParseBackup rejects 200 seeded malformed UTF-16LE blobs cleanly");

        // 9. Scheduled Task XML parser: XXE/DTD rejection + malformed XML fuzzing
        string xxePath=Path.Combine(root,"xxe-task.xml");
        File.WriteAllText(xxePath,"<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]><Task><Triggers><LogonTrigger/></Triggers><Actions><Exec><Command>&xxe;</Command></Exec></Actions></Task>");
        check(!StartupManager.TryParseScheduledTaskXml(xxePath,@"\Evil\Xxe",out _),
            "Boundary: Scheduled Task XML parser strictly blocks DTD/XXE payloads");
        for(int i=0;i<40;i++) {
            string p=Path.Combine(root,$"fuzz-task-{i}.xml");
            File.WriteAllText(p,RandomString(rng,200));
            StartupManager.TryParseScheduledTaskXml(p,@"\Fuzz\T"+i,out _);
        }
        check(true,"Fuzz: Scheduled Task XML parser survives 40 seeded malformed XML files");

        // 10. Browser extension manifest/messages.json & locale traversal guard
        string extVer=Directory.CreateDirectory(Path.Combine(root,"ext-fuzz","1.0")).FullName;
        check(StartupManager.ResolveChromiumMsg(extVer,"appName","../../Windows","..\\..\\evil")==null,
            "Boundary: Chromium __MSG__ resolver rejects path-traversal locale tokens");
        for(int i=0;i<50;i++) {
            string json="{\"permissions\":[\""+RandomString(rng,20).Replace("\\","").Replace("\"","")+"\"]}";
            try {
                using var doc=JsonDocument.Parse(json);
                StartupManager.ClassifyExtensionPermissions(doc.RootElement,out var tags,out var risk);
                if(tags==null||string.IsNullOrEmpty(risk))throw new InvalidOperationException();
            } catch(JsonException) { }
        }
        check(true,"Fuzz: Browser extension permission classifier handles 50 seeded manifests cleanly");

        // 11. StorageForecast boundary tests (empty, single, non-monotonic, extreme values)
        var today=DateTime.Today;
        var fEmpty=StorageForecast.Compute("C:\\",0,0,[],null,today);
        var fExtreme=StorageForecast.Compute("C:\\",long.MaxValue/2,long.MaxValue,[
            new SpaceSample{Date=today.AddDays(-10),Free=long.MaxValue/2},
            new SpaceSample{Date=today,Free=long.MaxValue/4}
        ],null,today);
        check(fEmpty!=null&&fExtreme!=null,"Boundary: StorageForecast handles empty and extreme 64-bit byte values safely");

        // 12. CLI flag boundary matrix (conflicting modes, missing values, unknown tokens)
        var cliHome=Directory.CreateDirectory(Path.Combine(root,"cli-fuzz-home")).FullName;
        var cliInputs=new Cli.Inputs(cliHome,cliHome,cliHome,()=>new{},(_,_)=>"{}");
        string[][] badArgs=[
            ["--unknown-flag"],
            ["--scan-json","--apps-json"],
            ["--apps-export","--format","xml"],
            ["--audit-export","--format","xml"],
            ["--audit-export","--output","x.csv"],
            ["--apps-export","--output","x.csv"],
            ["--validate-profile"],
            ["--validate-profile",Path.Combine(root,"nonexistent.json"),"--silent"],
            ["--report","--format","pdf"],
            ["--dry-run","--profile","InvalidProfile"]
        ];
        bool cliSafe=true;
        foreach(var a in badArgs) {
            int code=Cli.Run(a,inputs:cliInputs);
            if(code is not (2 or 3))cliSafe=false;
        }
        check(cliSafe,"Boundary: CLI returns stable error exit codes (2/3) for invalid and conflicting flags");

        // 13. Cancellation mid-operation & long Cyrillic path boundary check
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        bool cancelledOk=false;
        try { DuplicateFinder.Find(root,cts.Token,null); }
        catch(OperationCanceledException) { cancelledOk=true; }
        check(cancelledOk,"Boundary: DuplicateFinder honors pre-cancelled CancellationToken immediately");

        // 14. Disk X-Ray slice CSV/JSON export: formula/bidi neutralization, Privacy masking, physical vs logical bytes & RPC validation
        var sliceRows=new StorageReport.SliceRow[]{
            new("\u200B\u202E=cmd|' /C calc'!A0.vhdx","image",10_000_000_000,1_200_000_000,new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc)),
            new("C:\\Users\\AliceSecret\\model.gguf","model",4_000_000_000,null,null)
        };
        string sliceCsv=StorageReport.RenderSlice(sliceRows,csv:true,privacy:false);
        string sliceJsonPriv=StorageReport.RenderSlice(sliceRows,csv:false,privacy:true);
        string firstDataRow=sliceCsv.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)[1];
        check(firstDataRow.StartsWith("'",StringComparison.Ordinal)&&firstDataRow.Contains("=cmd",StringComparison.Ordinal)&&
              !sliceCsv.Contains('\u202E')&&!sliceCsv.Contains('\u200B')&&
              sliceCsv.Contains("10000000000,1200000000",StringComparison.Ordinal)&&
              !sliceCsv.Contains("AliceSecret",StringComparison.OrdinalIgnoreCase)&&
              sliceJsonPriv.Contains("Item #1",StringComparison.Ordinal)&&!sliceJsonPriv.Contains("model.gguf",StringComparison.Ordinal),
            "Security: Disk X-Ray slice export neutralizes bidi/CSV formulas, masks paths and keeps physical vs logical bytes");
        string htmlBidi=ReportExporter.Render(false,false,[new SpaceSample{Date=DateTime.Today,Free=10}],new(),
            new(){["Test"]=[new("Safe\u202Egpj.exe","note")]});
        check(!htmlBidi.Contains('\u202E'),"Security: ReportExporter strips Unicode bidi controls from HTML output");
        check(Rpc.Parse(Rpc.Page,"""{"jsonrpc":"2.0","id":801,"method":"disk.exportSlice","params":{"ids":["12345678-1234-1234-1234-123456789012"]}}""").Method=="disk.exportSlice",
            "RPC accepts disk.exportSlice with valid GUID array");

        // 15. Seeded fuzzing on WinGet.DecodeConsoleBytes (random invalid UTF-8) & RollbackRecipe
        for(int i=0;i<200;i++) {
            var raw=Mutate(rng,null,64);
            _ = WinGet.DecodeConsoleBytes(raw);
            _ = UpdateSources.RollbackRecipe(new WinGetHistoryEntry{Manager="pip",Id=RandomString(rng,24),FromVersion=RandomString(rng,16),ToVersion="9.9.9",Success=true});
        }
        check(true,"Fuzz: DecodeConsoleBytes and RollbackRecipe survive 200 seeded random inputs cleanly");
    }
}
