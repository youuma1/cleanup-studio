using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanupStudio;

internal static partial class AiRadar {
    sealed class ModelFile {
        internal string Path="",Relative="";
        internal long Length;
    }
    sealed class ModelIdentity {
        internal string ContentHash="",PhysicalSignature="";
        internal long Bytes;
    }

    const int SampleWindow=64*1024;

    internal static string ComputeSampleSha256(string path,CancellationToken token){
        using var verified=FileGuard.OpenRegularRead(path,false,true);
        var stream=verified.Stream;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(SampleWindow);
        try{
            long last=Math.Max(0,stream.Length-SampleWindow);
            foreach(long offset in new[]{0L,last/2,last}){
                token.ThrowIfCancellationRequested();
                stream.Position=offset;
                int count=(int)Math.Min(SampleWindow,stream.Length-offset);
                stream.ReadExactly(buffer,0,count);
                hash.AppendData(buffer,0,count);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    static string ComputeFileSha256(string path,CancellationToken token,Action<long> onBytes=null){
        const int BufferSize=1024*1024;
        using var verified=FileGuard.OpenRegularRead(path,false,true,sequentialScan:true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{
            int read;
            while(true){
                token.ThrowIfCancellationRequested();
                read=verified.Stream.Read(buffer,0,BufferSize);
                if(read<=0)break;
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
                onBytes?.Invoke(read);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }finally{ArrayPool<byte>.Shared.Return(buffer,clearArray:true);}
    }

    static string HashText(string value){
        var enc=System.Text.Encoding.UTF8;
        int maxBytes=enc.GetMaxByteCount(value.Length);
        Span<byte> digest=stackalloc byte[32];
        if(maxBytes<=256){
            Span<byte> buffer=stackalloc byte[maxBytes];
            int written=enc.GetBytes(value.AsSpan(),buffer);
            SHA256.HashData(buffer[..written],digest);
        }else{
            SHA256.HashData(enc.GetBytes(value),digest);
        }
        return Convert.ToHexStringLower(digest);
    }

    static string HashKeyAndLength(string key,long length){
        if(key.Length>120)return HashText(key+":"+length);
        Span<byte> buf=stackalloc byte[192];
        int written=System.Text.Encoding.UTF8.GetBytes(key.AsSpan(),buf);
        buf[written++]=(byte)':';
        if(!System.Buffers.Text.Utf8Formatter.TryFormat(length,buf[written..],out int lenBytes))
            return HashText(key+":"+length);
        Span<byte> digest=stackalloc byte[32];
        SHA256.HashData(buf[..(written+lenBytes)],digest);
        return Convert.ToHexStringLower(digest);
    }

    static string PhysicalFileKey(string path){
        if(FileGuard.TryGetFileIdentity(path,out var key,out _))
            return "id:"+key.Key;
        return "path:"+FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).ToUpperInvariant();
    }

    sealed record DirectoryPlan(List<ScanEntry> Files,List<ScanEntry> Directories,List<ScanEntry> Links);

    static string ComputeDirectoryDigest(IEnumerable<ScanEntry> files,IEnumerable<ScanEntry> directories,IEnumerable<ScanEntry> links,CancellationToken token){
        // A content fingerprint alone cannot detect renames, empty directories or new links.
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(IEnumerable<ScanEntry> entries,char kind){
            foreach(var entry in entries.OrderBy(e=>e.Path,StringComparer.Ordinal)){
                token.ThrowIfCancellationRequested();
                if(!entry.HasIdentity)throw new IOException("missingFileIdentity");
                string record=FormattableString.Invariant($"{kind}{entry.Path.Length}:{entry.Path}:{entry.Id.Key}:{entry.Length}:{entry.Created.Ticks}:{entry.Written.Ticks}\n");
                hash.AppendData(System.Text.Encoding.UTF8.GetBytes(record));
            }
        }
        Append(files,'F');
        Append(directories,'D');
        Append(links,'L');
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    static DirectoryPlan InspectDirectory(AiRadarItem item,CancellationToken token){
        var root=FileGuard.Capture(item.Path,true);
        if(item.Expected is not {HasIdentity:true}||item.Expected.Id!=root.Id)
            throw new IOException("changedSinceScan");
        var plan=new DirectoryPlan([],[],[]);
        if(item.Format=="hf-model"&&item.DirectOnly){
            var files=EnumerateHfRegularFiles(root.Path,token,out var dirs,out var links,out bool incomplete);
            if(files==null||incomplete)throw new IOException("changedSinceScan");
            foreach(var file in files){
                token.ThrowIfCancellationRequested();
                plan.Files.Add(FileGuard.Capture(file.Path));
            }
            foreach(var dir in dirs)plan.Directories.Add(FileGuard.Capture(dir,true));
            foreach(var link in links)plan.Links.Add(FileGuard.InspectSnapshotLink(link));
        }else{
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(root.Path,totals,token,false,false,DateTime.MinValue,true)){
                if(item.Format=="hf-model"&&entry.Name.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))
                    throw new IOException("changedSinceScan");
                (entry.Directory?plan.Directories:plan.Files).Add(entry);
            }
            if(totals.FirstError!=null||totals.RootUnavailable||totals.Errors!=0||totals.Skipped!=0||totals.CloudOnly!=0)
                throw new IOException("incompleteScan");
        }
        if(plan.Files.Sum(f=>f.Length)!=item.SizeBytes)throw new IOException("changedSinceScan");
        string digest=ComputeDirectoryDigest(plan.Files,plan.Directories,plan.Links,token);
        item.DirectoryDigest??=digest;
        if(item.DirectoryDigest!=digest)throw new IOException("changedSinceScan");
        return plan;
    }

    static List<ModelFile> ModelFiles(AiRadarItem item,CancellationToken token){
        var files=new List<ModelFile>();
        if(!item.IsDirectory&&item.Blocks is {Length:>0}) {
            if(item.Partial&&item.Platform is "Ollama" or "Docker Model Runner")return null;
            try {
                if(string.IsNullOrWhiteSpace(item.Path)||!File.Exists(item.Path))return null;
                files.Add(new ModelFile{Path=item.Path,Length=new FileInfo(item.Path).Length});
                foreach(var block in item.Blocks) {
                    if(block==null||string.IsNullOrWhiteSpace(block.Path)||!File.Exists(block.Path))return null;
                    files.Add(new ModelFile{Path=block.Path,Length=block.Length});
                }
                return files.Count==0?null:files;
            }catch{return null;}
        }
        if(item.IsDirectory) {
            try{
                var plan=InspectDirectory(item,token);
                foreach(var entry in plan.Files){
                    files.Add(new ModelFile{Path=entry.Path,Relative=Path.GetRelativePath(item.Path,entry.Path),Length=entry.Length});
                }
            }catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                return null;
            }
            return files;
        }
        try {
            if(string.IsNullOrWhiteSpace(item.Path))return null;
            var attr=File.GetAttributes(item.Path);
            if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)return null;
            var info=new FileInfo(item.Path);
            if(!info.Exists)return null;
            files.Add(new ModelFile{Path=item.Path,Length=info.Length});
            return files;
        }catch{return null;}
    }

    static ModelIdentity ModelSignature(AiRadarItem item,CancellationToken token,bool sample=false,bool useCachedSingleFile=false){
        if(item.CloudOnly)return null;
        if(useCachedSingleFile&&!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)&&
           item.Expected!=null&&!string.IsNullOrEmpty(item.PhysicalKey)&&!string.IsNullOrEmpty(item.Path)){
            string singleHash;
            try{singleHash=sample?ComputeSampleSha256(item.Path,token):ComputeFileSha256(item.Path,token);}
            catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){return null;}
            return new ModelIdentity{
                ContentHash=HashText("\n"+item.SizeBytes+"\n"+singleHash),
                PhysicalSignature=HashText(item.PhysicalKey),
                Bytes=item.SizeBytes
            };
        }
        var files=ModelFiles(item,token);
        if(files==null||files.Count==0)return null;
        var content=new List<string>();
        var physical=new List<string>();
        long bytes=0;
        foreach(var file in files) {
            token.ThrowIfCancellationRequested();
            string hash;
            try {hash=sample?ComputeSampleSha256(file.Path,token):ComputeFileSha256(file.Path,token);}
            catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){return null;}
            bytes+=file.Length;
            string relative=item.IsDirectory?file.Relative.Replace('/','\\').ToLowerInvariant():"";
            content.Add(relative+"\n"+file.Length+"\n"+hash);
            physical.Add(PhysicalFileKey(file.Path));
        }
        content.Sort(StringComparer.Ordinal);
        physical.Sort(StringComparer.Ordinal);
        return new ModelIdentity {
            ContentHash=HashText(string.Join("\n--\n",content)),
            PhysicalSignature=HashText(string.Join("\n",physical)),
            Bytes=bytes
        };
    }

    static long ComputeUniqueTotalBytes(
        List<AiRadarItem> items,
        CancellationToken token,
        out long sharedBytes,
        out Dictionary<string,PhysicalBlobEntry> physicalEntries,
        Action<AiScanProgress> onProgress=null,
        bool reverify=false){
        var physical=new Dictionary<string,long>(items.Count,StringComparer.Ordinal);
        var entries=new Dictionary<string,PhysicalBlobEntry>(items.Count,StringComparer.Ordinal);
        physicalEntries=entries;
        var shared=new HashSet<string>(StringComparer.Ordinal);
        using var identities=new FileGuard.IdentityReader();
        long lastProgressTick=0;
        void ReportInspect(int idx,string name){
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(idx==0||idx==items.Count-1||now-lastProgressTick>=120){
                lastProgressTick=now;
                onProgress(new("inspect",name??"",idx+1,0,0,idx+1,items.Count));
            }
        }
        string RecordPhysical(AiRadarItem item,string path,long length,string key,uint links){
            if(links>1){item.Linked=true;shared.Add(key);}
            if(!physical.TryAdd(key,length))shared.Add(key);
            int safeLinks=Math.Max(1,(int)Math.Min(int.MaxValue,links));
            if(!entries.TryGetValue(key,out var entry)){
                entry=new PhysicalBlobEntry{
                    Bytes=length,
                    Links=safeLinks,
                    FirstRef=item.Id,
                    Paths=links>1?new HashSet<string>(StringComparer.OrdinalIgnoreCase):null
                };
                entries[key]=entry;
            }else{
                if(safeLinks>entry.Links){
                    entry.Links=safeLinks;
                    entry.Paths??=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                entry.AddRef(item.Id);
            }
            entry.Paths?.Add(path);
            if(ProtectedPaths.IsVirtualDiskPath(path))item.Unverified=true;
            return key;
        }
        void ProcessDirectoryOrBundle(AiRadarItem item){
            if(!reverify&&item.Kind=="cache"&&item.IsDirectory){
                var cached=item.CachedFileEntries;
                item.CachedFileEntries=null;
                if(cached!=null&&cached.Count>0){
                    var cachedKeys=new List<string>(cached.Count);
                    foreach(var (cPath,cKey,cLen) in cached){
                        token.ThrowIfCancellationRequested();
                        RecordPhysical(item,cPath,cLen,cKey,1);
                        cachedKeys.Add(cKey+":"+cLen);
                    }
                    if(cachedKeys.Count>1)cachedKeys.Sort(StringComparer.Ordinal);
                    item.Fingerprint=HashText(cachedKeys.Count==1?cachedKeys[0]:string.Join("\n",cachedKeys));
                    return;
                }
                if(item.Unverified)return;
            }
            item.CachedFileEntries=null;
            var files=ModelFiles(item,token);
            if(files==null){item.Unverified=true;return;}
            var keys=new List<string>(files.Count);
            foreach(var file in files){
                token.ThrowIfCancellationRequested();
                if(!identities.TryRead(file.Path,out var id,out var links)){
                    item.Unverified=true;
                    continue;
                }
                string k=id.Key;
                RecordPhysical(item,file.Path,file.Length,k,links);
                keys.Add(k+":"+file.Length);
            }
            if(keys.Count>1)keys.Sort(StringComparer.Ordinal);
            item.Fingerprint=HashText(keys.Count==1?keys[0]:string.Join("\n",keys));
        }
        List<int> singleIndices=null;
        for(int idx=0;idx<items.Count;idx++){
            var item=items[idx];
            if(!item.CloudOnly&&!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                singleIndices??=new List<int>(items.Count);
                singleIndices.Add(idx);
            }
        }
        int singleCount=singleIndices?.Count??0;
        if(singleIndices!=null&&singleCount>=64&&DuplicateFinder.HashParallelism(items[singleIndices[0]].Path) is int probeParallelism and >1){
            var probed=new (bool Ok,FileGuard.FileKey Id,uint Links,long Length,GgufInfo Gguf)[singleCount];
            var indices=singleIndices;
            int chunk=(singleCount+probeParallelism-1)/probeParallelism;
            System.Threading.Tasks.Parallel.For(0,probeParallelism,new System.Threading.Tasks.ParallelOptions{
                CancellationToken=token,MaxDegreeOfParallelism=probeParallelism
            },worker=>{
                int start=worker*chunk;
                int end=Math.Min(singleCount,start+chunk);
                if(start>=end)return;
                using var reader=new FileGuard.IdentityReader();
                for(int k=start;k<end;k++){
                    token.ThrowIfCancellationRequested();
                    var item=items[indices[k]];
                    bool wantGguf=!reverify&&item.Kind=="model"&&item.SizeBytes>=GgufHeader.HeaderSize&&
                        (item.Format=="gguf"||item.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase));
                    FileGuard.FileKey id;uint links;long len;GgufInfo gguf=null;
                    bool ok=wantGguf
                        ?reader.TryReadWithGguf(item.Path,true,out id,out links,out len,out gguf)
                        :reader.TryRead(item.Path,out id,out links,out len);
                    probed[k]=(ok,id,links,len,gguf);
                }
            });
            int pIdx=0;
            for(int idx=0;idx<items.Count;idx++){
                token.ThrowIfCancellationRequested();
                var item=items[idx];
                ReportInspect(idx,item.Name);
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    var res=probed[pIdx++];
                    if(!res.Ok){item.Unverified=true;continue;}
                    string key=res.Id.Key;
                    item.PhysicalKey="id:"+key;
                    if(!reverify&&res.Gguf!=null)item.Gguf=res.Gguf;
                    if(!reverify&&item.Kind=="model"&&(item.Format=="gguf"||item.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)))
                        item.GgufChecked=true;
                    RecordPhysical(item,item.Path,res.Length,key,res.Links);
                    item.Fingerprint=HashKeyAndLength(key,res.Length);
                    continue;
                }
                ProcessDirectoryOrBundle(item);
            }
        }else{
            for(int idx=0;idx<items.Count;idx++){
                token.ThrowIfCancellationRequested();
                var item=items[idx];
                ReportInspect(idx,item.Name);
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    bool wantGguf=!reverify&&item.Kind=="model"&&item.SizeBytes>=GgufHeader.HeaderSize&&
                        (item.Format=="gguf"||item.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase));
                    FileGuard.FileKey singleId;uint singleLinks;long singleLength;GgufInfo gguf=null;
                    bool ok=wantGguf
                        ?identities.TryReadWithGguf(item.Path,true,out singleId,out singleLinks,out singleLength,out gguf)
                        :identities.TryRead(item.Path,out singleId,out singleLinks,out singleLength);
                    if(!ok){
                        item.Unverified=true;
                        continue;
                    }
                    string key=singleId.Key;
                    item.PhysicalKey="id:"+key;
                    if(!reverify&&gguf!=null)item.Gguf=gguf;
                    if(!reverify&&item.Kind=="model"&&(item.Format=="gguf"||item.Path.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)))
                        item.GgufChecked=true;
                    RecordPhysical(item,item.Path,singleLength,key,singleLinks);
                    item.Fingerprint=HashKeyAndLength(key,singleLength);
                    continue;
                }
                ProcessDirectoryOrBundle(item);
            }
        }
        sharedBytes=shared.Sum(key=>physical[key]);
        return physical.Values.Sum();
    }

    internal static void VerifyPlan(AiRadarItem[] chosen,IEnumerable<AiRadarItem> all,CancellationToken token,bool confirmAllCopies=false,bool direct=false){
        ValidateKeeperSelection(chosen,all,confirmAllCopies);
        var groups=chosen.Select(x=>x.DuplicateGroup).Where(g=>!string.IsNullOrEmpty(g)).ToHashSet();
        var selectedIds=chosen.Select(x=>x.Id).ToHashSet();
        foreach(var item in all.Where(x=>selectedIds.Contains(x.Id)||groups.Contains(x.DuplicateGroup))){
            token.ThrowIfCancellationRequested();
            var before=item.Fingerprint;
            bool eligible=direct?item.CanDirectDelete:item.Reviewable;
            if(!eligible||before==null)throw new InvalidOperationException();
            ComputeUniqueTotalBytes([item],token,out _,out _,reverify:true);
            eligible=direct?item.CanDirectDelete:item.Reviewable;
            if(!eligible||item.Fingerprint!=before){
                item.Unverified=true;
                throw new InvalidOperationException();
            }
            if(groups.Contains(item.DuplicateGroup)&&ModelSignature(item,token)?.ContentHash!=item.DuplicateGroup)
                throw new InvalidOperationException();
        }
    }

    sealed class DupCandidate {
        internal AiRadarItem Item;
        internal List<ModelFile> Files;
        internal List<string> FilePhysicalKeys;
        internal string WeightPhysicalSig;
        internal string FullPhysicalSig;
        internal long TotalBytes;
    }

    static DupCandidate PrepareCandidate(AiRadarItem item,CancellationToken token){
        if(item.CloudOnly)return null;
        List<ModelFile> files;
        List<string> physKeys;
        if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)&&
           item.Expected!=null&&!string.IsNullOrEmpty(item.PhysicalKey)&&!string.IsNullOrEmpty(item.Path)){
            files=[new ModelFile{Path=item.Path,Length=item.SizeBytes}];
            physKeys=[item.PhysicalKey];
        }else{
            files=ModelFiles(item,token);
            if(files==null||files.Count==0)return null;
            physKeys=new List<string>(files.Count);
            foreach(var f in files)physKeys.Add(PhysicalFileKey(f.Path));
        }
        // For Ollama models, blocks hold the actual weight blobs while files[0] is the tiny manifest.
        // Two Ollama tags pointing at the exact same physical blobs are shared-blob aliases, not independent copies.
        var weightKeys=item.Platform=="Ollama"&&!item.IsDirectory&&files.Count>1
            ?physKeys.Skip(1).OrderBy(k=>k,StringComparer.Ordinal)
            :physKeys.OrderBy(k=>k,StringComparer.Ordinal);
        var fullKeys=physKeys.OrderBy(k=>k,StringComparer.Ordinal);
        long bytes=0;
        for(int i=0;i<files.Count;i++)bytes+=files[i].Length;
        return new DupCandidate{
            Item=item,
            Files=files,
            FilePhysicalKeys=physKeys,
            WeightPhysicalSig=HashText(string.Join("\n",weightKeys)),
            FullPhysicalSig=HashText(string.Join("\n",fullKeys)),
            TotalBytes=bytes
        };
    }

    static string BuildContentHash(DupCandidate candidate,ConcurrentDictionary<string,string> hashCache){
        if(!candidate.Item.IsDirectory&&candidate.Files.Count==1){
            if(!hashCache.TryGetValue(candidate.FilePhysicalKeys[0],out string h)||h==null)return null;
            return HashText("\n"+candidate.Files[0].Length+"\n"+h);
        }
        var content=new List<string>(candidate.Files.Count);
        for(int i=0;i<candidate.Files.Count;i++){
            if(!hashCache.TryGetValue(candidate.FilePhysicalKeys[i],out string h)||h==null)return null;
            string relative=candidate.Item.IsDirectory?candidate.Files[i].Relative.Replace('/','\\').ToLowerInvariant():"";
            content.Add(relative+"\n"+candidate.Files[i].Length+"\n"+h);
        }
        content.Sort(StringComparer.Ordinal);
        return HashText(string.Join("\n--\n",content));
    }

    static void DetectDuplicates(AiRadarResult result,Dictionary<string,PhysicalBlobEntry> physicalEntries,CancellationToken token,Action<AiScanProgress> onProgress=null){
        long duplicateReclaimable=0;
        int duplicateGroups=0;
        int crossEcoGroups=0;

        var sampleGroups=new List<List<DupCandidate>>();
        var sampleCache=new ConcurrentDictionary<string,string>(StringComparer.Ordinal);
        foreach(var sizeGroup in result.Items.Where(i=>i.Kind=="model"&&!i.Linked&&!i.Unverified&&i.SizeBytes>0).GroupBy(i=>i.SizeBytes).Where(g=>g.Count()>=2)){
            token.ThrowIfCancellationRequested();
            var prepared=new List<DupCandidate>();
            foreach(var item in sizeGroup){
                token.ThrowIfCancellationRequested();
                var cand=PrepareCandidate(item,token);
                if(cand!=null)prepared.Add(cand);
            }
            if(prepared.Count<2)continue;
            // Skip groups whose models all point to the exact same physical weight files (e.g. Ollama aliases).
            if(prepared.Select(c=>c.WeightPhysicalSig).Distinct(StringComparer.Ordinal).Count()<2)continue;

            if(sizeGroup.Key>3*SampleWindow){
                var uniqueSampleFiles=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var cand in prepared){
                    for(int i=0;i<cand.Files.Count;i++){
                        string pk=cand.FilePhysicalKeys[i];
                        if(!sampleCache.ContainsKey(pk))uniqueSampleFiles.TryAdd(pk,cand.Files[i].Path);
                    }
                }
                int parallelism=DuplicateFinder.HashParallelism(prepared[0].Item.Path);
                if(parallelism>1&&uniqueSampleFiles.Count>=2){
                    System.Threading.Tasks.Parallel.ForEach(uniqueSampleFiles,new System.Threading.Tasks.ParallelOptions{
                        CancellationToken=token,MaxDegreeOfParallelism=parallelism
                    },kv=>{
                        try{sampleCache[kv.Key]=ComputeSampleSha256(kv.Value,token);}
                        catch(OperationCanceledException){throw;}
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){sampleCache[kv.Key]=null;}
                    });
                }else{
                    foreach(var kv in uniqueSampleFiles){
                        token.ThrowIfCancellationRequested();
                        try{sampleCache[kv.Key]=ComputeSampleSha256(kv.Value,token);}
                        catch(OperationCanceledException){throw;}
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){sampleCache[kv.Key]=null;}
                    }
                }
                foreach(var sampleCluster in prepared
                    .Select(c=>(Candidate:c,Hash:BuildContentHash(c,sampleCache)))
                    .Where(x=>x.Hash!=null)
                    .GroupBy(x=>x.Hash,StringComparer.Ordinal)
                    .Where(g=>g.Count()>=2)){
                    var list=sampleCluster.Select(x=>x.Candidate).ToList();
                    if(list.Select(c=>c.WeightPhysicalSig).Distinct(StringComparer.Ordinal).Count()>=2)
                        sampleGroups.Add(list);
                }
            }else{
                sampleGroups.Add(prepared);
            }
        }

        if(sampleGroups.Count==0){
            result.DuplicateBytes=0;
            result.DuplicateGroupCount=0;
            result.CrossEcosystemDuplicateGroups=0;
            return;
        }

        // Deduplicate full-file SHA-256 work by physical file key across all surviving candidate groups
        // and stream live byte progress so large models never appear frozen.
        var fullHashFiles=new List<(string Key,string Path,long Length,string Label)>();
        var scheduledKeys=new HashSet<string>(StringComparer.Ordinal);
        long totalHashBytes=0;
        foreach(var grp in sampleGroups){
            foreach(var cand in grp){
                for(int i=0;i<cand.Files.Count;i++){
                    string pk=cand.FilePhysicalKeys[i];
                    if(scheduledKeys.Add(pk)){
                        fullHashFiles.Add((pk,cand.Files[i].Path,cand.Files[i].Length,cand.Item.Name??""));
                        totalHashBytes+=cand.Files[i].Length;
                    }
                }
            }
        }

        var fullCache=new ConcurrentDictionary<string,string>(StringComparer.Ordinal);
        long hashedBytes=0;
        int hashedFiles=0;
        long lastTick=0;
        object progressGate=new();
        void ReportHash(string label,long delta,bool force=false){
            long current=delta!=0?Interlocked.Add(ref hashedBytes,delta):Volatile.Read(ref hashedBytes);
            if(onProgress==null)return;
            long now=Environment.TickCount64;
            if(!force&&now-Volatile.Read(ref lastTick)<100)return;
            lock(progressGate){
                if(!force&&now-lastTick<100)return;
                lastTick=now;
                onProgress(new("hash",label??"",Volatile.Read(ref hashedFiles),current,totalHashBytes,Volatile.Read(ref hashedFiles),fullHashFiles.Count));
            }
        }
        if(fullHashFiles.Count>0)ReportHash(fullHashFiles[0].Label,0,force:true);

        int fullParallelism=fullHashFiles.Count>=2?DuplicateFinder.HashParallelism(fullHashFiles[0].Path):1;
        void HashOne((string Key,string Path,long Length,string Label) entry){
            token.ThrowIfCancellationRequested();
            try{
                fullCache[entry.Key]=ComputeFileSha256(entry.Path,token,delta=>ReportHash(entry.Label,delta));
            }catch(OperationCanceledException){throw;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or Win32Exception){
                fullCache[entry.Key]=null;
            }
            Interlocked.Increment(ref hashedFiles);
            ReportHash(entry.Label,0,force:true);
        }
        if(fullParallelism>1&&fullHashFiles.Count>=2){
            System.Threading.Tasks.Parallel.ForEach(fullHashFiles,new System.Threading.Tasks.ParallelOptions{
                CancellationToken=token,MaxDegreeOfParallelism=fullParallelism
            },HashOne);
        }else{
            foreach(var entry in fullHashFiles)HashOne(entry);
        }

        foreach(var grp in sampleGroups){
            var entries=new List<(DupCandidate Candidate,string ContentHash)>(grp.Count);
            foreach(var cand in grp){
                string contentHash=BuildContentHash(cand,fullCache);
                if(contentHash!=null)entries.Add((cand,contentHash));
            }
            foreach(var contentGroup in entries.GroupBy(e=>e.ContentHash,StringComparer.Ordinal).Where(g=>g.Count()>=2)){
                int uniquePhysical=contentGroup.Select(e=>e.Candidate.WeightPhysicalSig).Distinct(StringComparer.Ordinal).Count();
                if(uniquePhysical<2)continue;
                var matches=contentGroup.ToArray();
                string groupId=contentGroup.Key;
                bool crossEco=matches.Select(m=>m.Candidate.Item.Platform).Distinct(StringComparer.OrdinalIgnoreCase).Count()>=2;
                foreach(var m in matches){
                    m.Candidate.Item.DuplicateGroup=groupId;
                    m.Candidate.Item.CrossEcosystemDuplicate=crossEco;
                }
                duplicateGroups++;
                if(crossEco)crossEcoGroups++;
                duplicateReclaimable+=(long)(uniquePhysical-1)*matches[0].Candidate.TotalBytes;
            }
        }
        result.DuplicateBytes=duplicateReclaimable;
        result.DuplicateGroupCount=duplicateGroups;
        result.CrossEcosystemDuplicateGroups=crossEcoGroups;
    }
}
