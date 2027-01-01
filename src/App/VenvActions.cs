using System.Diagnostics;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading;
using JObj = System.Collections.Generic.Dictionary<string, object>;

namespace CleanupStudio;

internal sealed partial class Shell {
    readonly Dictionary<Guid,PathAndVenvInspector.PythonEnvItem> venvCandidates=new();
    readonly Dictionary<Guid,QuarantineEntry[]> venvRecoveries=new();

    internal static object VenvMoveRow(Guid id,PathAndVenvInspector.VenvQuarantineOutcome result)=>new JObj{
        ["id"]=id,["moved"]=result.Moved,["reason"]=result.Reason,["bytes"]=result.Bytes,
        ["files"]=result.Files,["groupId"]=Guid.TryParseExact(result.GroupId,"N",out var group)?group.ToString("D"):""
    };

    internal static object VenvScanRow(Guid id,PathAndVenvInspector.PythonEnvItem item,string blocked,bool privacy)=>new JObj{
        ["id"]=id,["name"]=privacy?item.Kind:item.Name,["kind"]=item.Kind,
        ["path"]=privacy?"••••":SupportDiagnostics.DisplayLine(item.Path),
        ["pythonVersion"]=item.PythonVersion,["sizeBytes"]=item.SizeBytes,
        ["fileCount"]=item.FileCount,["linkedProject"]=item.LinkedProject,
        ["blocked"]=blocked,["longPath"]=item.LongPath
    };

    static bool PythonRunningUnder(string directory){
        foreach(string name in new[]{"python","pythonw","python3","python3w","pypy","pypy3"}){
            var processes=Process.GetProcessesByName(name);
            try{
                foreach(var process in processes){
                    try{
                        string exe=process.MainModule?.FileName;
                        if(exe==null||FileGuard.NormalizePath(exe).StartsWith(
                            FileGuard.NormalizePath(directory).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))return true;
                    }catch(InvalidOperationException){/* Process exited during enumeration. */}
                    catch(System.ComponentModel.Win32Exception){return true;}
                }
            }finally{
                foreach(var process in processes)process.Dispose();
            }
        }
        return false;
    }

    async Task<object> ScanVenvActions(CancellationToken token){
        venvCandidates.Clear();
        using var pick=new FolderBrowserDialog{UseDescriptionForTitle=true,Description=L.T("Choose project folder")};
        if(pick.ShowDialog(this)!=DialogResult.OK)throw new OperationCanceledException();
        string folder=pick.SelectedPath;
        var result=await Task.Run(()=>{
            var scan=PathAndVenvInspector.ScanPythonEnvs([folder],token);
            token.ThrowIfCancellationRequested();
            if(!prefs.Privacy){
                try{StoredReferences.RememberRoot(AppSettings.AppDataDirectory(Workflow.Local),folder);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception){
                    System.Diagnostics.Debug.WriteLine(e.GetType().Name);
                }
            }
            return scan;
        },token);
        var rows=await Task.Run(()=>result.Items.Select(item=>{
            string blocked=prefs.Privacy?"private":item.Blocked;
            if(blocked==""&&PythonRunningUnder(item.FullPath))blocked="python-running";
            return (Item:item,Blocked:blocked);
        }).ToArray(),token);
        return new JObj{
            ["totalBytes"]=result.TotalBytes,["skipped"]=result.Skipped,
            ["items"]=rows.Select(row=>{
                var (item,blocked)=row;
                var id=Guid.NewGuid();
                if(blocked=="")venvCandidates[id]=item;
                return VenvScanRow(id,item,blocked,prefs.Privacy);
            }).ToArray()
        };
    }

    async Task<object> MoveVenvActions(Guid[] ids,CancellationToken token){
        if(prefs.Privacy)throw new InvalidOperationException();
        var items=ids.Select(id=>venvCandidates.GetValueOrDefault(id)??throw new InvalidOperationException()).ToArray();
        if(!Ask(L.T("Move to quarantine?")+"\n"+string.Join("\n",items.Select(x=>
            SupportDiagnostics.DisplayLine(x.FullPath)+" · "+Engine.Size(x.SizeBytes)))))throw new OperationCanceledException();
        foreach(var id in ids)venvCandidates.Remove(id);
        var store=QuarantineStore.Default();
        return await Task.Run(()=>{
            var results=new List<object>();
            DuplicateQuarantineService.Locked(()=>{
                for(int i=0;i<ids.Length;i++){
                    if(token.IsCancellationRequested)break;
                    var item=items[i];
                    PathAndVenvInspector.VenvQuarantineOutcome result;
                    try{result=PathAndVenvInspector.QuarantineUnlinkedEnv(item.FullPath,store,token,PythonRunningUnder,item);}
                    catch(OperationCanceledException){break;}
                    if(result.Reason=="partial-failure"&&Guid.TryParseExact(result.GroupId,"N",out var group))
                        venvRecoveries[group]=store.ListEntries().Where(e=>e.GroupId==result.GroupId).ToArray();
                    results.Add(VenvMoveRow(ids[i],result));
                    if(result.Reason=="partial-failure")break;
                }
            });
            return results.ToArray();
        });
    }

    async Task<bool> RestoreVenvGroup(Guid id,CancellationToken token){
        if(prefs.Privacy||!venvRecoveries.TryGetValue(id,out var group)||group.Length==0)return false;
        if(!Ask(L.T("Restore")+" · "+group.Length))throw new OperationCanceledException();
        await Task.Run(()=>DuplicateQuarantineService.Locked(()=>QuarantineStore.Default().RestoreEntry(group[0].Id,token,group)),token);
        venvRecoveries.Remove(id);
        return true;
    }
}
