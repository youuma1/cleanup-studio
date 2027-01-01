using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;

namespace CleanupStudio;

internal static class PathAndVenvInspector {
    internal static readonly string[] WatchedBinaries=[
        "python.exe","pip.exe","node.exe","npm.cmd","git.exe","dotnet.exe","go.exe","cargo.exe","uv.exe"
    ];

    internal sealed class PathEntryInfo(int index,string scope,string path,bool exists,bool duplicate,bool windowsAppsTrap){
        [JsonPropertyName("index")] public int Index=>index;
        [JsonPropertyName("scope")] public string Scope=>scope;
        [JsonPropertyName("path")] public string Path=>path;
        [JsonPropertyName("exists")] public bool Exists=>exists;
        [JsonPropertyName("duplicate")] public bool Duplicate=>duplicate;
        [JsonPropertyName("windowsAppsTrap")] public bool WindowsAppsTrap=>windowsAppsTrap;
    }

    internal sealed class ShadowedBinaryInfo(string binary,string winner,string[] shadowed,bool windowsAppsTrap){
        [JsonPropertyName("binary")] public string Binary=>binary;
        [JsonPropertyName("winner")] public string Winner=>winner;
        [JsonPropertyName("shadowed")] public string[] Shadowed=>shadowed;
        [JsonPropertyName("windowsAppsTrap")] public bool WindowsAppsTrap=>windowsAppsTrap;
    }

    internal sealed class PathAuditReport(int totalEntries,int duplicateCount,int missingCount,int shadowedCount,PathEntryInfo[] entries,ShadowedBinaryInfo[] shadows){
        [JsonPropertyName("totalEntries")] public int TotalEntries=>totalEntries;
        [JsonPropertyName("duplicateCount")] public int DuplicateCount=>duplicateCount;
        [JsonPropertyName("missingCount")] public int MissingCount=>missingCount;
        [JsonPropertyName("shadowedCount")] public int ShadowedCount=>shadowedCount;
        [JsonPropertyName("entries")] public PathEntryInfo[] Entries=>entries;
        [JsonPropertyName("shadows")] public ShadowedBinaryInfo[] Shadows=>shadows;
    }

    internal sealed class PythonEnvItem(string kind,string name,string path,string projectPath,string pythonVersion,long sizeBytes,int fileCount,string lastModifiedUtc,bool linkedProject,string blocked="",bool longPath=false){
        [JsonPropertyName("kind")] public string Kind=>kind;
        [JsonPropertyName("name")] public string Name=>name;
        [JsonPropertyName("path")] public string Path=>path;
        [JsonPropertyName("projectPath")] public string ProjectPath=>projectPath;
        [JsonPropertyName("pythonVersion")] public string PythonVersion=>pythonVersion;
        [JsonPropertyName("sizeBytes")] public long SizeBytes=>sizeBytes;
        [JsonPropertyName("fileCount")] public int FileCount=>fileCount;
        [JsonPropertyName("lastModifiedUtc")] public string LastModifiedUtc=>lastModifiedUtc;
        [JsonPropertyName("linkedProject")] public bool LinkedProject=>linkedProject;
        [JsonPropertyName("blocked")] public string Blocked=>blocked;
        [JsonPropertyName("longPath")] public bool LongPath=>longPath;
        [JsonIgnore] internal string FullPath {get;init;}
    }

    internal sealed class PythonEnvScanResult(PythonEnvItem[] items,long totalBytes,int skipped){
        [JsonPropertyName("items")] public PythonEnvItem[] Items=>items;
        [JsonPropertyName("totalBytes")] public long TotalBytes=>totalBytes;
        [JsonPropertyName("skipped")] public int Skipped=>skipped;
    }

    static string NormalizePathEntry(string raw){
        if(string.IsNullOrWhiteSpace(raw))return "";
        string s=raw.Trim().Trim('"');
        if(s.Length==0)return "";
        try{
            if(s.Contains('%',StringComparison.Ordinal))s=Environment.ExpandEnvironmentVariables(s);
        }catch{}
        return s.TrimEnd('\\','/');
    }

