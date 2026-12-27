using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal static class StorageReport {
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    internal static string Render(bool mask,bool markdown,IEnumerable<DriveSummary> drives,
        DiskScanResult disk,SnapshotDiff diff,IEnumerable<AiRadarItem> models,IEnumerable<DeveloperStorageItem> dev){
        // Only fixed section names and numbers survive private export.
        var rows=new List<object>();
        void Add(string section,string label,long bytes,long? allocated=null){
            rows.Add(new {section,label=mask?"••••":label,bytes,allocated});
        }
        foreach(var d in drives)Add("Drive (used / total)",d.Letter+": "+d.Name,d.Used,d.Total);
        if(disk!=null)rows.Add(new {section="X-Ray",label=mask?"••••":disk.RootPath,bytes=disk.Root.TotalBytes,
            breakdown=disk.Totals.Breakdown,
            note="Volume usage can include inaccessible system files, System Volume Information, pagefile.sys, hiberfil.sys and shadow copies. Logical sizes can differ from allocation."});
        if(diff!=null){
            Add("Snapshot Δ","",diff.Delta);
            foreach(var x in diff.Changes.Take(100))Add("Folder Δ",x.Path,x.Delta);
        }
        foreach(var x in models)Add(x.CloudOnly?"AI Radar (cloud)":"AI Radar",x.Path,x.LogicalBytes,x.UniqueBytes);
        foreach(var x in dev)Add(x.Category=="vhdx"?"WSL / Docker":"Dev",x.Path,x.SizeBytes,x.AllocatedBytes);
        var json=JsonSerializer.Serialize(rows,PrettyJson);
        return markdown?"# Cleanup Studio (bytes)\n\n```json\n"+json+"\n```":json;
    }
}
