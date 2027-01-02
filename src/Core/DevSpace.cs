using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.ComponentModel;
using System.Security.Cryptography;

namespace CleanupStudio;

internal sealed class DevSpace {
    internal record Artifact(ScanEntry Manifest,ScanEntry Proof,string Kind,string Restore,string Path) {
        internal Guid Id=Guid.NewGuid();
        internal long Bytes;
        internal DateTime Activity,Modified;
        internal List<ScanEntry> Files=new();
        internal bool Partial,Whole,GitApproved;
        internal bool NeedsGit=>Kind=="Node.js"&&Is(System.IO.Path.GetFileName(Path),"dist","build");
        internal ScanEntry Root;
        internal List<ScanEntry> Dirs=new();
        internal long Recoverable=>Files.Sum(f=>f.Length);
    }
    static bool Is(string name,params ReadOnlySpan<string> names) {
        foreach(var candidate in names)if(string.Equals(candidate,name,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }
    static bool Manifest(string name,string kind)=>kind switch {
        "Node.js"=>Is(name,"package.json"),
        "Rust"=>Is(name,"Cargo.toml"),
        ".NET"=>Is(Path.GetExtension(name),".csproj",".fsproj",".sln",".slnx"),
        "Python" or "Python venv"=>Is(name,"pyproject.toml","requirements.txt","setup.py"),
        "JVM"=>Is(name,"build.gradle","build.gradle.kts","pom.xml"),
        "CMake"=>Is(name,"CMakeLists.txt"),
        "Zig"=>Is(name,"build.zig"),
        _=>false
    };
    static (string kind,string restore)[] patterns=[
        ("Node.js","npm ci"),("Rust","cargo build"),(".NET","dotnet build"),
        ("Python","python -m compileall ."),("Python venv","python -m venv .venv"),
        ("JVM","gradle build"),("CMake","cmake --build build"),("Zig","zig build")
    ];
    static bool Folder(string name,string kind)=>kind switch {
        "Node.js"=>Is(name,"node_modules","dist","build",".next",".nuxt",".svelte-kit",".astro",".turbo",".vite",".parcel-cache"),
        "Rust"=>Is(name,"target"),
        ".NET"=>Is(name,"bin","obj"),
        "Python"=>Is(name,"__pycache__",".pytest_cache",".mypy_cache",".ruff_cache",".tox",".nox"),
        "Python venv"=>Is(name,".venv","venv"),
        "JVM"=>Is(name,"build","target",".gradle"),
        "CMake"=>Is(name,"build")||name.StartsWith("cmake-build-",StringComparison.OrdinalIgnoreCase)||name.StartsWith("build-",StringComparison.OrdinalIgnoreCase),
        "Zig"=>Is(name,".zig-cache","zig-cache","zig-out"),
        _=>false
    };
    // Never infer that every file in an output directory is generated.
    static bool Generated(string name,string kind) {
        string ext=Path.GetExtension(name);
        return kind switch {
            "Python" or "Python venv"=>Is(ext,".pyc",".pyo"),
            ".NET"=>Is(ext,".pdb",".resources"),
            "Rust"=>Is(ext,".rlib",".rmeta",".o",".pdb"),
            "CMake"=>Is(ext,".o",".pch",".pdb"),
            "JVM"=>Is(ext,".class",".dex"),
            "Node.js"=>Is(ext,".tsbuildinfo"),
            "Zig"=>Is(ext,".o",".obj",".pdb"),
            _=>false
        };
    }
    static bool Access(Exception ex)=>ex is IOException or UnauthorizedAccessException or Win32Exception;
    internal static bool Protected(string path) {
        foreach(var folder in SystemFolders) {
            var dir=Environment.GetFolderPath(folder);
            if(dir.Length>0 && (Is(path,dir)||path.StartsWith(dir+"\\",StringComparison.OrdinalIgnoreCase)))return true;
        }
        return false;
    }
    static readonly Environment.SpecialFolder[] SystemFolders=[Environment.SpecialFolder.Windows,Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData,Environment.SpecialFolder.System];
    internal readonly List<Artifact> Items=new();
    internal readonly ScanTotals Stats=new();
    internal void Scan(string root,Exclusions rules,CancellationToken token) {
        root=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(root));
        if(!FileGuard.SafeDirectory(root)||Protected(root))throw new IOException();
        var pending=new Stack<(string path,List<Artifact> owner)>();
        pending.Push((root,[]));
        while(pending.TryPop(out var dir)) {
            token.ThrowIfCancellationRequested();
            if(Protected(dir.path)||rules.Matches(dir.path))continue;
            var entries=FastScanner.Walk(dir.path,Stats,token,true,false,DateTime.MaxValue,true).ToList();
            var markers=patterns.Select(p=>(p.kind,p.restore,file:entries.FirstOrDefault(e=>!e.Directory&&e.HasIdentity&&Manifest(e.Name,p.kind))))
                .Where(m=>m.file!=null).ToList();
            List<Artifact> owner=markers.Count>0?new():dir.owner;
            foreach(var d in entries.Where(e=>e.Directory)) {
                if(Is(d.Name,".git",".hg",".svn")||rules.Matches(d.Path))continue;
                var m=markers.FirstOrDefault(m=>Folder(d.Name,m.kind));
                if(m.file==null) {
                    if(!patterns.Any(p=>Folder(d.Name,p.kind)))pending.Push((d.Path,owner));
                    continue;
                }
                ScanEntry proof=null;
                if(m.kind=="CMake") {
                    proof=FastScanner.Walk(d.Path,Stats,token,true,false,DateTime.MaxValue)
                        .FirstOrDefault(f=>f.HasIdentity&&Is(f.Name,"CMakeCache.txt"));
                    if(proof==null)continue;
                }
                var item=new Artifact(m.file,proof,m.kind,Is(m.file.Name,"pom.xml")?"mvn package":m.restore,d.Path);
                try {item.Root=FileGuard.Capture(d.Path,true);}
                catch(Exception ex) when(Access(ex)){Stats.Errors++;continue;}
                item.Modified=item.Root.Written;
                item.Whole=item.NeedsGit||Is(d.Name,"node_modules","target","bin","obj",".venv",".zig-cache","zig-cache")&&m.kind!="JVM"&&!Is(Path.GetExtension(m.file.Name),".fsproj");
                long before=Stats.Errors+Stats.Skipped;
                static bool HasVcsSegment(ReadOnlySpan<char> path) {
                    foreach(var range in path.Split('\\')) {
                        var seg=path[range];
                        if(seg.Equals(".git",StringComparison.OrdinalIgnoreCase)||
                           seg.Equals(".svn",StringComparison.OrdinalIgnoreCase)||
                           seg.Equals(".hg",StringComparison.OrdinalIgnoreCase))return true;
                    }
                    return false;
                }
                FileGuard.DirectoryLease cachedParent=null;
                try {
                    foreach(var f in FastScanner.Walk(d.Path,Stats,token,false,false,DateTime.MaxValue,true)) {
                        if(Is(f.Name,".git",".hg",".svn")||!f.HasIdentity||rules.Matches(f.Path))item.Partial=true;
                        if(f.Written>item.Modified)item.Modified=f.Written;
                        if(f.Directory){item.Dirs.Add(f);continue;}
                        item.Bytes+=f.Length;
                        if(!f.HasIdentity||(!item.Whole&&(f.Length<=0||!Generated(f.Name,m.kind)))||rules.Matches(f.Path)||
                            HasVcsSegment(f.Path))continue;
                        try {
                            string parent=Path.GetDirectoryName(f.Path);
                            if(cachedParent==null||!string.Equals(cachedParent.PinnedPath,parent,StringComparison.Ordinal)) {
                                cachedParent?.Dispose();
                                cachedParent=FileGuard.HoldDirectory(parent);
                            }
                            using var read=FileGuard.OpenVerifiedRead(f,true,pinnedParent:cachedParent);
                            if(f.Links==1&&f.Streams==StreamState.DefaultOnly)item.Files.Add(f);else item.Partial=true;
                        } catch(Exception ex) when(Access(ex)){
                            cachedParent?.Dispose();
                            cachedParent=null;
                            item.Partial=true;
                        }
                    }
                } finally { cachedParent?.Dispose(); }
                item.Partial|=before!=Stats.Errors+Stats.Skipped;
                // The execute path refuses incomplete artifacts for every project type.
                // Keep inventory totals, but do not offer a plan for these files.
                if(item.Partial||rules.State!=ExclusionStorageState.Ready)item.Files.Clear();
                Items.Add(item);
                owner.Add(item);
            }
            foreach(var f in entries.Where(e=>!e.Directory))
                foreach(var item in owner)if(item.Activity<f.Written)item.Activity=f.Written;
        }
    }

    internal static (long bytes,int skipped) Execute(Artifact[] items,Exclusions rules,bool dry,CancellationToken token,bool direct=false,QuarantineStore store=null) {
        if(rules.State!=ExclusionStorageState.Ready)throw new IOException();
        long bytes=0;
        int skipped=0;
        if(!dry&&!direct)store??=QuarantineStore.Default();
        using var batch=!dry&&!direct?store.BeginBatch():null;
        foreach(var a in items) {
            var parent=Path.GetDirectoryName(a.Path);
            if(a.NeedsGit&&(direct||!a.GitApproved||!ProjectGit.Inspect(parent,token,a.Path).safe))throw new IOException();
            if(!Manifest(a.Manifest.Name,a.Kind)||!Is(parent,Path.GetDirectoryName(a.Manifest.Path))||
                !Folder(Path.GetFileName(a.Path),a.Kind)||Protected(a.Path)||!FileGuard.SafeDirectory(a.Path)||
                (a.Kind=="CMake"&&(a.Proof==null||!Is(a.Proof.Path,Path.Combine(a.Path,"CMakeCache.txt")))))throw new IOException();
            using var manifest=FileGuard.OpenVerifiedRead(a.Manifest,false);
            using var proof=a.Proof==null?null:FileGuard.OpenVerifiedRead(a.Proof,false);
            if(a.Partial||rules.Matches(a.Path))throw new IOException();

            if(a.Whole){
                var expected=a.Files.Concat(a.Dirs).Append(a.Root).ToDictionary(f=>f.Path,StringComparer.Ordinal);
                void Validate(ScanEntry f){
                    if(!expected.TryGetValue(f.Path,out var old)||!f.HasIdentity||f.Id!=old.Id||f.Directory!=old.Directory||
                        !f.Directory&&(f.Length!=old.Length||f.Written!=old.Written)||
                        Is(Path.GetFileName(f.Path),".git")||rules.Matches(f.Path))throw new IOException();
                }
                var totals=new ScanTotals();
                var tree=FastScanner.Walk(a.Path,totals,token,false,false,DateTime.MaxValue,true).ToList();
                if(tree.Count+1!=expected.Count||totals.Errors+totals.Skipped!=0)throw new IOException();
                foreach(var f in tree)Validate(f);
                if(!dry){
                    if(!direct)store.QuarantineDirectory(a.Root,Validate,token);
                    else {
                        foreach(var f in a.Files){
                            token.ThrowIfCancellationRequested();
                            if(!FileGuard.TryRemoveCleanup(f))throw new IOException();
                        }
                        foreach(var d in a.Dirs.OrderByDescending(d=>d.Path.Length).Append(a.Root))
                            FileGuard.RemoveEmptyDirectorySafe(d.Path,d.Id);
                    }
                }
                bytes+=a.Recoverable;
                continue;
            }
            foreach(var f in a.Files) {
                token.ThrowIfCancellationRequested();
                try {
                    if(!Generated(Path.GetFileName(f.Path),a.Kind)||!f.Path.StartsWith(a.Path+"\\",StringComparison.OrdinalIgnoreCase)
                        ||!rules.Execute(f.Path,_=>{
                            string hash;
                            using(var read=FileGuard.OpenVerifiedRead(f,false))
                                hash=Convert.ToBase64String(SHA256.HashData(read.Stream));
                            // FileGuard compares content, identity, links and ADS on the exclusive handle.
                            if(!dry&&!direct){store.QuarantineFile(f,hash,QuarantineKind.Leftover,token);return true;}
                            return dry?FileGuard.VerifyDuplicate(f,hash,token):FileGuard.TryRemoveVerifiedDuplicate(f,hash,token);
                        },out _))skipped++;
                    else bytes+=f.Length;
                }catch(Exception ex) when(Access(ex)){skipped++;}
            }
        }
        return (bytes,skipped);
    }
}
