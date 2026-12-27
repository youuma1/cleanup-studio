using System.Threading;
namespace CleanupStudio;
internal static class DuplicateQuarantineService {
    internal static void Locked(Action action){
        using var mutex=NamedMutex.Cleanup();
        try {if(!mutex.WaitOne(0))throw new IOException();}
        catch(AbandonedMutexException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
        try {action();} finally {mutex.ReleaseMutex();}
    }
    internal static void Check(Exclusions rules,string path){
        ProtectedPaths.EnsureFileAllowed(path);
        if(rules.State!=ExclusionStorageState.Ready||rules.Matches(path)||DuplicateSelectionPolicy.ProtectedDuplicatePath(path))
            throw new IOException();
    }
    internal static void Move(DuplicateSet group,ScanEntry keep,ScanEntry[] copies,string local,string profile,QuarantineStore store,CancellationToken token){
        Locked(()=>{
            using var batch=store.BeginBatch();
            MoveLocked(group,keep,copies,local,profile,store,token);
        });
    }
    internal static void MoveLocked(DuplicateSet group,ScanEntry keep,ScanEntry[] copies,string local,string profile,QuarantineStore store,CancellationToken token){
        if(!group.Files.Contains(keep)||copies.Contains(keep)||copies.Any(f=>!group.Files.Contains(f)))throw new IOException();
        using var guard=FileGuard.OpenVerifiedRead(keep,false);
        // OpenVerifiedRead denies writes and deletion until the whole group is done.
        if(!NamedStreams.IsSafe(NamedStreams.Inspect(guard.Stream.SafeFileHandle)))throw new IOException("unexpectedStreams");
        if(DuplicateFinder.HashStream(guard.Stream,false,token)!=group.Hash)throw new IOException("changedSinceScan");
        foreach(var file in copies){
            var rules=new Exclusions(local,profile);
            Check(rules,file.Path);
            Check(rules,keep.Path);
            if(!NamedStreams.IsSafe(file.Streams))throw new IOException("unexpectedStreams");
            store.QuarantineFile(file,group.Hash,QuarantineKind.Duplicate,token);
        }
    }
}
