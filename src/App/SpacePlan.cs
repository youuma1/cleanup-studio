using System.Collections.Generic;

using JObj = System.Collections.Generic.Dictionary<string, object>;
namespace CleanupStudio;
internal sealed partial class Shell {
    // No directory totals. Shared, cloud-only and unidentified files never inflate the estimate.
    internal static object SummarizeSpace(params (string Route,IEnumerable<ScanEntry> Files)[] sources){
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids=new HashSet<FileGuard.FileKey>();
        long total=0;
        var rows=new List<object>();
        foreach(var (route,files) in sources){
            long bytes=0;
            int count=0,overlap=0,unknown=0;
            foreach(var file in files){
                if(file==null||file.Directory)continue;
                if(!file.HasIdentity||file.CloudOnly||file.Links>1||string.IsNullOrEmpty(file.Path)){unknown++;continue;}
                if(!paths.Add(FileGuard.StripExtendedPrefix(file.Path))||!ids.Add(file.Id)){overlap++;continue;}
                bytes+=Math.Max(0,file.PhysicalBytes);count++;
            }
            total+=bytes;
            rows.Add(new JObj{["route"]=route,["count"]=count,["bytes"]=bytes,["overlap"]=overlap,["unknown"]=unknown});
        }
        return new JObj{["total"]=total,["rows"]=rows};
    }

    object SpacePlan(){
        if(workflow.Busy||space.Busy)throw new InvalidOperationException();
        var now=Environment.TickCount64;
        return SummarizeSpace(
            ("cleanup",workflow.Candidates),
            ("dup",matches.Values.Select(x=>x.group).Distinct().SelectMany(g=>g.Files.Skip(1))),
            ("sweeper",now<sweeperScanExpiry?sweeperItems.Values.Select(i=>i.Expected):[]),
            ("dev",space.Artifacts),
            ("ai",now<aiScanExpiry?aiItems.Values.Where(i=>i.Reviewable&&!i.Linked&&!string.IsNullOrEmpty(i.DuplicateGroup))
                .GroupBy(i=>i.DuplicateGroup).SelectMany(g=>g.Skip(1)).Select(i=>i.Expected):[]),
            ("disk",space.Disk?.StaleLargeFiles?.Select(i=>i.Scanned)??[]));
    }
}
