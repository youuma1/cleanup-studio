using System;
using CleanupStudio;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

// Small closed subset of inline TS object declarations. Unknown constructs fail.
internal static class RpcContractTests {
    internal static void Inventory(Action<bool,string> check){
        var app=Path.Combine(AppContext.BaseDirectory,@"..\..\..\..\src\App");
        var registered=Regex.Matches(File.ReadAllText(Path.Combine(app,"Bridge.cs")),"case ((?:\"[\\w.]+\"\\s*(?:or\\s+)?)+)")
            .SelectMany(m=>Regex.Matches(m.Groups[1].Value,"\"([\\w.]+)\"")).Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var schemas=Regex.Matches(File.ReadAllText(Path.Combine(app,"Rpc.cs")),"case \"([\\w.]+)\"")
            .Select(m=>m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        check(registered.Count>=162&&registered.SetEquals(schemas),"Every bridge handler has an explicit case-sensitive request contract");
        // Strict outbound response schemas verified by RpcResponseMatrixTests + per-sprint contract suites.
        string[] strict=[
            // Existing (17)
            "boot.timeline","dev.venvMove","env.install","filters.list","filters.remove","filters.save",
            "hub.deadAssociations","hub.networkDiag","hub.packageConfig","hub.pathAudit","hub.savings","hub.sendTo","hub.shellNew",
            "settings","trust.references","trust.selfCheck","tweaks.execute",
            // Batch A: Dashboard, System Health, Network, SelfDiagnostics, Boot (15)
            "boot.compare","boot.drift","boot.driftDiff","hub.healthSnapshotDiff","hub.healthSnapshots","hub.healthSnapshotSave",
            "hub.platform","trust.auditPrune","trust.auditScript","trust.bundleDiff","trust.diagnostics","trust.export",
            "trust.referenceRemove","trust.resetCaches","trust.status",
            // Batch B: Updates (Hub / Sources / ExecutionPlan) & Tools (17)
            "duplicates.drop","duplicates.fromDisk","duplicates.pick","hub.deadAssociations.remove","hub.due",
            "hub.github.add","hub.github.download","hub.github.list","hub.github.remove","hub.list","hub.pipCheck",
            "hub.prepare","hub.shellNew.disable","tools.prepare","updates.auto","updates.copy","updates.install","updates.open","vault.count",
            // Batch C: Disk X-Ray / Space, AI Radar, Dev Space (17)
            "ai.rollback","ai.scan","dev.git","dev.venvRestore","dev.venvScan","disk.bookmarks","disk.bookmarks.add",
            "disk.bookmarks.remove","disk.changes","disk.diff","disk.drives","disk.exclude","disk.exportSlice",
            "disk.forecast","disk.report","games.move","games.open",
            // Batch D: Settings, Backup, Rules, Boot, Tweaks & Action handlers (24)
            "boot.export","boot.exportCurrent","boot.list","boot.pin","boot.save","env.script","preset.export",
            "readiness.open","report","rules.drop","rules.edit","rules.recover","rules.reset","settings.backup.export",
            "settings.backup.preview","share","share.png","shell.copyPath","shell.openApprovedLocation",
            "tweaks.export","tweaks.import","utility","watch.enable","watch.remove"
        ];
        string[] service=["cancel","queue.pause","queue.resume","ready"];
        check(strict.Concat(service).Distinct(StringComparer.Ordinal).Count()==strict.Length+service.Length&&
            strict.Concat(service).All(registered.Contains),"RPC response inventory entries belong to registered methods");
        Console.WriteLine($"RPC responses: {strict.Length}/{registered.Count} structured; {service.Length} no-payload service; {registered.Count-strict.Length-service.Length} pending");
        foreach(string method in registered){
            var fields=JsonSerializer.SerializeToElement(Parameters(method)).EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value);
            string Request(string name)=>JsonSerializer.Serialize(new{jsonrpc="2.0",id=1,method=name,@params=fields});
            bool Accepts(string name){
                try{return Rpc.Parse(Rpc.Page,Request(name)).Method==name;}
                catch(Exception e) when(e is FormatException or InvalidOperationException or JsonException or System.Collections.Generic.KeyNotFoundException){return false;}
            }
            if(!Accepts(method)||Accepts(method.ToUpperInvariant()))throw new InvalidDataException("RPC method "+method);
            foreach(string key in fields.Keys.ToArray()){
                var value=fields[key];
                fields.Remove(key);
                fields.Add(key.ToUpperInvariant(),value);
                if(Accepts(method))throw new InvalidDataException(method+"."+key);
                fields.Remove(key.ToUpperInvariant());
                fields.Add(key,value);
            }
            fields.Add("unexpected",JsonSerializer.SerializeToElement(false));
            check(!Accepts(method),"RPC exact method and parameter casing: "+method);
        }
    }

