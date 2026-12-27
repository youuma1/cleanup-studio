using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace CleanupStudio;
internal static class DuplicateSelectionPolicy {
        static readonly DateTime MinValidFileTimeUtc=new DateTime(1601,1,1,0,0,1,DateTimeKind.Utc);
        static readonly HashSet<string> ProtectedDuplicateFolders=new HashSet<string>(
            new[]{".git",".svn",".hg","node_modules",".vs",".vscode","bin","obj","packages","AppData"},
            StringComparer.OrdinalIgnoreCase);

        internal static bool ProtectedDuplicatePath(string path) {
            return DevSpace.Protected(path)|| path.Split('\\').Any(ProtectedDuplicateFolders.Contains);
        }
        internal static bool HasValidLastWrite(DateTime utc) {
            if(utc.Kind==DateTimeKind.Local)utc=utc.ToUniversalTime();
            return utc.Kind==DateTimeKind.Utc && utc>=MinValidFileTimeUtc && utc.Year<9999;
        }
        internal static DateTime? TryGetLastWriteUtc(ScanEntry file) {
            if(file==null)return null;
            var candidate=file.Written!=default?file.Written:file.LastWriteUtc;
            if(candidate.Kind==DateTimeKind.Local)candidate=candidate.ToUniversalTime();
            return HasValidLastWrite(candidate)?candidate:null;
        }
        internal static string FormatLastWriteUtc(ScanEntry file) {
            var utc=TryGetLastWriteUtc(file);
            return utc.HasValue?utc.Value.ToString("O",CultureInfo.InvariantCulture):null;
        }
        internal static ScanEntry ChooseKeeper(DuplicateSet group,ICollection<ScanEntry> selected) {
            return group.Files.Where(file=>!selected.Contains(file))
                .OrderByDescending(file=>ProtectedDuplicatePath(file.Path))
                .ThenBy(file=>file.Written).ThenBy(file=>file.Created)
                .ThenBy(file=>file.Path,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        internal static ScanEntry ChooseByStrategy(DuplicateSet group,string strategy) {
            if(group?.Files==null || group.Files.Length<2)return null;
            if(group.Files.Any(file=>ProtectedDuplicatePath(file.Path)))return null;
            if(strategy=="shortest") {
                return group.Files
                    .OrderBy(file=>file.Path.Length)
                    .ThenBy(file=>file.Path,StringComparer.OrdinalIgnoreCase)
                    .ThenBy(file=>file.Path,StringComparer.Ordinal)
                    .First();
            }
            if(strategy is not ("newest" or "oldest"))return null;
            var stamped=new List<(ScanEntry File,DateTime Utc)>(group.Files.Length);
            foreach(var file in group.Files) {
                var utc=TryGetLastWriteUtc(file);
                if(!utc.HasValue)return null;
                stamped.Add((file,utc.Value));
            }
            var ordered=strategy=="newest"
                ? stamped.OrderByDescending(x=>x.Utc)
                : stamped.OrderBy(x=>x.Utc);
            return ordered
                .ThenBy(x=>x.File.Path,StringComparer.OrdinalIgnoreCase)
                .ThenBy(x=>x.File.Path,StringComparer.Ordinal)
                .First().File;
        }
}