    static bool IsWindowsApps(string dir)=>
        !string.IsNullOrEmpty(dir)&&
        dir.Replace('/','\\').Contains(@"\Microsoft\WindowsApps",StringComparison.OrdinalIgnoreCase);

    internal static PathAuditReport AnalyzePath(
        string userPath=null,
        string systemPath=null,
        bool privacy=false,
        Func<string,bool> dirExists=null,
        Func<string,string,bool> fileExists=null){
        string rawSys=systemPath??Environment.GetEnvironmentVariable("PATH",EnvironmentVariableTarget.Machine)??"";
        string rawUser=userPath??Environment.GetEnvironmentVariable("PATH",EnvironmentVariableTarget.User)??"";
        dirExists??=Directory.Exists;
        fileExists??=(dir,bin)=>{try{return File.Exists(Path.Combine(dir,bin));}catch{return false;}};

        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<PathEntryInfo>();
        var binaryHits=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        int dupCount=0,missingCount=0,idx=0;

        void Process(string raw,string scope){
            if(string.IsNullOrWhiteSpace(raw))return;
            foreach(string part in raw.Split(';',StringSplitOptions.RemoveEmptyEntries)){
                string norm=NormalizePathEntry(part);
                if(norm.Length==0)continue;
                idx++;
                bool dup=!seen.Add(norm);
                bool exists=false;
                try{exists=dirExists(norm);}catch{exists=false;}
                bool trap=IsWindowsApps(norm);
                if(dup)dupCount++;
                if(!exists)missingCount++;
                string display=privacy?SupportBundle.ScrubSecrets(norm):SupportDiagnostics.DisplayLine(norm);
                entries.Add(new PathEntryInfo(idx,scope,display,exists,dup,trap));
                if(exists&&!dup){
                    foreach(string bin in WatchedBinaries){
                        if(fileExists(norm,bin)){
                            if(!binaryHits.TryGetValue(bin,out var list))binaryHits[bin]=list=new List<string>();
                            list.Add(Path.Combine(norm,bin));
                        }
                    }
                }
                if(entries.Count>=256)break;
            }
        }

        // Windows resolves System PATH before User PATH
        Process(rawSys,"system");
        Process(rawUser,"user");

        var shadows=new List<ShadowedBinaryInfo>();
        foreach(var (bin,hits) in binaryHits){
            if(hits.Count<2)continue;
            bool trap=IsWindowsApps(Path.GetDirectoryName(hits[0])??"")&&
                (bin.Equals("python.exe",StringComparison.OrdinalIgnoreCase)||bin.Equals("python3.exe",StringComparison.OrdinalIgnoreCase));
            string winner=privacy?SupportBundle.ScrubSecrets(hits[0]):SupportDiagnostics.DisplayLine(hits[0]);
            var rest=hits.Skip(1).Select(h=>privacy?SupportBundle.ScrubSecrets(h):SupportDiagnostics.DisplayLine(h)).ToArray();
            shadows.Add(new ShadowedBinaryInfo(bin,winner,rest,trap));
        }
        shadows.Sort((a,b)=>string.CompareOrdinal(a.Binary,b.Binary));
        return new PathAuditReport(entries.Count,dupCount,missingCount,shadows.Count,entries.ToArray(),shadows.ToArray());
    }

    static readonly HashSet<string> VenvDirNames=new(StringComparer.OrdinalIgnoreCase){".venv","venv","env",".env-py",".conda"};
    static readonly HashSet<string> SkipDirNames=new(StringComparer.OrdinalIgnoreCase){
        ".git","node_modules","target","bin","obj","__pycache__",".vs",".idea","dist","build","Windows","Program Files","Program Files (x86)"
    };
    static readonly string[] ProjectMarkers=["pyproject.toml","requirements.txt","setup.py","Pipfile","environment.yml","poetry.lock",".git"];

    internal static string ParsePyVenvVersion(string content){
        if(string.IsNullOrWhiteSpace(content))return "";
        foreach(string line in content.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            int eq=line.IndexOf('=');
            if(eq<=0)continue;
            string key=line.Substring(0,eq).Trim();
            if(key.Equals("version",StringComparison.OrdinalIgnoreCase)||key.Equals("version_info",StringComparison.OrdinalIgnoreCase)){
                string val=line.Substring(eq+1).Trim();
                int sp=val.IndexOf(' ');
                if(sp>0)val=val.Substring(0,sp);
                if(val.Length is >0 and <=32)return SupportDiagnostics.DisplayLine(val);
            }
        }
        return "";
    }

