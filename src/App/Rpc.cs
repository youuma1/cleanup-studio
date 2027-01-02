using System;
using System.Linq;
using System.Text.Json;
namespace CleanupStudio;
internal record Request(int Id,string Method,JsonElement Data);
internal static class Rpc {
    internal const string Origin="https://app.cleanupstudio.localhost/";
    internal const string Page=Origin;
    internal static readonly JsonSerializerOptions Options=new(){MaxDepth=5,AllowDuplicateProperties=false};
    static void Require(bool valid){if(!valid)throw new FormatException();}
    internal static AppSettings.SettingsData Merge(AppSettings.SettingsData current,JsonElement patch) {
        var next=AppSettings.Normalize(current);
        if(patch.TryGetProperty("theme",out var theme))next.ThemeMode=theme.GetString();
        if(patch.TryGetProperty("lang",out var lang))next.Language=lang.GetString();
        if(patch.TryGetProperty("privacy",out var privacy))next.Privacy=privacy.GetBoolean();
        if(patch.TryGetProperty("profile",out var profile))next.CleanupProfile=AppSettings.FormatCleanupProfile((CleanupProfile)profile.GetInt32());
        if(patch.TryGetProperty("selection",out var selection))
            next.Selections[patch.GetProperty("slot").GetInt32()]=selection.Deserialize<string[]>(Options);
        return next;
    }
    internal static Request Parse(string source,string json)=>Parse(source,json,out _);

