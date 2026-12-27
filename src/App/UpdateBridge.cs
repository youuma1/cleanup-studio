using System.Threading;

namespace CleanupStudio;

internal sealed partial class Shell {
    object updateInfo;
    UpdatePackage package;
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
        package=null;updateInfo=null;lastReleaseUrl=null;
        var result=await ReleaseChecker.CheckLatestAsync(token);
        string target=Environment.ProcessPath,command=UpdatePackage.Manager(target);
        UpdatePackage selected=null;
        if(result.UpdateAvailable&&!result.VersionOnly&&command==""){
            try{
                selected=await Task.Run(()=>{
                    using var file=FileGuard.OpenRegularRead(target,true);
                    return UpdatePackage.Select(result,UpdatePackage.Variant(file.Stream));
                },token);
            }catch(Exception) when(!token.IsCancellationRequested){ /* Release page only. */ }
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
        package=selected;
        auditLog.Append("update-check",1,0,"ok",false,$"v{result.LatestVersion}");
        return updateInfo=new {
            currentVersion=result.CurrentVersion,latestVersion=result.LatestVersion,
            updateAvailable=result.UpdateAvailable,changelog=result.Changelog,
            checkedAt=DateTime.UtcNow,versionOnly=result.VersionOnly,
            releaseUrl=result.ReleaseUrl,publishedAt=result.PublishedAt,
            command,bytes=selected?.Zip.Size??0,install=selected!=null&&UpdateSwap.Writable(target)
        };
    }

    async Task InstallUpdate(int operation,CancellationToken cancel){
        var plan=package??throw new InvalidOperationException();
        string target=Environment.ProcessPath;
        if(!UpdateSwap.Writable(target))throw new IOException();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var token=limit.Token;
        IProgress<long> progress=new Progress<long>(n=>Notify("updates.progress",n,operation));
        await Task.Run(async ()=>{
            var id=Guid.NewGuid();
            string dir=UpdateSwap.Stage(target,id),next=Path.Combine(dir,UpdatePackage.Executable);
            using var parent=FileGuard.HoldDirectory(Path.GetDirectoryName(target));
            FileGuard.CreateSettingsDirectory(dir);
            FileGuard.ValidateSettingsDirectory(dir);
            try{
                string hash;
                using(var lease=FileGuard.HoldDirectory(dir))
                using(var handle=FileGuard.CreateExclusiveNewFile(Path.Combine(dir,"archive.zip")))
                using(var zip=new FileStream(handle,FileAccess.ReadWrite)){
                    FileGuard.DeleteOpenHandle(handle);
                    await plan.Download(zip,progress.Report,token);
                    using var output=new FileStream(FileGuard.CreateExclusiveNewFile(next),FileAccess.ReadWrite);
                    await UpdatePackage.Extract(zip,output,token);
                    output.Flush(true);
                    if(UpdatePackage.Variant(output)!=plan.Zip.Name)throw new InvalidDataException();
                    hash=UpdateSwap.Digest(output);
                }
                token.ThrowIfCancellationRequested();
                UpdateSwap.HandOff(id,hash,token);
            }catch{
                UpdateSwap.Clean(dir,UpdatePackage.Executable);
                throw;
            }
        },token);
        package=null;
        closing=true;
    }
}
