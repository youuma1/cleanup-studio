using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace CleanupStudio;

internal static class DependencyRisk {
    internal sealed record RiskBadge(
        [property: JsonPropertyName("level")] string Level,
        [property: JsonPropertyName("reason")] string Reason,
        [property: JsonPropertyName("suggestedCheck")] string SuggestedCheck);

    static readonly HashSet<string> SensitiveExact=new(StringComparer.OrdinalIgnoreCase){
        "torch","torchvision","torchaudio","numpy","scipy","protobuf","grpcio",
        "tensorflow","transformers","diffusers","accelerate","pydantic","keras","jax","jaxlib"
    };

    static readonly string[] SensitivePrefixes=["opentelemetry-","onnxruntime","nvidia-"];

    internal static bool IsSensitivePackage(string name){
        if(string.IsNullOrWhiteSpace(name))return false;
        string n=name.Trim().Replace('_','-');
        if(SensitiveExact.Contains(n))return true;
        foreach(string p in SensitivePrefixes)
            if(n.StartsWith(p,StringComparison.OrdinalIgnoreCase))return true;
        return false;
    }

    internal static RiskBadge Assess(string source,string packageName,IEnumerable<string> siblingPackages=null){
        if(string.IsNullOrWhiteSpace(packageName))return null;
        string src=(source??"").Trim().ToLowerInvariant();
        if(src is not ("pip" or "uv" or "pipx" or "conda" or "poetry"))return null;
        if(!IsSensitivePackage(packageName))return null;
        int peerCount=0;
        if(siblingPackages!=null){
            foreach(string peer in siblingPackages){
                if(string.IsNullOrWhiteSpace(peer)||peer.Equals(packageName,StringComparison.OrdinalIgnoreCase))continue;
                if(IsSensitivePackage(peer)){peerCount++;if(peerCount>=1)break;}
            }
        }
        if(peerCount==0)return null;
        string check=src=="uv"?"uv pip check":"pip check";
        return new RiskBadge(
            "caution",
            "Sensitive ML/SDK package with sibling dependencies; verify compatibility after updating.",
            check);
    }
}
