using System;
using System.Buffers;
using System.Collections.Generic;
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

    static string ComputeFileSha256(string path,CancellationToken token){
        const int BufferSize=262144;
        using var verified=FileGuard.OpenRegularRead(path,false,true,sequentialScan:true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{
            int read;
            while((read=verified.Stream.Read(buffer,0,BufferSize))>0){
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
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
        Append(plan.Files,'F');
        Append(plan.Directories,'D');
        Append(plan.Links,'L');
        string digest=Convert.ToHexString(hash.GetHashAndReset());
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
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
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
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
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
        out Dictionary<string,PhysicalBlobEntry> physicalEntries){
        var physical=new Dictionary<string,long>(items.Count,StringComparer.Ordinal);
        var entries=new Dictionary<string,PhysicalBlobEntry>(items.Count,StringComparer.Ordinal);
        physicalEntries=entries;
        var shared=new HashSet<string>(StringComparer.Ordinal);
        using var identities=new FileGuard.IdentityReader();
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
            var probed=new (bool Ok,FileGuard.FileKey Id,uint Links,long Length)[singleCount];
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
                    bool ok=reader.TryRead(item.Path,out var id,out var links,out long len);
                    probed[k]=(ok,id,links,len);
                }
            });
            int pIdx=0;
            for(int idx=0;idx<items.Count;idx++){
                token.ThrowIfCancellationRequested();
                var item=items[idx];
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    var res=probed[pIdx++];
                    if(!res.Ok){item.Unverified=true;continue;}
                    string key=res.Id.Key;
                    item.PhysicalKey="id:"+key;
                    RecordPhysical(item,item.Path,res.Length,key,res.Links);
                    item.Fingerprint=HashKeyAndLength(key,res.Length);
                    continue;
                }
                var files=ModelFiles(item,token);
                if(files==null){item.Unverified=true;continue;}
                var keys=new List<string>(files.Count);
                foreach(var file in files){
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
        }else{
            foreach(var item in items){
                token.ThrowIfCancellationRequested();
                if(item.CloudOnly){physical.TryAdd(item.Path,item.SizeBytes);continue;}
                if(!item.IsDirectory&&(item.Blocks==null||item.Blocks.Length==0)){
                    if(!identities.TryRead(item.Path,out var singleId,out var singleLinks,out long singleLength)){
                        item.Unverified=true;
                        continue;
                    }
                    string key=singleId.Key;
                    item.PhysicalKey="id:"+key;
                    RecordPhysical(item,item.Path,singleLength,key,singleLinks);
                    item.Fingerprint=HashKeyAndLength(key,singleLength);
                    continue;
                }
                var files=ModelFiles(item,token);
                if(files==null){item.Unverified=true;continue;}
                var keys=new List<string>(files.Count);
                foreach(var file in files){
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
            ComputeUniqueTotalBytes([item],token,out _,out _);
            eligible=direct?item.CanDirectDelete:item.Reviewable;
            if(!eligible||item.Fingerprint!=before){
                item.Unverified=true;
                throw new InvalidOperationException();
            }
            if(groups.Contains(item.DuplicateGroup)&&ModelSignature(item,token)?.ContentHash!=item.DuplicateGroup)
                throw new InvalidOperationException();
        }
    }

    static void DetectDuplicates(AiRadarResult result,CancellationToken token){
        long duplicateReclaimable=0;
        int duplicateGroups=0;
        int crossEcoGroups=0;
        foreach(var sizeGroup in result.Items.Where(i=>i.Kind=="model"&&!i.Linked&&!i.Unverified&&i.SizeBytes>0).GroupBy(i=>i.SizeBytes).Where(g=>g.Count()>=2)){
            var groupList=sizeGroup.ToList();
            int parallelism=DuplicateFinder.HashParallelism(groupList[0].Path);
            // Sampling only rejects mismatches. Groups and reclaim plans require full SHA-256.
            List<AiRadarItem> candidates=groupList;
            if(sizeGroup.Key>3*SampleWindow){
                var sampled=new List<(AiRadarItem item,string hash)>(groupList.Count);
                if(parallelism>1&&groupList.Count>=2){
                    System.Threading.Tasks.Parallel.ForEach(groupList,new System.Threading.Tasks.ParallelOptions{
                        CancellationToken=token,MaxDegreeOfParallelism=parallelism
                    },item=>{
                        string h=ModelSignature(item,token,sample:true,useCachedSingleFile:true)?.ContentHash;
                        if(h!=null)lock(sampled)sampled.Add((item,h));
                    });
                }else{
                    foreach(var item in groupList){
                        token.ThrowIfCancellationRequested();
                        string h=ModelSignature(item,token,sample:true,useCachedSingleFile:true)?.ContentHash;
                        if(h!=null)sampled.Add((item,h));
                    }
                }
                candidates=sampled.GroupBy(x=>x.hash,StringComparer.Ordinal).Where(g=>g.Count()>1).SelectMany(g=>g.Select(x=>x.item)).ToList();
            }
            if(candidates.Count<2)continue;
            var entries=new List<(AiRadarItem item,ModelIdentity identity)>(candidates.Count);
            if(parallelism>1&&candidates.Count>=2){
                System.Threading.Tasks.Parallel.ForEach(candidates,new System.Threading.Tasks.ParallelOptions{
                    CancellationToken=token,MaxDegreeOfParallelism=parallelism
                },item=>{
                    var identity=ModelSignature(item,token,sample:false,useCachedSingleFile:true);
                    if(identity!=null)lock(entries)entries.Add((item,identity));
                });
            }else{
                foreach(var item in candidates){
                    token.ThrowIfCancellationRequested();
                    var identity=ModelSignature(item,token,sample:false,useCachedSingleFile:true);
                    if(identity!=null)entries.Add((item,identity));
                }
            }
            foreach(var contentGroup in entries.GroupBy(e=>e.identity.ContentHash,StringComparer.Ordinal).Where(g=>g.Count()>=2)){
                var uniquePhysical=contentGroup.Select(e=>e.identity.PhysicalSignature).Distinct(StringComparer.Ordinal).Count();
                if(uniquePhysical<2)continue;
                var matches=contentGroup.ToArray();
                string groupId=contentGroup.Key;
                bool crossEco=matches.Select(m=>m.item.Platform).Distinct(StringComparer.OrdinalIgnoreCase).Count()>=2;
                foreach(var m in matches){
                    m.item.DuplicateGroup=groupId;
                    m.item.CrossEcosystemDuplicate=crossEco;
                }
                duplicateGroups++;
                if(crossEco)crossEcoGroups++;
                duplicateReclaimable+=(long)(uniquePhysical-1)*matches[0].identity.Bytes;
            }
        }
        result.DuplicateBytes=duplicateReclaimable;
        result.DuplicateGroupCount=duplicateGroups;
        result.CrossEcosystemDuplicateGroups=crossEcoGroups;
    }
}