    // Requests only. No handler, OS operation or remote provider is invoked.
    static object Parameters(string method){
        Guid id=Guid.Parse("d2c773af-defe-4632-80f3-75746942bec7");
        Guid[] ids=[id];
        return method switch{
            "trust.auditPrune"=>new{days=90},
            "trust.referenceRemove"=>new{kind="github",index=0,token=new string('A',64)},
            "cancel"=>new{operationId=1},
            "disk.diff"=>new{a=id,b=Guid.NewGuid()},
            "disk.saveSnapshot"=>new{name="sample"},
            "disk.bookmarks.remove" or "ai.rollback" or "filters.remove" or "filters.preview"=>new{id=id.ToString("N")},
            "disk.getNode"=>new{offset=0,id},
            "disk.getLargest" or "disk.getGrowth" or "disk.getCategories" or "disk.getStale"=>new{offset=0},
            "dev.page" or "vault.page"=>new{offset=0,scanId=id},
            "disk.report"=>new{markdown=true,@private=true},
            "disk.exportSlice" or "vault.inspect" or "dev.venvMove" or "hub.deadAssociations.remove"=>new{ids},
            "shell.openApprovedLocation" or "shell.copyPath" or "disk.exclude" or "hub.managed" or "hub.reveal" or
                "duplicates.preview" or "duplicates.fromDisk" or "games.move" or "games.open" or "dev.venvRestore"=>new{id},
            "tweaks.prepare"=>new{action="apply",ids=new[]{"hidden"}},
            "tweaks.export"=>new{ids=new[]{"hidden"}},
            "tweaks.import"=>new{profile=TweakCatalog.Export(["hidden"])},
            "hub.list"=>new{tab="pins",unknown=false},
            "hub.shellNew.disable"=>new{extension=".example"},
            "hub.healthSnapshotDiff" or "boot.compare"=>new{a="a",b="b"},
            "hub.github.add" or "hub.github.remove" or "hub.github.download"=>new{repo="example/demo"},
            "hub.prepare"=>new{action="review",ids},
            "tools.prepare"=>new{action="restore",ids},
            "hub.execute"=>new{planId=id,reason="",reviewDays=14},
            "tweaks.execute"=>new{planId=id,confirmed=true},
            "ai.execute" or "tools.execute" or "sweeper.execute" or "dev.inspect.execute" or "dev.execute" or "cleanup.execute"=>new{planId=id},
            "ai.prepare" or "sweeper.prepare" or "dev.inspect.prepare"=>new{scanId=id,ids},
            "ai.transfer" or "dev.git"=>new{scanId=id,id},
            "ai.relocate"=>new{scanId=id,id,junction=true},
            "ai.planStore"=>new{scanId=id,store="hf"},
            "ai.folders.remove" or "games.remove"=>new{index=0},
            "sweeper.scan"=>new{minDays=1,minMb=1},
            "dev.prepare"=>new{scanId=id,ids,dryRun=true},
            "cleanup.prepare"=>new{scanId=id,ids=new[]{"temp"}},
            "readiness.open"=>new{key="mode"},
            "settings.backup.export"=>new{privacy=true},
            "settings.backup.apply"=>new{token=id},
            "settings.save"=>new{ttl=30,threshold=10,schedule="Off",profile="Basic",time="12:00",tray=false,accent=false},
            "boot.pin"=>new{date="2026-01-01"},
            "boot.exportCurrent"=>new{markdown=false},
            "boot.export"=>new{a="a",b="b",markdown=true},
            "env.script" or "env.check" or "env.install"=>new{ids=new[]{"git"}},
            "env.export"=>new{profiles=Array.Empty<string>()},
            "filters.move"=>new{plan=id},
            "filters.save"=>new{id="",name="sample",days=30,mask="*.tmp",depth=1,enabled=false},
            "rules.edit"=>new{index=0,kind="Mask",path="*.tmp"},
            "report" or "trust.export"=>new{privacy=true,json=true},
            "trust.diagnostics" or "trust.bundle"=>new{preview=true},
            "utility"=>new{name="taskmgr"},
            "share.preview"=>new{mode="disk",bytes=1,count=1,seconds=1,parts=new int[8]},
            "share.png"=>new{png="AQ==",save=false},
            "share"=>new{text="sample"},
            "preferences"=>new{privacy=true},
            _=>new{} // Empty request, including service notifications and native file pickers.
        };
    }