    internal static PythonEnvScanResult ScanPythonEnvs(string[] roots,CancellationToken token,bool privacy=false,int maxDepth=4){
        if(roots==null||roots.Length==0)return new PythonEnvScanResult([],0,0);
        var found=new List<PythonEnvItem>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped=0;

        void Walk(string dir,int depth){
            token.ThrowIfCancellationRequested();
            if(depth>maxDepth||found.Count>=128)return;
            if(!FileGuard.SafeDirectory(dir)){skipped++;return;}
            string[] subs;
            try{subs=Directory.GetDirectories(dir);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){skipped++;return;}

            foreach(string sub in subs){
                token.ThrowIfCancellationRequested();
                string name=Path.GetFileName(sub);
                if(string.IsNullOrEmpty(name)||SkipDirNames.Contains(name))continue;
                if(!FileGuard.SafeDirectory(sub)){skipped++;continue;}

                bool isVenv=File.Exists(Path.Combine(sub,"pyvenv.cfg"));
                bool isConda=!isVenv&&Directory.Exists(Path.Combine(sub,"conda-meta"));
                if(isVenv||isConda){
                    if(!seen.Add(sub))continue;
                    string ver="";
                    if(isVenv){
                        try{
                            string cfg=Path.Combine(sub,"pyvenv.cfg");
                            using var opened=FileGuard.OpenRegularRead(cfg);
                            if(opened.Stream.Length is >0 and <=16384){
                                using var sr=new StreamReader(opened.Stream);
                                ver=ParsePyVenvVersion(sr.ReadToEnd());
                            }
                        }catch{}
                    }
                    long bytes=0;int files=0;DateTime latest=DateTime.MinValue;
                    var totals=new ScanTotals();
                    bool longPath=sub.Length>=260;
                    foreach(var entry in FastScanner.Walk(sub,totals,token,false,false,DateTime.MinValue,true)){
                        longPath|=entry.Path.Length>=260;
                        if(entry.Directory)continue;
                        bytes+=entry.Length;
                        files++;
                        if(entry.Written>latest)latest=entry.Written;
                    }
                    skipped+=(int)Math.Min(int.MaxValue,totals.Skipped);
                    bool linked=ProjectMarkers.Any(m=>File.Exists(Path.Combine(dir,m))||Directory.Exists(Path.Combine(dir,m)));
                    string dispPath=privacy?SupportBundle.ScrubSecrets(sub):SupportDiagnostics.DisplayLine(sub);
                    string dispProj=privacy?SupportBundle.ScrubSecrets(dir):SupportDiagnostics.DisplayLine(dir);
                    string label=privacy?name:Path.GetFileName(dir)+"\\"+name;
                    found.Add(new PythonEnvItem(
                        isConda?"conda":"venv",
                        SupportDiagnostics.DisplayLine(label),
                        dispPath,
                        dispProj,
                        ver,
                        bytes,
                        files,
                        (latest==DateTime.MinValue?Directory.GetLastWriteTimeUtc(sub):latest).ToString("O",CultureInfo.InvariantCulture),
                        linked,
                        linked?"linked-project":totals.Errors!=0||totals.Skipped!=0?"incomplete-scan":"",
                        longPath){FullPath=sub});
                    continue; // Do not recurse inside a detected env
                }

                if(VenvDirNames.Contains(name))continue;
                Walk(sub,depth+1);
            }
        }

        foreach(string root in roots){
            if(string.IsNullOrWhiteSpace(root)||!Directory.Exists(root))continue;
            Walk(root,0);
        }
        found.Sort((a,b)=>b.SizeBytes.CompareTo(a.SizeBytes));
        return new PythonEnvScanResult(found.ToArray(),found.Sum(x=>x.SizeBytes),skipped);
    }

    internal sealed record VenvQuarantineOutcome(
        [property: JsonPropertyName("moved")] bool Moved,
        [property: JsonPropertyName("reason")] string Reason,
        [property: JsonPropertyName("bytes")] long Bytes,
        [property: JsonPropertyName("files")] int Files,
        [property: JsonPropertyName("groupId")] string GroupId="");

