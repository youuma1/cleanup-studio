using System;
using System.Collections.Generic;
using System.Linq;

namespace CleanupStudio;

internal sealed record AiBlobNode(
    string Key,
    long Bytes,
    int LinkCount,
    int PathCount,
    Guid[] ModelIds,
    string RelationKind) {
    internal int ExternalLinkCount=>Math.Max(0,LinkCount-PathCount);
    internal bool IsShared=>ModelIds.Length>1||LinkCount>1;
}

internal sealed record AiModelBlobSummary(
    Guid ModelId,
    long LogicalBytes,
    long ExclusiveBytes,
    long SharedBytes,
    int SharedBlobCount,
    int ExternalHardLinkCount,
    int OtherModelRefs,
    string RelationKind,
    string[] BlobKeys);

internal sealed class PhysicalBlobEntry {
    internal long Bytes;
    internal int Links;
    internal Guid FirstRef;
    internal HashSet<Guid> ExtraRefs;
    internal HashSet<string> Paths;
    internal void AddRef(Guid id){
        if(id==FirstRef)return;
        if(ExtraRefs==null){ExtraRefs=new HashSet<Guid>(2);ExtraRefs.Add(id);}
        else ExtraRefs.Add(id);
    }
    internal Guid[] ToModelIds(){
        if(ExtraRefs==null||ExtraRefs.Count==0)return [FirstRef];
        var arr=new Guid[1+ExtraRefs.Count];
        arr[0]=FirstRef;
        ExtraRefs.CopyTo(arr,1);
        Array.Sort(arr);
        return arr;
    }
}

internal sealed record AiBlobGraphSummary(
    int TotalBlobs,
    int SharedBlobs,
    int UniqueBlobs,
    long SharedPhysicalBytes,
    long LogicalSharedBytes,
    long DedupSavedBytes);

internal sealed class AiBlobGraph {
    readonly Dictionary<string,AiBlobNode> blobs;
    readonly Dictionary<Guid,AiModelBlobSummary> models;

    internal AiBlobGraph(Dictionary<string,AiBlobNode> blobs,Dictionary<Guid,AiModelBlobSummary> models){
        this.blobs=blobs;
        this.models=models;
    }

    internal static readonly AiBlobGraph Empty=new(
        new Dictionary<string,AiBlobNode>(StringComparer.Ordinal),
        new Dictionary<Guid,AiModelBlobSummary>());

    internal IReadOnlyDictionary<string,AiBlobNode> Blobs=>blobs;
    internal IReadOnlyDictionary<Guid,AiModelBlobSummary> Models=>models;

    internal AiModelBlobSummary ForModel(Guid id)=>models.TryGetValue(id,out var s)?s:null;

    internal AiBlobNode[] SharedOrLinkedNodes()=>blobs.Values.Where(b=>b.IsShared).OrderByDescending(b=>b.Bytes).ToArray();

    internal AiBlobGraphSummary Summarize(){
        int shared=0,unique=0;
        long sharedPhys=0,logicalShared=0;
        foreach(var node in blobs.Values){
            if(node.Bytes<=0)continue;
            if(node.IsShared){
                shared++;
                sharedPhys+=node.Bytes;
                int refs=Math.Max(1,node.ModelIds.Length);
                logicalShared+=node.Bytes*refs;
            }else{
                unique++;
            }
        }
        return new(shared+unique,shared,unique,sharedPhys,logicalShared,Math.Max(0,logicalShared-sharedPhys));
    }

    /// <summary>
    /// Computes exact reclaimable bytes by physical file identity across all platforms
    /// (including cross-ecosystem hard links and shared Ollama blobs).
    /// A physical file counts once and only when every referencing model is selected
    /// and no external NTFS hard link exists outside the scanned set.
    /// </summary>
    internal long EstimateReclaimable(IEnumerable<Guid> selectedIds){
        if(selectedIds==null)return 0;
        var chosen=selectedIds as HashSet<Guid>??new HashSet<Guid>(selectedIds);
        if(chosen.Count==0)return 0;
        long total=0;
        foreach(var node in blobs.Values){
            if(node.Bytes<=0||node.ModelIds.Length==0)continue;
            if(node.ExternalLinkCount>0)continue;
            bool allSelected=true;
            for(int i=0;i<node.ModelIds.Length;i++){
                if(!chosen.Contains(node.ModelIds[i])){allSelected=false;break;}
            }
            if(allSelected)total+=node.Bytes;
        }
        return total;
    }

    internal static AiBlobGraph Build(
        IEnumerable<AiRadarItem> items,
        IReadOnlyDictionary<string,PhysicalBlobEntry> physicalEntries){
        var blobs=new Dictionary<string,AiBlobNode>(physicalEntries.Count,StringComparer.Ordinal);
        var itemKeys=new Dictionary<Guid,(string First,List<string> Extra)>(physicalEntries.Count);
        foreach(var (key,entry) in physicalEntries){
            if(entry.FirstRef==Guid.Empty)continue;
            var modelIds=entry.ToModelIds();
            string kind=modelIds.Length>1?"shared-blob":entry.Links>1?"hardlink":"unique";
            blobs[key]=new AiBlobNode(key,entry.Bytes,Math.Max(1,entry.Links),entry.Paths?.Count??1,modelIds,kind);
            foreach(var id in modelIds){
                if(!itemKeys.TryGetValue(id,out var existing)){
                    itemKeys[id]=(key,null);
                }else{
                    var extra=existing.Extra??new List<string>(2);
                    extra.Add(key);
                    itemKeys[id]=(existing.First,extra);
                }
            }
        }

        var models=new Dictionary<Guid,AiModelBlobSummary>(itemKeys.Count);
        foreach(var item in items){
            string[] keys;
            if(!itemKeys.TryGetValue(item.Id,out var entryKeys)){
                keys=[];
            }else if(entryKeys.Extra==null){
                keys=[entryKeys.First];
            }else{
                keys=new string[1+entryKeys.Extra.Count];
                keys[0]=entryKeys.First;
                entryKeys.Extra.CopyTo(keys,1);
                Array.Sort(keys,StringComparer.Ordinal);
            }
            long exclusive=0,shared=0;
            int sharedCount=0,externalLinks=0;
            HashSet<Guid> otherModels=null;
            bool hasSharedBlob=false,hasHardLink=false;

            foreach(var k in keys){
                var node=blobs[k];
                if(node.ModelIds.Length>1||node.LinkCount>1){
                    shared+=node.Bytes;
                    if(node.ModelIds.Length>1){
                        sharedCount++;
                        hasSharedBlob=true;
                        otherModels??=new();
                        foreach(var other in node.ModelIds)if(other!=item.Id)otherModels.Add(other);
                    }
                    if(node.ExternalLinkCount>0){externalLinks++;hasHardLink=true;}
                    else if(node.LinkCount>1)hasHardLink=true;
                }else{
                    exclusive+=node.Bytes;
                }
            }

            string relation=hasSharedBlob?"shared-blob":
                hasHardLink||item.Linked?"hardlink":
                !string.IsNullOrEmpty(item.DuplicateGroup)?"independent-copy":"unique";

            models[item.Id]=new AiModelBlobSummary(
                item.Id,
                item.LogicalBytes,
                exclusive,
                shared,
                sharedCount,
                externalLinks,
                otherModels?.Count??0,
                relation,
                keys);
        }
        return new AiBlobGraph(blobs,models);
    }
}
