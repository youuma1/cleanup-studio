using System.Threading;
using System.Net.Http;

using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;

internal sealed partial class Shell {
    object updateInfo;
    UpdatePackage package;
    InstallContext installContext;
    int checkGeneration;

    internal static bool Due(AppSettings.SettingsData settings,DateTime now)=>
        settings.CheckUpdatesOnStartup&&(settings.LastUpdateCheckUtc<=now.AddDays(-1).Ticks||
            settings.LastUpdateCheckUtc>now.Ticks);

    async Task StartupUpdate(){
        if(!Due(prefs,DateTime.UtcNow))return;
        try{
            await CheckRelease(default);
            if(!closing)Notify("updates.result",updateInfo);
        }catch(Exception ex) when(ex is not OutOfMemoryException){
            System.Diagnostics.Debug.WriteLine("StartupUpdate: "+ex.GetType().Name);
        }
    }

    async Task<object> CheckRelease(CancellationToken token){
        int generation=++checkGeneration;
        package=null;installContext=null;updateInfo=null;lastReleaseUrl=null;
        var result=await ReleaseChecker.CheckLatestAsync(token);
        string target=Environment.ProcessPath??"";
        var context=await Task.Run(()=>InstallMode.Detect(target),token);
        string command=context.Command;
        UpdatePackage selected=null;
        string unavailable=null;
        if(result.UpdateAvailable&&!result.VersionOnly&&!context.IsManaged){
            if(context.PortablePathTooLong)unavailable="pathTooLong";
            else try{
                selected=await Task.Run(()=>UpdatePackage.SelectFor(result,context),token);
            }catch(Exception error) when(error is InvalidDataException or InvalidOperationException or FormatException or ArgumentException){
                unavailable=error is InvalidOperationException?"missingAsset":"releaseUnavailable";
            }
        }
        token.ThrowIfCancellationRequested();
        if(generation!=checkGeneration||closing)throw new OperationCanceledException();
        if(prefs.CheckUpdatesOnStartup){
            try{
                var next=AppSettings.Normalize(prefs);
                next.LastUpdateCheckUtc=DateTime.UtcNow.Ticks;
                AppSettings.Save(root,next);
                prefs=next;
            }catch(Exception ex){
                System.Diagnostics.Trace.TraceWarning(ex.GetType().Name);
            }
        }
        lastReleaseUrl=result.ReleaseUrl;
        bool writable=context.IsInstaller?context.Scope=="machine"||!context.NeedsAdmin:context.IsPortable&&!context.NeedsAdmin;
        bool install=selected!=null&&(context.IsInstaller
            ?context.Scope=="machine"||writable
            :context.IsPortable&&writable);
        bool needsAdmin=context.IsInstaller&&(InstallMode.NeedsRunAs(context)||context.Scope=="machine"||!writable);
        if(selected!=null&&context.IsInstaller&&context.Scope=="user"&&!writable){
            selected=null;
            unavailable="readOnly";
        }
        if(selected!=null&&context.IsPortable&&!writable){
            selected=null;
            unavailable="readOnly";
        }
        package=selected;
        installContext=context;
        auditLog.Append("update-check",1,0,"ok",false,$"v{result.LatestVersion}");
        return updateInfo=new JObj{["currentVersion"]=result.CurrentVersion,
            ["latestVersion"]=result.LatestVersion,
            ["updateAvailable"]=result.UpdateAvailable,
            ["changelog"]=result.Changelog,
            ["checkedAt"]=DateTime.UtcNow,
            ["versionOnly"]=result.VersionOnly,
            ["releaseUrl"]=result.ReleaseUrl,
            ["publishedAt"]=result.PublishedAt,
            ["command"]=command,
            ["bytes"]=selected?.Zip.Size??0,
            ["install"]=install&&selected!=null,
            ["mode"]=context.Kind.ToString().ToLowerInvariant(),
            ["scope"]=context.Scope,
            ["arch"]=context.Arch,
            ["flavor"]=context.Flavor,
            ["file"]=selected?.Zip.Name??"",
            ["needsAdmin"]=needsAdmin,
            ["hash"]="",
            ["unavailable"]=unavailable??(result.UpdateAvailable&&!result.VersionOnly&&!context.IsManaged&&selected==null?"releaseUnavailable":"")};
    }

    async Task InstallUpdate(int operation,CancellationToken cancel){
        var plan=package??throw new UpdateException("releaseUnavailable");
        var context=installContext??throw new UpdateException("releaseUnavailable");
        string target=Environment.ProcessPath??"";
        var live=await Task.Run(()=>InstallMode.Detect(target),cancel);
        if(live.Kind!=context.Kind||live.Scope!=context.Scope||live.Arch!=context.Arch||live.Flavor!=context.Flavor||
            !string.Equals(live.AppDir,context.AppDir,StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("changed");
        if(!context.IsInstaller&&!context.IsPortable)throw new UpdateException("managed");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(20));
        var token=limit.Token;
        IProgress<long> progress=new Progress<long>(n=>Notify("updates.progress",n,operation));
        IProgress<(string name,string hash)> stageProgress=new Progress<(string name,string hash)>(s=>{
            if(operations.Active(operation))Notify("updates.stage",new JObj{["stage"]=s.name,["hash"]=s.hash},operation);
        });
        void Stage(string name,string hash)=>stageProgress.Report((name,hash));
        try{
            await Task.Run(async ()=>{
                if(context.IsInstaller)await SelfUpdate.ApplyInstaller(plan,context,progress.Report,Stage,token);
                else await SelfUpdate.ApplyPortable(plan,context,progress.Report,Stage,token);
            },token);
        }catch(Exception error){
            if(error is OperationCanceledException&&!cancel.IsCancellationRequested)throw new UpdateException("network",error);
            if(error is OperationCanceledException)throw;
            if(error is UpdateException)throw;
            if(error is HttpRequestException||error is InvalidDataException||error is IOException||error is UnauthorizedAccessException||error is System.ComponentModel.Win32Exception||error is InvalidOperationException)
                throw new UpdateException(error is InvalidDataException?"checksum":error is HttpRequestException?"network":"installFailed",error);
            throw;
        }
        package=null;
        installContext=null;
        closing=true;
    }
}
