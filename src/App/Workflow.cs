using JObj = System.Collections.Generic.Dictionary<string, object>;
using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CleanupStudio;

internal sealed class Workflow:IDisposable {
    internal static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    readonly string local,profile;
    readonly CleanupCore engine;
    readonly Func<long> now;
    internal Workflow():this(Local,Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),()=>Environment.TickCount64){}
    internal Workflow(string local,string roaming,string profile,Func<long> now){
        this.local=local;
        this.profile=profile;
        this.now=now;
        engine=new(local,roaming,userProfile:profile);
    }
    BinPlan bin;
    bool emptyBin;
    internal bool Direct {get;private set;}
    static bool Cache(string id)=>id.StartsWith("browser-",StringComparison.Ordinal)||
        id is "windows-thumbnails" or "gpu-directx-shaders" or "gpu-amd-shaders" or "gpu-nvidia-shaders" or "gpu-intel-shaders";
    Guid scanId;
    CleanupPlan[] prepared=[];
    CleanupPlan[] plans=[];
    internal IEnumerable<ScanEntry> Candidates=>!Busy&&now()<expiry
        ?plans.Where(p=>p.Recommended&&Eligible(p)).SelectMany(p=>p.Items):[];
    Guid ticket;
    long expiry;
    internal bool Busy { get; private set; }
    CancellationTokenSource operation;
    internal void Cancel(){try{Volatile.Read(ref operation)?.Cancel();}catch(ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }}
    public void Dispose(){
        var cts=Interlocked.Exchange(ref operation,null);
        if(cts==null)return;
        try{cts.Cancel();}catch(ObjectDisposedException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        cts.Dispose();
    }
    internal static bool Eligible(CleanupPlan p)=> !p.SystemCache && !p.Busy && !p.Limited &&
        p.Errors==0 && p.SkippedRoots.Length==0 && p.Items.Length>0;

    internal static Task<T> ShellSta<T>(Func<T> work,CancellationToken token){
        var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{
            try{token.ThrowIfCancellationRequested();result.SetResult(work());}
            catch(OperationCanceledException e){result.SetCanceled(e.CancellationToken);}
            catch(Exception e){result.SetException(e);}
        }){IsBackground=true,Name="Recycle Bin"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    internal async Task<object> Scan(Action<string> progress,CleanupProfile? profileFilter=null,IProgress<object> meter=null) {
        if(Busy) throw new InvalidOperationException();
        Busy=true;
        scanId=ticket=Guid.Empty;
        prepared=plans=[];
        var cts=new CancellationTokenSource();
        Volatile.Write(ref operation,cts);
        try {
            bool preview=false;
            var effectiveFilter=profileFilter is CleanupProfile.All?null:profileFilter;
            var binTask=ShellSta(()=>RecycleBin.Scan(cts.Token),cts.Token);
            var scanTask=Task.Run(()=>{
                var rules=new Exclusions(local,profile);
                preview=rules.State!=ExclusionStorageState.Ready;
                return engine.Scan(preview ? _=>false : rules.Matches,cts.Token,retainedCategories:CleanupCatalog.Rules.Select(r=>r.Name).ToHashSet(),profileFilter:effectiveFilter,progress:progress,
                    onStep:meter==null?null:(done,total,bytes,id)=>meter.Report(new JObj {["phase"]="cleanup",["files"]=done,["totalFiles"]=total,["bytes"]=bytes,["item"]=id}));
            },cts.Token);
            await Task.WhenAll(binTask,scanTask);
            bin=await binTask;
            plans=await scanTask;
            cts.Token.ThrowIfCancellationRequested();
            scanId=preview?Guid.Empty:Guid.NewGuid();
            expiry=now()+300000;
            return new JObj {["preview"]=preview,["scanId"]=scanId,["profile"]=(int)(profileFilter??CleanupProfile.All), ["rows"]=plans.Select(p=>new JObj {
                ["direct"]=Cache(p.Id),["id"]=p.Id,["group"]=Array.IndexOf(CleanupGroups.Ordered,p.Group),["profile"]=(int)p.Profile,["files"]=p.Items.Take(50).Select(x=>x.Path).ToArray(),["bytes"]=p.Bytes,["count"]=p.Items.Length,["selected"]=!preview && p.Recommended && Eligible(p),
                ["enabled"]=!preview && Eligible(p),["status"]=p.Busy?"busy":p.Limited || p.Errors>0 || p.SkippedRoots.Length>0?"partial":"ok"
            }).Cast<object>().Append(new JObj {["direct"]=true,["id"]="bin",["group"]=5,["profile"]=0,["files"]=Array.Empty<string>(),["bytes"]=bin.Bytes,["count"]=bin.Count,["selected"]=false,["enabled"]=!preview&&bin.Count>0&&bin.Errors.Count==0,["status"]=bin.Errors.Count>0?"partial":"ok"}).ToArray()};
        } finally {
            if(Interlocked.CompareExchange(ref operation,null,cts)==cts)cts.Dispose();
            Busy=false;
        }
    }

    internal Task<object> Dispatch(Request request,Func<int,long,bool> confirm,Action<string> progress,IProgress<object> meter=null){
        var p=request.Data;
        return request.Method switch {
            "cleanup.scan"=>Scan(progress,p.TryGetProperty("profile",out var prof)?(CleanupProfile?)prof.GetInt32():null,meter),
            "cleanup.prepare"=>Task.FromResult(Prepare(p.GetProperty("scanId").GetGuid(),p.GetProperty("ids").Deserialize<string[]>(),p.TryGetProperty("direct",out var mode)&&mode.GetBoolean())),
            "cleanup.execute"=>Execute(p.GetProperty("planId").GetGuid(),confirm,progress),
            _=>throw new FormatException()
        };
    }

    object Prepare(Guid id,string[] ids,bool direct){
        if(Busy || id==Guid.Empty || id!=scanId || now()>=expiry || ids.Length==0)
            throw new InvalidOperationException();
        var chosen=plans.Where(p=>ids.Contains(p.Id) && Eligible(p)).ToArray();
        var include=ids.Contains("bin")&&bin.Count>0&&bin.Errors.Count==0;
        if(chosen.Length+(include?1:0)!=ids.Length)throw new InvalidOperationException();
        if(direct?chosen.Any(x=>!Cache(x.Id)):include)throw new InvalidOperationException();
        Direct=direct;
        emptyBin=include;prepared=chosen;
        ticket=Guid.NewGuid();
        return new JObj {["planId"]=ticket};
    }

    internal async Task<object> Execute(Guid id,Func<int,long,bool> confirm,Action<string> progress) {
        if(Busy || id==Guid.Empty || id!=ticket || now()>=expiry)throw new InvalidOperationException();
        var chosen=prepared;
        ticket=Guid.Empty;
        prepared=[];
        Busy=true;
        var cts=new CancellationTokenSource();
        Volatile.Write(ref operation,cts);
        try {
            if(emptyBin){
                var fresh=await ShellSta(()=>RecycleBin.Scan(cts.Token),cts.Token);
                if(!bin.SameContent(fresh))throw new IOException("binChanged");
                bin=fresh;
            }
            long totalCount=chosen.Sum(p=>(long)p.Items.Length)+(emptyBin?bin.Count:0L);
            if(!confirm((int)Math.Min(totalCount,int.MaxValue),chosen.Sum(p=>p.Bytes)+(emptyBin?bin.Bytes:0)))return new JObj {["declined"]=true};
            scanId=Guid.Empty;
            plans=[];
            if(now()>=expiry)throw new InvalidOperationException();
            var clock=Stopwatch.StartNew();
            BinResult emptied=null;
            bool binCompleted=false;
            bool measured=CleanupCore.TryReadSystemFreeSpace(out var before);
            var result=await Task.Run(()=>{
                var rules=new Exclusions(local,profile);
                if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
                return engine.Clean(chosen,cts.Token,liveRules:rules,quarantine:Direct?null:new QuarantineStore(Path.Combine(AppSettings.AppDataDirectory(local),"Quarantine")),onProgress:(i,n)=>progress($"{i}/{n}"));
            });
            if(emptyBin&&result.Outcome==CleanupOutcome.Completed&&!cts.Token.IsCancellationRequested){
                emptied=await ShellSta(()=>bin.SameContent(RecycleBin.Scan(cts.Token))
                    ?RecycleBin.Empty(bin,cts.Token):null,cts.Token);
                binCompleted=emptied?.Outcome==CleanupOutcome.Completed;
            }
            var finalOutcome=result.Outcome;
            if(emptyBin&&result.Outcome==CleanupOutcome.Completed){
                finalOutcome=emptied?.Outcome switch {
                    CleanupOutcome.Completed=>CleanupOutcome.Completed,
                    CleanupOutcome.Cancelled=>CleanupOutcome.Cancelled,
                    _=>CleanupOutcome.Partial
                };
            }
            var totalBytes=result.Categories.Sum(c=>c.Bytes)+(binCompleted?bin.Bytes:0);
            var outcomeStr=finalOutcome.ToString();
            int skippedCleanup=result.Categories.Sum(c=>c.Skipped);
            if(emptyBin&&!binCompleted)skippedCleanup+=(int)Math.Min(bin.Count,int.MaxValue);
            new AuditLogStore(local).Append("cleanup",chosen.Length+(emptyBin?1:0),totalBytes,outcomeStr.ToLowerInvariant(),!Direct,$"{chosen.Length} categories");
            return new JObj {["groups"]=result.Categories.Select(c=>new JObj {["group"]=Array.IndexOf(CleanupGroups.Ordered,chosen.FirstOrDefault(x=>x.Name==c.Category)?.Group),["bytes"]=c.Bytes}).Append(new JObj {["group"]=5,["bytes"]=binCompleted?bin.Bytes:0L}),["bytes"]=totalBytes,["seconds"]=clock.Elapsed.TotalSeconds,
                ["quarantined"]=!Direct,["delta"]=measured&&CleanupCore.TryReadSystemFreeSpace(out var after)?(long?)(after-before):null,
                ["outcome"]=outcomeStr,["failed"]=result.Categories.Sum(c=>c.Failed)+(emptied?.Errors.Count??0),
                ["skipped"]=skippedCleanup};
        } finally {
            if(Interlocked.CompareExchange(ref operation,null,cts)==cts)cts.Dispose();
            Busy=false;
        }
    }
}
