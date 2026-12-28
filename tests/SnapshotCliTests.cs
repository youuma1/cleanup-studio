using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanupStudio;

internal static class SnapshotCliTests {
    static (int code,string stdout,string stderr) Capture(Func<int> action){
        var origOut=Console.Out;
        var origErr=Console.Error;
        using var outW=new StringWriter();
        using var errW=new StringWriter();
        try{
            Console.SetOut(outW);
            Console.SetError(errW);
            int code=action();
            return (code,outW.ToString().Trim(),errW.ToString().Trim());
        }finally{
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }

    internal static void Run(string sandbox,Action<bool,string> check){
        string userName=Environment.UserName;
        string root=Directory.CreateDirectory(Path.Combine(sandbox,"snapcli-"+userName)).FullName;
        string subA=Directory.CreateDirectory(Path.Combine(root,"Alpha-"+userName)).FullName;
        File.WriteAllBytes(Path.Combine(subA,"big.bin"),new byte[4096]);
        string local=Directory.CreateDirectory(Path.Combine(sandbox,"snapcli-local")).FullName;
        FileGuard.CreateSettingsDirectory(Path.Combine(local,"CleanupStudio"));

        const string privateName="PrivateCanary";
        var missing=Capture(()=>SnapshotCli.Run(["--snapshot","diff","--root",root,"--a",privateName,"--b","b","--privacy"],local));
        check(missing.code==2&&missing.stderr.Contains("--a")&&!missing.stderr.Contains(privateName),
            "Private diff errors identify the option without exposing the snapshot name");
        var io=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--redact"],local,
            diskScannerOverride:_=>throw new IOException(privateName)));
        check(io.code==1&&io.stderr.Length>0&&!io.stderr.Contains(privateName),"Redacted scan suppresses raw I/O messages");
        var invalid=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--output","--privacy"],local,
            diskScannerOverride:_=>throw new InvalidOperationException()));
        check(invalid.code==2,"A privacy flag cannot be consumed as an output path");
        var ticks=Directory.CreateDirectory(Path.Combine(root,"report`folder")).FullName;
        var markdown=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",ticks,"--format","markdown"],local));
        check(markdown.code==0&&markdown.stdout.Contains("report'folder"),"Escape Markdown delimiters in snapshot root");

        // 1. --snapshot scan JSON & Markdown + --redact
        var scanJson=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--format","json","--redact"],snapshotRoot:local));
        check(scanJson.code==0&&string.IsNullOrEmpty(scanJson.stderr),"Snapshot CLI scan JSON exits 0 with clean stderr");
        using(var doc=JsonDocument.Parse(scanJson.stdout)){
            check(doc.RootElement.GetProperty("mode").GetString()=="snapshot.scan"&&
                doc.RootElement.GetProperty("redacted").GetBoolean()&&
                !scanJson.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
                !scanJson.stdout.Contains(root,StringComparison.OrdinalIgnoreCase),
                "Snapshot CLI scan JSON is valid and redacts username/paths");
        }
        var scanMd=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--format","markdown","--redact"],snapshotRoot:local));
        check(scanMd.code==0&&scanMd.stdout.Contains("# Cleanup Studio")&&
            !scanMd.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
            !scanMd.stdout.Contains(root,StringComparison.OrdinalIgnoreCase),
            "Snapshot CLI scan Markdown redacts username/paths");

        // 2. --output writes UTF-8 no BOM and refuses overwrite
        string outFile=Path.Combine(sandbox,"snapcli-scan.json");
        var write1=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--format","json","--output",outFile],snapshotRoot:local));
        byte[] outBytes=File.ReadAllBytes(outFile);
        bool hasBom=outBytes.Length>=3&&outBytes[0]==0xEF&&outBytes[1]==0xBB&&outBytes[2]==0xBF;
        check(write1.code==0&&!hasBom,"Snapshot CLI --output writes UTF-8 without BOM");
        var write2=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--format","json","--output",outFile],snapshotRoot:local));
        check(write2.code==1&&!string.IsNullOrEmpty(write2.stderr),"Snapshot CLI --output refuses overwriting existing file");

        // 3. --snapshot diff (by name, by GUID, ambiguous name -> exit 2, --redact)
        var store=new NamedSnapshots(local,SnapshotCli.NormalizeRoot(root));
        var d1=DiskAnalyzer.Analyze(SnapshotCli.NormalizeRoot(root),default,null,null,Path.Combine(local,"disk-snapshots"),1,10,50,5);
        var h1=store.Save(d1,"Before-"+userName);
        File.WriteAllBytes(Path.Combine(subA,"extra.bin"),new byte[2048]);
        var d2=DiskAnalyzer.Analyze(SnapshotCli.NormalizeRoot(root),default,null,null,Path.Combine(local,"disk-snapshots"),1,10,50,5);
        var h2=store.Save(d2,"After-"+userName);

        var diffJson=Capture(()=>SnapshotCli.Run(["--snapshot","diff","--root",root,"--a",h1.Name,"--b",h2.Name,"--format","json","--redact"],snapshotRoot:local));
        check(diffJson.code==0&&string.IsNullOrEmpty(diffJson.stderr),"Snapshot CLI diff JSON by name exits 0");
        using(var doc=JsonDocument.Parse(diffJson.stdout)){
            check(doc.RootElement.GetProperty("deltaBytes").GetInt64()==2048&&
                !diffJson.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
                !diffJson.stdout.Contains(root,StringComparison.OrdinalIgnoreCase),
                "Snapshot CLI diff JSON reports exact delta and redacts paths/username");
        }
        var diffMd=Capture(()=>SnapshotCli.Run(["--snapshot","diff","--root",root,"--a",h1.Id.ToString(),"--b",h2.Id.ToString(),"--format","markdown","--redact"],snapshotRoot:local));
        check(diffMd.code==0&&diffMd.stdout.Contains("# Cleanup Studio - Snapshot Diff")&&
            !diffMd.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
            !diffMd.stdout.Contains(root,StringComparison.OrdinalIgnoreCase),
            "Snapshot CLI diff Markdown by GUID redacts paths/username");

        // Ambiguous name -> exit code 2
        store.Save(d2,"DupName");
        store.Save(d2,"DupName");
        var ambig=Capture(()=>SnapshotCli.Run(["--snapshot","diff","--root",root,"--a","DupName","--b",h2.Id.ToString()],snapshotRoot:local));
        check(ambig.code==2&&ambig.stderr.Contains("Ambiguous",StringComparison.OrdinalIgnoreCase),
            "Snapshot CLI diff returns exit 2 on ambiguous snapshot name");

        // 4. --snapshot ai-report JSON & Markdown + --redact
        string aiProf=Directory.CreateDirectory(Path.Combine(sandbox,"snapcli-ai-"+userName)).FullName;
        string models=Path.Combine(aiProf,".ollama","models");
        string blobs=Directory.CreateDirectory(Path.Combine(models,"blobs")).FullName;
        string manifests=Directory.CreateDirectory(Path.Combine(models,"manifests","registry.ollama.ai","library","secret")).FullName;
        byte[] payload="cli-shared-blob-bytes"u8.ToArray();
        string hex=Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        File.WriteAllBytes(Path.Combine(blobs,"sha256-"+hex),payload);
        string mf=JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+hex}}});
        File.WriteAllText(Path.Combine(manifests,"a"),mf);
        File.WriteAllText(Path.Combine(manifests,"b"),mf);
        var aiOpts=new AiRadarOptions{UserProfile=aiProf,LocalAppData=local,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]};

        var aiJson=Capture(()=>SnapshotCli.Run(["--snapshot","ai-report","--format","json","--redact"],snapshotRoot:local,aiOptionsOverride:aiOpts));
        check(aiJson.code==0&&string.IsNullOrEmpty(aiJson.stderr),"Snapshot CLI ai-report JSON exits 0");
        using(var doc=JsonDocument.Parse(aiJson.stdout)){
            check(doc.RootElement.GetProperty("mode").GetString()=="snapshot.ai-report"&&
                doc.RootElement.GetProperty("sharedBlobs").GetArrayLength()>=1&&
                !aiJson.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
                !aiJson.stdout.Contains(aiProf,StringComparison.OrdinalIgnoreCase),
                "Snapshot CLI ai-report JSON includes shared blob graph and redacts paths/username");
        }
        var aiMd=Capture(()=>SnapshotCli.Run(["--snapshot","ai-report","--format","markdown","--redact"],snapshotRoot:local,aiOptionsOverride:aiOpts));
        check(aiMd.code==0&&aiMd.stdout.Contains("# Cleanup Studio - AI Radar Report")&&
            !aiMd.stdout.Contains(userName,StringComparison.OrdinalIgnoreCase)&&
            !aiMd.stdout.Contains(aiProf,StringComparison.OrdinalIgnoreCase),
            "Snapshot CLI ai-report Markdown redacts paths/username");

        // 5. Unavailable scan root fails closed (never emits silent zero-byte report)
        var unavail=Capture(()=>SnapshotCli.Run(["--snapshot","scan","--root",root,"--format","json"],snapshotRoot:local,
            diskScannerOverride:r=>{var d=new DiskScanResult{RootPath=r,Totals=new ScanTotals{RootUnavailable=true}};return d;}));
        check(unavail.code==1&&string.IsNullOrEmpty(unavail.stdout)&&!string.IsNullOrEmpty(unavail.stderr),
            "Snapshot CLI scan exits 1 without output when root is unavailable");

        // 6. Invalid subcommand/options -> exit code 2
        var badSub=Capture(()=>SnapshotCli.Run(["--snapshot","unknown"],snapshotRoot:local));
        check(badSub.code==2&&!string.IsNullOrEmpty(badSub.stderr),"Snapshot CLI rejects unknown subcommand with exit 2");
        var badFmt=Capture(()=>SnapshotCli.Run(["--snapshot","ai-report","--format","xml"],snapshotRoot:local,aiOptionsOverride:aiOpts));
        check(badFmt.code==2,"Snapshot CLI rejects unsupported format with exit 2");
    }
}
