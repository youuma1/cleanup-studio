using System.Threading;
using System.Security.Cryptography;

namespace CleanupStudio;
internal sealed partial class Shell {
    internal static bool Transferable(AiRadarItem x)=>x is {Kind:"model",Expected:{HasIdentity:true},Reviewable:true,
        IsDirectory:false,Linked:false,CloudOnly:false,ExternalLink:false,SharedBlobCount:0,OtherModelRefs:0,Blocks.Length:0,
        OllamaBlobs.Length:0,SizeBytes:>0}&&x.Path==x.Expected.Path&&x.SizeBytes==x.Expected.Length&&
        x.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)&&
        !x.Platform.Contains("Ollama",StringComparison.OrdinalIgnoreCase)&&!x.Platform.Contains("Hugging",StringComparison.OrdinalIgnoreCase)&&
        !x.Path.Split('\\').Any(s=>new[]{"blobs","snapshots",".ollama","huggingface"}.Contains(s,StringComparer.OrdinalIgnoreCase));

    internal static string VerifiedCopy(ScanEntry entry,string folder,long free,CancellationToken token,string[] roots=null){
        ValidateFolder(folder,roots);
        if(free<entry.Length||entry.Length<=0)throw new IOException();
        using var lease=FileGuard.HoldDirectory(folder);
        using var source=FileGuard.OpenVerifiedRead(entry,true,true);
        if(entry.Links!=1||entry.Streams!=StreamState.DefaultOnly)throw new IOException();
        var dest=Path.Combine(folder,Path.GetFileName(entry.Path));
        using var handle=FileGuard.CreateExclusiveNewFile(Path.Combine(folder,Guid.NewGuid().ToString("N")+".partial"));
        using var output=new FileStream(handle,FileAccess.ReadWrite,1);
        try{
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer=new byte[131072];
            byte[] Read(Stream input,Stream target){
                int n;
                while((n=input.Read(buffer))>0){
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer,0,n);
                    target?.Write(buffer,0,n);
                }
                return hash.GetHashAndReset();
            }
            byte[] digest=Read(source.Stream,output);
            output.Flush(true);
            output.Position=0;
            if(output.Length!=entry.Length||!digest.SequenceEqual(Read(output,null)))throw new IOException();
            token.ThrowIfCancellationRequested();
            FileGuard.PublishNew(handle,dest);
            return Convert.ToBase64String(digest);
        }catch{
            FileGuard.DeleteOpenHandle(handle);
            throw;
        }
    }

    async Task<object> Transfer(Request req,CancellationToken token){
        if(prefs.Privacy||req.Data.GetProperty("scanId").GetGuid()!=aiScanId||Environment.TickCount64>=aiScanExpiry||
            !aiItems.TryGetValue(req.Data.GetProperty("id").GetGuid(),out var x)||!Transferable(x))throw new InvalidOperationException();
        var folder=PickRoot()??throw new OperationCanceledException();
        ValidateFolder(folder);
        var dest=Path.Combine(folder,Path.GetFileName(x.Path));
        var free=new DriveInfo(Path.GetPathRoot(folder)).AvailableFreeSpace;
        if(free<x.SizeBytes||FileGuard.PathExists(dest))throw new IOException();
        if(!Ask($"{L.T("Copy")} · {x.SizeBytes:N0} B\n{x.Path}\n→ {dest}\n{L.T("Free space")} · {free:N0} B\n{L.T("Keep the original until the copy passes SHA-256 verification.")}"))throw new OperationCanceledException();
        var digest=await Task.Run(()=>VerifiedCopy(x.Expected,folder,free,token),token);
        auditLog.Append("ai",1,0,"ok",false,"copy");
        bool moved=false;
        if(Ask($"{L.T("Verified copy")}\n{dest}\nSHA-256 {Convert.ToHexString(Convert.FromBase64String(digest))}\n{x.Path} → {L.T("Quarantine")}\n{L.T("Move to quarantine?")}")){
            await Task.Run(()=>{
                using var proof=FileGuard.OpenRegularRead(dest);
                if(Convert.ToBase64String(SHA256.HashData(proof.Stream))!=digest)throw new IOException();
                var rules=new Exclusions(Workflow.Local,home);
                if(rules.State!=ExclusionStorageState.Ready||rules.Matches(x.Path))throw new IOException();
                QuarantineStore.Default().QuarantineFile(x.Expected,digest,QuarantineKind.AiModel,token);
            },token);
            moved=true;
            ClearAiScan();
            auditLog.Append("ai",1,x.SizeBytes,"ok",true,"transfer");
        }
        return new {moved};
    }
}
