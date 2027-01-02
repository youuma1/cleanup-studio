using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace CleanupStudio;
internal sealed partial class TweakHistoryStore {
    internal sealed record Entry(Snapshot Before,Snapshot DesiredState){
        public Snapshot After {get;set;}
    }
    internal sealed record Operation(Guid OperationId,Guid BatchId,int Revision,WindowsBuild OsBuild,DateTime Utc,Entry[] Entries){
        public List<string> CreatedSubkeys {get;init;}=[];
        public string Stage {get;set;}="prepared";
        public string Checksum {get;set;}
    }
    internal sealed class Item(string id,Snapshot[] before,Guid? operationId=null,DateTime? legacyUtc=null){
        internal bool Conflict {get;init;}
        internal readonly string Id=id;
        internal readonly Snapshot[] Before=before;
        internal readonly Guid? OperationId=operationId;
        internal readonly DateTime? LegacyUtc=legacyUtc;
    }
    internal sealed record Plan(Guid Id,long Until,WindowsBuild OsBuild,bool Privacy,bool Undo,Item[] Items){
        internal void Verify(WindowsBuild build,bool privacy){
            if(Environment.TickCount64>=Until||build!=OsBuild||privacy!=Privacy)throw new InvalidOperationException();
        }
    }
    internal sealed class Result(string id,string status){internal readonly string Id=id,Status=status;}
    static readonly JsonSerializerOptions Format=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase,AllowDuplicateProperties=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    RawRegistry RegistryIO=>new(prefix);
    HistoryFile<Operation> Journal=>new(dir,"tweaks-v2.json",Format);
    static string Digest(string id,Operation op)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string,object>{["id"]=id,["operation"]=op with {Checksum=null}},Format)));
    internal Dictionary<string,Operation> Operations(){
        var log=Journal.Load();
        foreach(var (id,op) in log){
            var d=TweakCatalog.Active(id);
            if(op is null||op.Checksum!=Digest(id,op)||op.Revision!=d.Revision||op.Entries.Length!=d.Targets.Length||
                op.CreatedSubkeys.Except(d.Targets.SelectMany(t=>RawRegistry.Paths(t.SubKey))).Any())throw new InvalidDataException();
            for(int i=0;i<op.Entries.Length;i++){
                var e=op.Entries[i];
                if(e.DesiredState!=Snapshot.Target(d.Targets[i],e.Before)||e.After!=null&&e.After!=e.DesiredState)
                    throw new InvalidDataException();
            }
        }
        return log;
    }
    void Commit(Dictionary<string,Operation> log){
        foreach(var (id,op) in log)op.Checksum=Digest(id,op);
        Journal.Save(log);
        var saved=Operations();
        if(saved.Count!=log.Count||log.Any(x=>saved.GetValueOrDefault(x.Key)?.Checksum!=x.Value.Checksum))throw new IOException();
    }
    static string LegacyId(string id)=>id switch {
        "explorer.searchHistory"=>"web",
        "explorer.classicMenu"=>"classic",
        "ux.snappyMenus"=>"animations",
        "privacy.noTips"=>"settings",
        "privacy.noLockTips"=>"lock",
        "privacy.advertisingId"=>"ads",
        _=>id
    };
    static RegistryTarget LegacyTarget(Tweak t)=>new(t.Key,t.Name,Target(t).Kind,[]);
    Snapshot[] Capture(Definition d)=>d.Targets.Select(t=>RegistryIO.Read(t)).ToArray();
    bool Managed(RegistryTarget t){
        if(!t.SubKey.StartsWith(TweakCatalog.Policies,StringComparison.Ordinal))return false;
        if(RegistryIO.Read(t,true).NativeType!=null)return true;
        if(!t.SubKey.EndsWith("CloudContent",StringComparison.Ordinal))return false;
        var master=t with {ValueName="DisableWindowsSpotlightFeatures"};
        return RegistryIO.Read(master,true).NativeType!=null||RegistryIO.Read(master).NativeType!=null;
    }
    void Eligible(Definition d,WindowsBuild os){
        if(!d.Compatible(os.Build)||d.Targets.Any(Managed))throw new InvalidOperationException();
    }
    static bool Recoverable(Operation op,Snapshot[] now)=>op.Stage=="applied"&&
        now.Select((v,i)=>Original(v,op.Entries[i])||v==op.Entries[i].DesiredState).All(x=>x)&&
        !now.SequenceEqual(op.Entries.Select(e=>e.DesiredState));
    internal Plan Prepare(string[] ids,bool undo,bool privacy,WindowsBuild os){
        if(ids.Length is 0 or >64||ids.Distinct().Count()!=ids.Length)throw new FormatException();
        var legacy=Dates();
        var log=Operations();
        var items=ids.Select(id=>{
            if(undo){
                if(log.TryGetValue(id,out var op)){
                    try{
                        var current=Capture(TweakCatalog.Active(id));
                        return new Item(id,current,op.OperationId){Conflict=Conflicts(op,current)};
                    }
                    catch{return new Item(id,null,op.OperationId);}
                }
                var t=Catalog.Single(x=>x.Id==id);
                try{return new Item(id,[RegistryIO.Read(LegacyTarget(t))],null,legacy[id]){Conflict=Status(t).Conflict};}
                catch{return new Item(id,null);}
            }
            var d=TweakCatalog.Active(id);
            if(legacy.ContainsKey(LegacyId(id)))throw new InvalidOperationException();
            Eligible(d,os);
            var before=Capture(d);
            for(int i=0;i<before.Length;i++)Snapshot.Target(d.Targets[i],before[i]);
            if(log.TryGetValue(id,out var prior)&&!Recoverable(prior,before))throw new InvalidOperationException();
            return new Item(id,before,prior?.OperationId);
        }).ToArray();
        return new(Guid.NewGuid(),Environment.TickCount64+60000,os,privacy,undo,items);
    }
    // All mutations, including timeline undo, run under the application cleanup mutex.
    internal Result[] Execute(Plan plan,bool privacy,WindowsBuild os,CancellationToken token,Action<string,int> beforeWrite=null){
        plan.Verify(os,privacy);
        var log=Operations();
        if(plan.Undo)return plan.Items.Select(item=>{
            if(token.IsCancellationRequested)return new Result(item.Id,"cancelled");
            try{
                if(item.Conflict)return new Result(item.Id,"conflict");
                if(item.Before==null)return new Result(item.Id,"unavailable");
                if(item.OperationId==null){
                    var t=Catalog.Single(x=>x.Id==item.Id);
                    if(!Dates().TryGetValue(t.Id,out var utc)||utc!=item.LegacyUtc||
                        RegistryIO.Read(LegacyTarget(t))!=item.Before[0])return new Result(t.Id,"conflict");
                    RestoreLegacy(t.Id);
                    return new Result(t.Id,"ok");
                }
                if(log.GetValueOrDefault(item.Id)?.OperationId!=item.OperationId)return new Result(item.Id,"missing");
                return Restore(log,item.Id,item.Before,false);
            }catch(InvalidOperationException){return new Result(item.Id,"conflict");}
            catch{return new Result(item.Id,"failed");}
        }).ToArray();

        var batch=Guid.NewGuid();
        var result=plan.Items.ToDictionary(x=>x.Id,x=>new Result(x.Id,"skipped"));
        var pending=new List<string>();
        // Reapply against fresh values, keeping the original undo snapshot in the journal.
        var retries=new Dictionary<string,Operation>();
        var legacy=Dates();
        foreach(var item in plan.Items){
            var d=TweakCatalog.Active(item.Id);
            var prior=log.GetValueOrDefault(item.Id);
            if(legacy.ContainsKey(LegacyId(item.Id))||prior?.OperationId!=item.OperationId||
                prior!=null&&!Recoverable(prior,item.Before))throw new InvalidOperationException();
            var entries=d.Targets.Select((t,i)=>new Entry(item.Before[i],Snapshot.Target(t,item.Before[i]))).ToArray();
            if(entries.All(e=>e.Before==e.DesiredState)){
                token.ThrowIfCancellationRequested();
                Eligible(d,os);
                if(!Capture(d).SequenceEqual(item.Before))throw new InvalidOperationException();
                result[item.Id]=new(item.Id,"unchanged");
                continue;
            }
            var attempt=new Operation(Guid.NewGuid(),batch,d.Revision,os,DateTime.UtcNow,entries);
            if(prior==null)log.Add(item.Id,attempt);
            else retries.Add(item.Id,attempt);
            pending.Add(item.Id);
        }
        if(pending.Count==0)return result.Values.ToArray();
        // Reserve room for readbacks, checksums, intermediate stages and every possible parent.
        var max=log.ToDictionary(x=>x.Key,x=>x.Value with {Checksum=new string('0',64),Stage="compensating",
            CreatedSubkeys=TweakCatalog.Active(x.Key).Targets.SelectMany(t=>RawRegistry.Paths(t.SubKey)).ToList(),
            Entries=x.Value.Entries.Select(e=>e with {After=e.DesiredState}).ToArray()});
        if(JsonSerializer.SerializeToUtf8Bytes(max,Format).Length>1048576)throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        Commit(log);
        string current=null;
        var created=new HashSet<string>();
        try{
            foreach(var id in pending){
                current=id;
                var d=TweakCatalog.Active(id);
                var op=log[id];
                var attempt=retries.GetValueOrDefault(id)??op;
                for(int i=0;i<d.Targets.Length;i++){
                    var t=d.Targets[i];
                    var e=attempt.Entries[i];
                    beforeWrite?.Invoke(id,i);
                    token.ThrowIfCancellationRequested();
                    Eligible(d,os);
                    var expected=e.Before with {KeyExists=e.Before.KeyExists||created.Contains(t.SubKey)};
                    if(RegistryIO.Read(t)!=expected)throw new InvalidOperationException();
                    if(e.Before==e.DesiredState)continue;
                    op.Stage=attempt==op?"writing":"reapplying";
                    attempt.Stage="writing";
                    Commit(log);
                    if(!expected.KeyExists){
                        RegistryIO.Ensure(t.SubKey,path=>{
                            created.Add(path);
                            if(!op.CreatedSubkeys.Contains(path))op.CreatedSubkeys.Add(path);
                            if(attempt!=op)attempt.CreatedSubkeys.Add(path);
                            Commit(log);
                        });
                        if(!created.Contains(t.SubKey))throw new InvalidOperationException();
                    }
                    token.ThrowIfCancellationRequested();
                    e.After=RegistryIO.Replace(t,expected with {KeyExists=true},e.DesiredState);
                    Commit(log);
                }
                if(!Capture(d).SequenceEqual(op.Entries.Select(e=>e.DesiredState)))throw new InvalidOperationException();
                op.Stage="applied";
                Commit(log);
                result[id]=new(id,"ok");
                token.ThrowIfCancellationRequested();
            }
        }catch(Exception error){
            pending.Reverse();
            foreach(var id in pending){
                try{
                    var op=log[id];
                    var retry=retries.GetValueOrDefault(id);
                    bool touched=(retry??op).Entries.Any(e=>e.After!=null);
                    var restored=Restore(log,id,null,true,retry);
                    result[id]=restored.Status!="ok"?restored:new(id,id==current?
                        error is OperationCanceledException?"cancelled":error is InvalidOperationException?"conflict":"failed":
                        touched?"compensated":"skipped");
                }catch{result[id]=new(id,"recoveryRequired");}
            }
        }
        return result.Values.ToArray();
    }
    static bool Original(Snapshot now,Entry e)=>now==e.Before||!e.Before.KeyExists&&now.NativeType==null;
    internal Result Restore(Dictionary<string,Operation> log,string id,Snapshot[] prepared,bool compensation,Operation retry=null){
        var op=retry??log[id];
        var d=TweakCatalog.Active(id);
        var values=Capture(d);
        if(!compensation){
            for(int i=0;i<values.Length;i++){
                var e=op.Entries[i];
                if(prepared!=null&&values[i]!=prepared[i]||!Original(values[i],e)&&values[i]!=e.After)return new(id,"conflict");
            }
        }
        bool unstarted=op.Stage=="prepared";
        op.Stage=compensation?"compensating":"undoing";
        try{Commit(log);}catch(IOException) when(compensation){
            // A full disk must not prevent restoring already confirmed writes.
        }
        bool conflict=false;
        for(int i=values.Length-1;i>=0;i--){
            var e=op.Entries[i];
            var now=RegistryIO.Read(d.Targets[i]);
            if(Original(now,e)||unstarted)continue;
            if(now!=e.After){conflict=true;continue;}
            RegistryIO.Replace(d.Targets[i],e.After,e.Before);
        }
        if(conflict){
            op.Stage="conflict";
            if(retry!=null)log[id].Stage="conflict";
            Commit(log);
            return new(id,"conflict");
        }
        bool retained=false;
        foreach(var path in op.CreatedSubkeys.OrderByDescending(x=>x.Length)){
            var sibling=log.FirstOrDefault(x=>x.Key!=id&&x.Value.Stage=="applied"&&
                TweakCatalog.Active(x.Key).Targets.Any(t=>RawRegistry.Paths(t.SubKey).Contains(path)));
            if(sibling.Value!=null){
                if(!sibling.Value.CreatedSubkeys.Contains(path))sibling.Value.CreatedSubkeys.Add(path);
            }else if(!RegistryIO.RemoveEmpty(path))retained=true;
        }
        if(retry!=null){
            log[id].Stage="applied";
            Commit(log);
            return new(id,retained?"retained":"ok");
        }
        log.Remove(id);
        try{Commit(log);}catch{log[id]=op;throw;}
        return new(id,retained?"retained":"ok");
    }
}