    internal static void VerifyDuplicate(object response){
        string path=Path.Combine(AppContext.BaseDirectory,@"..\..\..\..\ui\duplicate-selection.ts");
        string source=File.ReadAllText(path);
        string Shape(string type){
            var field=Regex.Match(source,$@"export type {type} = \{{([\s\S]*?)\}}").Groups[1].Value;
            return "{"+string.Join(",",field.Split('\n',StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>s.Trim()).Where(s=>s.Length>0)
                .Select(s=>s.Replace(" ","").Replace("?","").Replace("DuplicateRow",type=="DuplicateGroup"?Shape("DuplicateRow"):"DuplicateRow")))+"}";
        }
        MatchValue(JsonSerializer.SerializeToElement(response),Shape("DuplicateGroup"),"DuplicateGroup",false);
    }

    internal static void Verify(string screen,string type,object response,bool allowEmptyArrays=false){
        string path=Path.Combine(AppContext.BaseDirectory,@"..\..\..\..\ui",screen+".svelte");
        if(screen=="Hub"&&type is "ManagerConfig" or "QueuePreview")
            path=Path.Combine(Path.GetDirectoryName(path),"hub-contracts.ts");
        string declaration=File.ReadLines(path).Select(s=>s.Trim().Replace("export type ","type ",StringComparison.Ordinal)).Single(s=>s.StartsWith($"type {type}=",StringComparison.Ordinal));
        string shape=declaration.Split('=',2)[1];
        if(screen=="Environment"&&type=="QueueReport"){
            string result=File.ReadLines(path).Select(s=>s.Trim()).Single(s=>s.StartsWith("type QueueResult=",StringComparison.Ordinal));
            shape=shape.Replace("QueueResult",result.Split('=',2)[1],StringComparison.Ordinal);
        }
        MatchValue(JsonSerializer.SerializeToElement(response),shape,type,allowEmptyArrays);
    }

    static void MatchValue(JsonElement value,string shape,string path,bool allowEmptyArrays){
        if(shape.EndsWith("|null",StringComparison.Ordinal)&&shape[..^5].EndsWith("[]",StringComparison.Ordinal)){
            if(value.ValueKind==JsonValueKind.Null)return;
            shape=shape[..^5];
        }
        if(shape.EndsWith("[]",StringComparison.Ordinal)){
            if(value.GetArrayLength()==0&&!allowEmptyArrays)throw new InvalidDataException($"Missing array fixture for {path}");
            foreach(var item in value.EnumerateArray())MatchValue(item,shape[..^2],path+"[]",allowEmptyArrays);
            return;
        }
        if(shape.StartsWith('{')&&shape.EndsWith('}')){
            var fields=Regex.Split(shape[1..^1],@",(?![^{}]*\})");
            if(fields.Length!=value.EnumerateObject().Count())throw new InvalidDataException(path+" field count");
            foreach(string field in fields){
                string[] pair=field.Split(':',2);
                if(!value.TryGetProperty(pair[0],out var child))throw new InvalidDataException(path+"."+pair[0]);
                MatchValue(child,pair[1],path+"."+pair[0],allowEmptyArrays);
            }
            return;
        }
        string actual=value.ValueKind switch{
            JsonValueKind.True or JsonValueKind.False=>"boolean",JsonValueKind.String=>"string",
            JsonValueKind.Number=>"number",JsonValueKind.Null=>"null",_=>"unsupported"
        };
        if(shape=="keyof typeof labels")shape="string";
        bool ok=shape.Split('|').Any(part=>part==actual||(actual=="string"&&part.Length>=2&&part[0]=='\''&&part[^1]=='\''&&value.GetString()==part[1..^1]));
        if(!ok)throw new InvalidDataException($"{path} expected {shape}, got {actual}");
    }
}
