using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CleanupStudio;

static class QuarantineRecoveryTests {
    public static void Run(string root){
        foreach(var moved in new[]{true,false}){
            var store=new QuarantineStore(Path.Combine(root,"recovery"+moved));
            var path=Path.Combine(root,"recover"+moved+".txt");
            File.WriteAllText(path,"old");
            var entry=store.QuarantineFile(path,QuarantineKind.DiskAnalyzer,default);
            FileGuard.RemoveFileSafe(store.ManifestPath);
            using(var log=new FileStream(FileGuard.CreateExclusiveNewFile(Path.Combine(store.RootDirectory,"pending.log")),FileAccess.Write)){
                log.Write(Encoding.UTF8.GetBytes("Prepared "+JsonSerializer.Serialize(entry)+"\n"+(moved?"Moved "+entry.Id+"\n":"")));
                log.Flush(true);
            }
            File.WriteAllText(path,"new");
            var reopened=new QuarantineStore(store.RootDirectory);
            if(reopened.ListEntries().Length!=1||reopened.ListEntries().Length!=1)throw new Exception("Recovery");
            try{reopened.RestoreEntry(entry.Id,default);throw new Exception("Overwrite");}catch(IOException){}
            if(File.ReadAllText(path)!="new")throw new Exception("Conflict");
        }
    }
}

static class OperationIdentityTests {
    public static void Run(string root){
        var store=new QuarantineStore(Path.Combine(root,"identity"));
        var path=Path.Combine(root,"swap.txt");
        File.WriteAllText(path,"old");
        var scan=FileGuard.Capture(path);
        File.Move(path,path+".old");
        File.WriteAllText(path,"new");
        File.SetLastWriteTimeUtc(path,File.GetLastWriteTimeUtc(path+".old"));
        try{store.QuarantineFile(scan,null,QuarantineKind.DiskAnalyzer,default);throw new Exception("Replacement accepted");}
        catch(IOException e) when(e.Message=="changedSinceScan"){}
        if(File.ReadAllText(path)!="new")throw new Exception("Replacement lost");
    }
}

static class RpcConcurrencyTests {
    public static void Run(){
        var gate=new OperationCoordinator();
        int winner=0,count=0;
        Parallel.For(1,33,i=>{
            try{gate.Reserve(i);winner=i;Interlocked.Increment(ref count);}
            catch(InvalidOperationException){}
        });
        gate.Finish(33);
        if(count!=1||gate.Cancel(33)||!gate.Active(winner)||!gate.Cancel(winner)||gate.Active(winner))throw new Exception("RPC ownership");
        gate.Finish(winner);
        gate.Reserve(34);
    }
}
