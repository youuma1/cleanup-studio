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
        IReadOnlyDictionary<string,(long bytes,int links,HashSet<Guid> refs,HashSet<string> paths)> physicalEntries){
        var blobs=new Dictionary<string,AiBlobNode>(physicalEntries.Count,StringComparer.Ordinal);
        foreach(var (key,entry) in physicalEntries){
            if(entry.refs.Count==0)continue;
            var modelIds=entry.refs.ToArray();
            if(modelIds.Length>1)Array.Sort(modelIds);
            string kind=modelIds.Length>1?"shared-blob":entry.links>1?"hardlink":"unique";
            blobs[key]=new AiBlobNode(key,entry.bytes,Math.Max(1,entry.links),entry.paths?.Count??1,modelIds,kind);
        }

        var itemKeys=new Dictionary<Guid,List<string>>();
        foreach(var node in blobs.Values){
            foreach(var id in node.ModelIds){
                if(!itemKeys.TryGetValue(id,out var list)){list=new List<string>(1);itemKeys[id]=list;}
                list.Add(node.Key);
            }
        }

        var models=new Dictionary<Guid,AiModelBlobSummary>(itemKeys.Count);
        foreach(var item in items){
            var keys=itemKeys.TryGetValue(item.Id,out var list)?list.ToArray():[];
            if(keys.Length>1)Array.Sort(keys,StringComparer.Ordinal);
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