    // Only read a bounded envelope prefix on a rejected message. Never allocate its full UTF-8 payload.
    static int? PrefixId(string json){
        var bytes=System.Text.Encoding.UTF8.GetBytes(json[..Math.Min(json.Length,512)]);
        var reader=new Utf8JsonReader(bytes,false,default);
        int? found=null;
        try{
            while(reader.Read()){
                if(reader.CurrentDepth==1&&reader.TokenType==JsonTokenType.PropertyName&&reader.ValueTextEquals("id"u8))
                {
                    if(found.HasValue||!reader.Read()||reader.TokenType!=JsonTokenType.Number||!reader.TryGetInt32(out int id)||id<=0)return null;
                    found=id;
                }
            }
        }catch(JsonException){return null;}
        return found;
    }
    static readonly System.Text.UTF8Encoding StrictUtf8=new(false,true);
    internal static Request Parse(string source,string json,out int? requestId) {
        requestId=null;
        const int DefaultLimit=64*1024;
        const int BatchLimit=1024*1024;
        const int SharePngLimit=2_900_000;
        Require(source==Page && json!=null);
        if(json==null)throw new FormatException();
        if(json.Length>SharePngLimit){requestId=PrefixId(json);throw new FormatException();}
        int bytes;
        try{bytes=StrictUtf8.GetByteCount(json);}
        catch(System.Text.EncoderFallbackException error){throw new FormatException("Invalid Unicode",error);}
        if(bytes>SharePngLimit){requestId=PrefixId(json);throw new FormatException();}
        JsonElement e;
        try{e=JsonSerializer.Deserialize<JsonElement>(json,Options);}
        catch(JsonException){requestId=PrefixId(json);throw;}
        Require(e.ValueKind==JsonValueKind.Object&&e.EnumerateObject().Count()==4 &&
            e.TryGetProperty("jsonrpc",out var version)&&version.ValueEquals("2.0")&&
            e.TryGetProperty("id",out _)&&e.TryGetProperty("method",out _)&&e.TryGetProperty("params",out _));
        var id=e.GetProperty("id").GetInt32();
        if(id>0)requestId=id;
        var method=e.GetProperty("method").GetString();
        var p=e.GetProperty("params");
        Require(id>0 && method is {Length:>0 and <=40});
        int maxBytes=method switch {
            "share.png"=>SharePngLimit,
            "vault.inspect" or "tools.prepare" or "hub.prepare" or "ai.prepare" or "sweeper.prepare" or "disk.exportSlice"=>BatchLimit,
            _=>DefaultLimit
        };
        Require(bytes<=maxBytes);
        int count=p.EnumerateObject().Count();
        switch(method) {
            case "cancel":Require(count==1&&p.GetProperty("operationId").GetInt32()>0);break;
            case "disk.diff":
                Require(count==2&&p.GetProperty("a").GetGuid()!=Guid.Empty&&p.GetProperty("b").GetGuid()!=Guid.Empty);break;
            case "disk.saveSnapshot":
                Require(count==1&&p.GetProperty("name").GetString()?.Trim().Length is >0 and <=80);break;
            case "disk.analyze":
                if(count==1&&p.TryGetProperty("drive",out var drive)){
                    Require(drive.GetString() is [>= 'A' and <= 'Z']);break;
                }
                if(count==1&&p.TryGetProperty("bookmarkId",out var bmId)){
                    Require(Guid.TryParseExact(bmId.GetString(),"N",out _));break;
                }
                Require(count==0||(count==1&&p.TryGetProperty("dropId",out var dropId)&&dropId.GetGuid()!=Guid.Empty)||(count==1&&p.GetProperty("system").ValueKind is JsonValueKind.True or JsonValueKind.False));break;
            case "disk.bookmarks":case "palette.index":Require(count==0);break;
            case "disk.bookmarks.add":
                Require(count==0||(count==1&&p.TryGetProperty("current",out var cur)&&cur.ValueKind is JsonValueKind.True or JsonValueKind.False));break;
            case "disk.bookmarks.remove":
                Require((count==1||count==2&&p.GetProperty("staleOnly").GetBoolean())&&Guid.TryParseExact(p.GetProperty("id").GetString(),"N",out _));break;
            case "disk.getNode":case "disk.getLargest":case "disk.getCategories":
            case "disk.getGrowth":case "disk.getStale":case "dev.page":case "vault.page":
                Require(p.TryGetProperty("offset",out var pageOffset)&&pageOffset.GetInt32() is >=0 and <=10000000);
                if(method is "dev.page" or "vault.page")Require(count==2&&p.TryGetProperty("scanId",out var pageScan)&&pageScan.GetGuid()!=Guid.Empty);
                else if(method=="disk.getNode"||method=="disk.getLargest"&&count==2)
                    Require(count==2&&p.GetProperty("id").GetGuid()!=Guid.Empty);
                else Require(count==1);
                break;
            case "disk.report":
                Require(count==2);
                p.GetProperty("markdown").GetBoolean();
                p.GetProperty("private").GetBoolean();break;
            case "disk.exportSlice":{
                Require(count==1&&p.TryGetProperty("ids",out var sliceIds)&&sliceIds.ValueKind==JsonValueKind.Array&&
                    sliceIds.GetArrayLength() is >0 and <=5000&&sliceIds.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));
                break;
            }
            case "shell.openApprovedLocation":case "shell.copyPath":case "disk.exclude":
                Require(count==1&&p.GetProperty("id").GetGuid()!=Guid.Empty);
                break;
            case "tweaks.refresh":case "tweaks.list":case "tweaks.recheck":Require(count==0);break;
            case "tweaks.prepare":case "tweaks.export":
                Require(method=="tweaks.export"?count==1:count==2&&p.GetProperty("action").GetString() is "apply" or "undo");
                var tweakIds=p.GetProperty("ids");
                Require(tweakIds.GetArrayLength() is >0 and <=64&&tweakIds.EnumerateArray().All(i=>i.GetString() is {Length:>0 and <=64}));
                var names=tweakIds.EnumerateArray().Select(i=>i.GetString()).ToArray();
                Require(names.Distinct().Count()==names.Length);
                foreach(var name in names)
                    TweakCatalog.Active(name);
                break;
            case "tweaks.import":
                Require(count==1);
                TweakCatalog.Import(p.GetProperty("profile").GetString());break;
            case "hub.list":{
                string hubTab=p.GetProperty("tab").GetString();
                Require(hubTab is "undo" or "apps" or "winget" or "center" or "pins" or "history" or "left" or "startup" or "appx" or "storage");
                p.GetProperty("unknown").GetBoolean();
                if(count==3){
                    Require(hubTab=="center"&&p.TryGetProperty("sources",out var srcs)&&srcs.ValueKind==JsonValueKind.Array&&
                        srcs.GetArrayLength() is >0 and <=40&&srcs.EnumerateArray().All(s=>UpdateSources.IsKnownSource(s.GetString())||SystemUpdates.IsKnownSource(s.GetString())));
                }else Require(count==2);
                break;
            }
            case "hub.shellNew.disable":Require(count==1&&LeftoverScanner.ShellNewValueAllowed(p.GetProperty("extension").GetString(),false,1,0,true));break;
            case "hub.due":case "hub.sendTo":case "hub.platform":case "hub.pathAudit":case "hub.healthSnapshots":case "hub.deadAssociations":case "hub.packageConfig":case "hub.shellNew":case "hub.savings":case "hub.networkDiag":case "hub.cache":case "hub.refreshIndexes":case "hub.github.list":case "hub.pipCheck":Require(count==0);break;
            case "hub.healthSnapshotSave":
                Require(count==0||(count==1&&p.TryGetProperty("label",out var hl)&&hl.GetString()?.Length is <=80));break;
            case "hub.healthSnapshotDiff":
                Require(count==2&&p.GetProperty("a").GetString() is {Length:>0 and <=64}&&p.GetProperty("b").GetString() is {Length:>0 and <=64});break;
            case "hub.github.add":
                Require((count==1||(count==2&&p.TryGetProperty("installedTag",out var it)&&it.GetString()?.Length is <=64))&&
                    UpdateProviderCatalog.IsValidGitHubRepo(p.GetProperty("repo").GetString()));break;
            case "hub.github.remove":case "hub.github.download":
                Require(count==1&&UpdateProviderCatalog.IsValidGitHubRepo(p.GetProperty("repo").GetString()));break;
            case "hub.managed":case "hub.reveal":
                Require(count==1&&p.GetProperty("id").GetGuid()!=Guid.Empty);break;
            case "hub.prepare":
                Require((count==2||count==3&&p.GetProperty("preview").GetBoolean()&&p.GetProperty("action").GetString()=="update")&&p.GetProperty("action").GetString() is "rollback" or "uninstall" or "preview" or "footprint" or "pin" or "review" or "skip" or "unpin" or "show" or "copy" or "update" or "export" or "import" or "move" or "toggle" or "remove");
                var items=p.GetProperty("ids");
                Require(items.GetArrayLength() is >0 and <=10000&&items.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));break;
            case "vault.inspect":
                var selected=p.GetProperty("ids");
                Require(count==1&&selected.GetArrayLength() is >0 and <=10000&&selected.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));break;
            case "tools.prepare":
                if(p.GetProperty("action").GetString()=="copies"){
                    var originals=p.GetProperty("keepers");
                    Require(count==3&&originals.GetArrayLength() is >0 and <=10000&&originals.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));
                }else Require(count==2&&p.GetProperty("action").GetString() is "restore" or "folder" or "purge" or "purge14" or "purge30" or "disk" or "file" or "close" or "show");
                var list=p.GetProperty("ids");
                Require(list.GetArrayLength() is >0 and <=10000&&list.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));break;
            case "hub.execute" when count==3:
                Require(p.GetProperty("planId").GetGuid()!=Guid.Empty&&
                    UpdateIgnoreStore.ValidReason(p.GetProperty("reason").GetString())&&
                    p.GetProperty("reviewDays").GetInt32() is 0 or 14 or 30 or 90);break;
            case "hub.execute":
                Require((count==1||count==2&&p.GetProperty("confirmed").GetBoolean())&&p.GetProperty("planId").GetGuid()!=Guid.Empty);break;
            case "tweaks.execute":
                Require(count==2&&p.GetProperty("confirmed").GetBoolean()&&p.GetProperty("planId").GetGuid()!=Guid.Empty);break;
            case "ai.execute":
                Require((count==1||count==2&&p.GetProperty("confirmed").GetBoolean())&&p.GetProperty("planId").GetGuid()!=Guid.Empty);
                break;
            case "tools.execute":
                Require((count==1||count==2&&p.GetProperty("confirmed").GetBoolean())&&p.GetProperty("planId").GetGuid()!=Guid.Empty);break;
            case "sweeper.execute":case "dev.inspect.execute":
                Require(count==1&&p.GetProperty("planId").GetGuid()!=Guid.Empty);break;
            case "ai.prepare":
                Require((count is >=2 and <=4)&&p.GetProperty("scanId").GetGuid()!=Guid.Empty);
                var aiBatch=p.GetProperty("ids");
                Require(aiBatch.GetArrayLength() is >0 and <=1000);
                var aiIds=new System.Collections.Generic.HashSet<Guid>();
                foreach(var element in aiBatch.EnumerateArray()){
                    var modelId=element.GetGuid();
                    Require(modelId!=Guid.Empty&&aiIds.Add(modelId));
                }
                foreach(var prop in p.EnumerateObject()){
                    Require(prop.Name is "scanId" or "ids" or "confirmAllCopies" or "direct");
                    if(prop.Name is "confirmAllCopies" or "direct")prop.Value.GetBoolean();
                }
                break;
            case "sweeper.prepare":case "dev.inspect.prepare":
                Require(count==2&&p.GetProperty("scanId").GetGuid()!=Guid.Empty);
                var batch=p.GetProperty("ids");
                Require(batch.GetArrayLength() is >0 and <=1000&&batch.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));
                break;
            case "ai.transfer":Require(count==2&&p.GetProperty("scanId").GetGuid()!=Guid.Empty&&p.GetProperty("id").GetGuid()!=Guid.Empty);break;
            case "ai.relocate":
                Require(count==3&&p.GetProperty("scanId").GetGuid()!=Guid.Empty&&p.GetProperty("id").GetGuid()!=Guid.Empty);
                p.GetProperty("junction").GetBoolean();break;
            case "ai.rollback":
                Require(count==1&&Guid.TryParseExact(p.GetProperty("id").GetString(),"N",out _));break;
            case "ai.planStore":
                Require(count==2&&p.GetProperty("scanId").GetGuid()!=Guid.Empty&&p.GetProperty("store").GetString() is "ollama" or "hf");break;
            case "ai.folders.remove":
                Require(count==1&&p.GetProperty("index").GetInt32()>=0);break;
            case "sweeper.plan":Require(count==0);break;
            case "sweeper.scan":
                Require((count==2||count==3&&p.GetProperty("pick").GetBoolean())&&p.GetProperty("minDays").GetInt32() is >=0 and <=3650&&p.GetProperty("minMb").GetInt32() is >=1 and <=102400);break;
            case "dev.git":Require(count==2&&p.GetProperty("scanId").GetGuid()!=Guid.Empty&&p.GetProperty("id").GetGuid()!=Guid.Empty);break;
            case "dev.prepare":
                if(count==4)p.GetProperty("direct").GetBoolean();
                Require(count is 3 or 4&&p.GetProperty("scanId").GetGuid()!=Guid.Empty);
                p.GetProperty("dryRun").GetBoolean();
                var artifacts=p.GetProperty("ids");
                Require(artifacts.GetArrayLength() is >0 and <=100&&artifacts.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));
                break;
            case "dev.execute":
            case "cleanup.execute":
                Require(count==1 && p.GetProperty("planId").GetGuid()!=Guid.Empty);
                break;
            case "cleanup.scan":
                Require(count==0||(count==1&&p.TryGetProperty("profile",out var prof)&&prof.TryGetInt32(out int pv)&&pv is >=0 and <=3));
                break;
            case "cleanup.prepare":
                Require((count==2 || count==3 && p.GetProperty("direct").ValueKind is JsonValueKind.True or JsonValueKind.False) && p.GetProperty("scanId").GetGuid()!=Guid.Empty);
                var ids=p.GetProperty("ids");
                Require(ids.GetArrayLength() is >0 and <=128 && ids.EnumerateArray().All(i=>i.GetString() is {Length:>0 and <=64}));
                break;
            case "readiness.open":Require(count==1&&Readiness.Uri(p.GetProperty("key").GetString())!=null);break;
            case "duplicates.preview":case "duplicates.fromDisk":case "games.move":case "games.open":Require(count==1&&p.GetProperty("id").GetGuid()!=Guid.Empty);break;
            case "games.remove":Require(count==1&&p.GetProperty("index").GetInt32()>=0);break;
            case "unlock.pick":case "dev.scan":
                Require(count==0||(count==1&&p.GetProperty("folder").GetString() is "downloads" or "documents" or "pictures"));break;
            case "disk.changes":
                Require(count==0||(count==1&&p.GetProperty("mode").GetString() is "last" or "7d" or "30d"));break;
            case "dev.venvMove":case "hub.deadAssociations.remove":
                var envIds=p.GetProperty("ids");
                Require(count==1&&envIds.GetArrayLength() is >0 and <=16&&envIds.EnumerateArray().Select(i=>i.GetGuid()).Distinct().Count()==envIds.GetArrayLength()&&
                    envIds.EnumerateArray().All(i=>i.GetGuid()!=Guid.Empty));break;
            case "dev.venvRestore":
                Require(count==1&&p.GetProperty("id").GetGuid()!=Guid.Empty);break;
            case "trust.auditPrune":Require(count==1&&p.GetProperty("days").GetInt32() is 90 or 180);break;
            case "trust.referenceRemove":
                Require(count==3&&p.GetProperty("kind").GetString() is "github" or "venv"&&
                    p.GetProperty("index").GetInt32() is >=0 and <1000&&
                    p.GetProperty("token").GetString() is {Length:64} referenceToken&&referenceToken.All(char.IsAsciiHexDigit));break;
            case "watch.enable":case "watch.remove":case "preset.import":case "preset.export":case "settings":case "games":case "rules.drop":case "games.add":
            case "dev.venvScan":case "settings.backup.preview":
            case "ai.scan":case "ai.folders.add":case "disk.drives":case "disk.snapshots":case "disk.current":case "disk.forecast":case "dev.inspect":
            case "trust.references":
            case "trust.auditScript":case "trust.status":case "trust.bundleDiff":case "trust.selfCheck":case "trust.resetCaches":case "updates.check":case "updates.open":case "updates.install":case "updates.copy":case "updates.auto":
                Require(count==0);break;
            case "settings.backup.export":Require(count==1);p.GetProperty("privacy").GetBoolean();break;
            case "settings.backup.apply":Require(count==1&&p.GetProperty("token").GetGuid()!=Guid.Empty);break;
            case "settings.save":
                Require((count==7||count==8&&p.TryGetProperty("hidePhotos",out var hide)&&hide.ValueKind is JsonValueKind.True or JsonValueKind.False)&&p.GetProperty("ttl").GetInt32() is >=0 and <=365&&p.GetProperty("threshold").GetInt32() is >=1 and <=90&&
                    p.GetProperty("schedule").GetString() is "Off" or "Daily" or "Weekly"&&Cli.Profile(p.GetProperty("profile").GetString())&&
                    TimeOnly.TryParseExact(p.GetProperty("time").GetString(),"HH:mm",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out _));
                p.GetProperty("tray").GetBoolean();p.GetProperty("accent").GetBoolean();break;
            case "boot.pin":Require(count==1&&p.GetProperty("date").GetString() is {Length:>0 and <50});break;
            case "boot.list":case "boot.save":case "boot.drift":case "boot.driftDiff":case "boot.timeline":Require(count==0);break;
            case "boot.exportCurrent":Require(count==1);_=p.GetProperty("markdown").GetBoolean();break;
            case "boot.export":
                Require(count==3&&p.GetProperty("a").GetString() is {Length:>0 and <50}&&
                    p.GetProperty("b").GetString() is {Length:>0 and <50}&&p.GetProperty("a").GetString()!=p.GetProperty("b").GetString());
                _=p.GetProperty("markdown").GetBoolean();break;
            case "boot.compare":Require(count==2&&p.GetProperty("a").GetString()!=p.GetProperty("b").GetString());break;
            case "env.script":Require(count==1&&p.GetProperty("ids").GetArrayLength() is >0 and <=500);break;
            case "env.check":Require(count==1&&p.GetProperty("ids").GetArrayLength() is >0 and <=50);break;
            case "env.install":Require(count==1&&p.GetProperty("ids").GetArrayLength() is >0 and <=100);break;
            case "env.export":Require(count==1&&Shell.Profiles(p.GetProperty("profiles").Deserialize<string[]>(Options)));break;
            case "env.preview":case "filters.list":Require(count==0);break;
            case "filters.remove":case "filters.preview":Require(count==1&&Guid.TryParseExact(p.GetProperty("id").GetString(),"N",out _));break;
            case "filters.move":Require(count==1&&p.GetProperty("plan").GetGuid()!=Guid.Empty);break;
            case "filters.save":
                Require(count==6&&p.GetProperty("name").GetString()!=null&&p.GetProperty("mask").GetString()!=null&&
                    p.GetProperty("days").TryGetInt32(out _)&&p.GetProperty("depth").TryGetInt32(out _)&&
                    p.GetProperty("enabled").ValueKind is JsonValueKind.True or JsonValueKind.False&&(p.GetProperty("id").GetString()==""||Guid.TryParseExact(p.GetProperty("id").GetString(),"N",out _)));break;
            case "rules.edit":
                Require(count==3&&p.GetProperty("index").GetInt32()>=-1&&p.GetProperty("kind").GetString() is "Directory" or "File" or "Mask" or "remove"&&p.GetProperty("path").GetString()!=null);break;
            case "rules.recover":case "rules.reset":
                Require(count==0||(count==1&&p.GetProperty("token").GetString() is {Length:>0 and <=128}));break;
            case "trust.export" when count==4:
                Require(p.GetProperty("format").GetString() is "csv" or "json" or "html"&&
                    p.GetProperty("days").GetInt32() is 0 or 7 or 30 or 90&&
                    p.GetProperty("section").GetString() is "" or "cleanup" or "updates" or "quarantine" or "registry" or "startup" or "ai" or "rules" or "other"&&
                    p.GetProperty("status").GetString() is "" or "ok" or "partial-failure" or "failed" or "restored" or "other");break;
            case "report":case "trust.export":
                Require(count==2);p.GetProperty("privacy").GetBoolean();p.GetProperty("json").GetBoolean();break;
            case "trust.bundle" when count==2:
                Require(p.GetProperty("save").GetBoolean()&&p.GetProperty("events").GetBoolean());break;
            case "trust.diagnostics":case "trust.bundle":
                Require(count==1);
                if(p.TryGetProperty("preview",out var preview))Require(preview.GetBoolean());
                else p.GetProperty("save").GetBoolean();
                break;
            case "utility":Require(count==1&&p.GetProperty("name").GetString() is "taskmgr" or "msinfo32" or "resmon");break;
            case "share.preview":
                Require(count==5&&p.GetProperty("mode").ValueKind==JsonValueKind.String&&p.GetProperty("bytes").TryGetInt64(out _)&&
                    p.GetProperty("count").TryGetInt64(out _)&&p.GetProperty("seconds").TryGetDouble(out _)&&p.GetProperty("parts").GetArrayLength()==8);break;
            case "share.png":
                Require(count==2&&p.GetProperty("png").GetString() is {Length:>0 and <=2800000});
                p.GetProperty("save").GetBoolean();break;
            case "share":Require(count==1&&p.GetProperty("text").GetString() is {Length:>0 and <=512});break;
            case "preferences" when p.TryGetProperty("selection",out var selection):
                Require(count==2&&p.TryGetProperty("slot",out var slot)&&slot.TryGetInt32(out int index)&&index is >=0 and <=3 &&
                    selection.ValueKind==JsonValueKind.Array&&selection.GetArrayLength()<=CleanupCatalog.Rules.Length &&
                    AppSettings.ValidSelection(selection.Deserialize<string[]>(Options),index));
                break;
            case "preferences":
                Require(count>0 && p.EnumerateObject().All(x=>x.Name switch {
                    "theme"=>x.Value.GetString() is "Dark" or "Light" or "System" or "AMOLED" or "Graphite" or "Midnight",
                    "lang"=>L.Valid(x.Value.GetString()),
                    "privacy"=>x.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "profile"=>x.Value.TryGetInt32(out int profile) && profile is >=0 and <=3,
                    _=>false
                }));
                break;
            case "documents":case "downloads":case "pictures":case "drop":case "duplicates.drop":
            case "duplicates.pick":case "folders.preview":case "init":case "ready":case "queue.pause":
            case "queue.resume":case "unlock.drop":case "unlock.refresh":case "vault":case "vault.count":
                Require(count==0);break;
            default:throw new FormatException();
        }
        return new(id,method,p);
    }
}

internal sealed class OperationCoordinator {
    readonly object gate=new();
    int current;
    bool cancelled;
    internal void Reserve(int id){
        lock(gate){
            if(current!=0||id<=0)throw new InvalidOperationException();
            current=id;
            cancelled=false;
        }
    }
    internal bool Cancel(int id){
        lock(gate){
            if(current!=id||id<=0)return false;
            return cancelled=true;
        }
    }
    internal void CancelCurrent(){lock(gate)cancelled=true;}
    internal bool Active(int id){lock(gate)return current==id&&!cancelled;}
    internal void Finish(int id){lock(gate)if(current==id)current=0;}
}
