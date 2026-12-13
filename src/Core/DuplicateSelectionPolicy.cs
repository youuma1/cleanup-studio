using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
namespace CleanupStudio;
internal static class DuplicateSelectionPolicy {
static readonly HashSet<string> ProtectedDuplicateFolders=new HashSet<string>(
            new[]{".git",".svn",".hg","node_modules",".vs",".vscode","bin","obj","packages","AppData"},
            StringComparer.OrdinalIgnoreCase);

        internal static bool ProtectedDuplicatePath(string path) {
            return DevSpace.Protected(path)|| path.Split('\\').Any(ProtectedDuplicateFolders.Contains);
        }
        internal static ScanEntry ChooseKeeper(DuplicateSet group,ICollection<ScanEntry> selected) {
            return group.Files.Where(file=>!selected.Contains(file))
                .OrderByDescending(file=>ProtectedDuplicatePath(file.Path))
                .ThenBy(file=>file.Written).ThenBy(file=>file.Created)
                .ThenBy(file=>file.Path,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        }