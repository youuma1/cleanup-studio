using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace CleanupStudio;

internal static class StorageReport {
    static readonly JsonSerializerOptions PrettyJson=new(){WriteIndented=true};
    internal sealed record SliceRow(string Name,string Kind,long LogicalBytes,long? PhysicalBytes,DateTime? ModifiedUtc);

    internal static string RenderSlice(IEnumerable<SliceRow> rows,bool csv,bool privacy){
        var list=(rows??[]).Take(5000).Select((r,i)=>new SliceRow(
            privacy?$"Item #{i+1}":SupportBundle.ScrubSecrets(SupportDiagnostics.DisplayLine(r.Name)),
            SupportDiagnostics.DisplayLine(r.Kind??""),
            Math.Max(0,r.LogicalBytes),
            r.PhysicalBytes is long p&&p>=0?p:null,
            r.ModifiedUtc)).ToArray();
        if(!csv){
            return JsonSerializer.Serialize(new Dictionary<string,object>{
                ["schemaVersion"]=1,["mode"]="disk-slice",["privacy"]=privacy,["count"]=list.Length,
                ["rows"]=list.Select(r=>new Dictionary<string,object>{
                    ["name"]=r.Name,["kind"]=r.Kind,["logicalBytes"]=r.LogicalBytes,["physicalBytes"]=r.PhysicalBytes,["modifiedUtc"]=r.ModifiedUtc?.ToString("O")
                })
            },PrettyJson);
        }
        var sb=new StringBuilder(list.Length*64+64);
        sb.AppendLine("Name,Kind,LogicalBytes,PhysicalBytes,ModifiedUtc");
        foreach(var r in list){
            sb.Append(SupportDiagnostics.CsvCell(r.Name)).Append(',')
              .Append(SupportDiagnostics.CsvCell(r.Kind)).Append(',')
              .Append(r.LogicalBytes.ToString(CultureInfo.InvariantCulture)).Append(',')
              .Append(r.PhysicalBytes?.ToString(CultureInfo.InvariantCulture)??"").Append(',')
              .Append(SupportDiagnostics.CsvCell(r.ModifiedUtc?.ToString("O")??"")).AppendLine();
        }
        return sb.ToString();
    }

    internal static string Render(bool mask,bool markdown,IEnumerable<DriveSummary> drives,
        DiskScanResult disk,SnapshotDiff diff,IEnumerable<AiRadarItem> models,IEnumerable<DeveloperStorageItem> dev){
        // Only fixed section names and numbers survive private export.
        var rows=new List<object>();
        void Add(string section,string label,long bytes,long? allocated=null){
            rows.Add(new Dictionary<string,object>{["section"]=section,["label"]=mask?"••••":label,["bytes"]=bytes,["allocated"]=allocated});
        }
        foreach(var d in drives)Add("Drive (used / total)",d.Letter+": "+d.Name,d.Used,d.Total);
        if(disk!=null)rows.Add(new Dictionary<string,object>{["section"]="X-Ray",["label"]=mask?"••••":disk.RootPath,["bytes"]=disk.Root.TotalBytes,
            ["breakdown"]=disk.Totals.Breakdown,
            ["note"]="Volume usage can include inaccessible system files, System Volume Information, pagefile.sys, hiberfil.sys and shadow copies. Logical sizes can differ from allocation."});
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