    internal static VenvQuarantineOutcome QuarantineUnlinkedEnv(
        string envPath,
        QuarantineStore store,
        CancellationToken token=default,
        Func<string,bool> isPythonRunningUnder=null,
        PythonEnvItem expected=null){
        if(string.IsNullOrWhiteSpace(envPath)||store==null)return new(false,"invalid-input",0,0);
        if(!FileGuard.IsAbsoluteDrivePath(envPath)||QuarantineStore.IsSystemRestoreTarget(envPath)||!FileGuard.SafeDirectory(envPath))
            return new(false,"protected-or-unsafe",0,0);
        bool isVenv=File.Exists(FileGuard.NativePath(Path.Combine(envPath,"pyvenv.cfg")));
        bool isConda=!isVenv&&Directory.Exists(FileGuard.NativePath(Path.Combine(envPath,"conda-meta")));
        if(!isVenv&&!isConda)return new(false,"stale-not-env",0,0);
        string parentDir=Path.GetDirectoryName(envPath.TrimEnd('\\'));
        if(!string.IsNullOrEmpty(parentDir)&&ProjectMarkers.Any(m=>File.Exists(Path.Combine(parentDir,m))||Directory.Exists(Path.Combine(parentDir,m))))
            return new(false,"linked-project",0,0);
        if(isPythonRunningUnder!=null&&isPythonRunningUnder(envPath))
            return new(false,"python-running",0,0);

        var totals=new ScanTotals();
        var entries=new List<ScanEntry>();
        var dirs=new List<string>();
        foreach(var entry in FastScanner.Walk(envPath,totals,token,false,false,DateTime.MinValue,includeDirectories:true)){
            token.ThrowIfCancellationRequested();
            if(entry.Directory)dirs.Add(entry.Path);
            else entries.Add(entry);
        }
        if(totals.Errors>0||totals.Skipped>0)return new(false,"incomplete-scan",0,0);
        if(entries.Count==0)return new(false,"stale-selection",0,0);
        if(expected!=null&&(entries.Count!=expected.FileCount||entries.Sum(f=>f.Length)!=expected.SizeBytes||
            entries.Select(f=>f.Written).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(FileGuard.NativePath(envPath))).Max().ToString("O",CultureInfo.InvariantCulture)!=expected.LastModifiedUtc))
            return new(false,"stale-selection",0,0);
        long movedBytes=0;int movedFiles=0;
        string groupId=Guid.NewGuid().ToString("N");
        try{
            foreach(var f in entries){
                token.ThrowIfCancellationRequested();
                store.QuarantineFile(f,expectedHash:null,kind:QuarantineKind.DiskAnalyzer,cancel:token,groupId:groupId,allowReadOnly:true);
                movedBytes+=f.Length;
                movedFiles++;
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException){
            // A transfer can publish a recovery entry before reporting failure.
            if(movedFiles!=0||store.ListEntries().Any(e=>e.GroupId==groupId))
                return new(false,"partial-failure",movedBytes,movedFiles,groupId);
            if(ex is OperationCanceledException)throw;
            return new(false,"move-failed",0,0);
        }
        try{
            var parents=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in entries){
                for(string parent=Path.GetDirectoryName(entry.Path);parent!=null&&parents.Add(parent)&&
                    !string.Equals(parent,envPath,StringComparison.OrdinalIgnoreCase);parent=Path.GetDirectoryName(parent)){}
            }
            foreach(var d in dirs.Where(parents.Contains).OrderByDescending(x=>x.Length)){
                string nd=FileGuard.NativePath(d);
                if(Directory.Exists(nd)&&!Directory.EnumerateFileSystemEntries(nd).Any())FileGuard.RemoveEmptyDirectorySafe(d);
            }
            string ne=FileGuard.NativePath(envPath);
            if(Directory.Exists(ne)&&!Directory.EnumerateFileSystemEntries(ne).Any())
                FileGuard.RemoveEmptyDirectorySafe(envPath);
        }catch{}
        return new(true,"ok",movedBytes,movedFiles,groupId);
    }
}
