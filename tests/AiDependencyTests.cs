using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using CleanupStudio;

internal static class AiDependencyTests {
    internal static void Run(string sandbox,Action<bool,string> check){
        {
            var dir=Directory.CreateDirectory(Path.Combine(sandbox,"plan-copies")).FullName;
            foreach(string name in new[]{"one.gguf","two.gguf"})File.WriteAllBytes(Path.Combine(dir,name),[1,2,3]);
            var copies=AiRadar.Scan(new AiRadarOptions{
                CustomFolders=[dir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1
            },default).Items;
            check(copies.Count==2&&copies.All(i=>i.Reviewable&&i.DuplicateGroup!=null),"AI independent review candidates");
            AiRadar.VerifyPlan([copies[0]],copies,default);
            File.WriteAllBytes(Path.Combine(dir,copies[1].Name),[3,2,1]);
            bool refused=false;
            try{AiRadar.VerifyPlan([copies[0]],copies,default);}
            catch(InvalidOperationException){refused=true;}
            check(refused&&Directory.GetFiles(dir).Length==2,"Stale AI keeper rejected before quarantine");
        }
        string parent=Directory.CreateDirectory(Path.Combine(sandbox,"custom-models")).FullName;
        string child=Directory.CreateDirectory(Path.Combine(parent,"nested")).FullName;
        File.WriteAllBytes(Path.Combine(child,"model.gguf"),[1,2,3]);
        var roots=AiRadar.Scan(new AiRadarOptions{
            CustomFolders=[child,parent,Path.Combine(sandbox,"missing-root")],IncludeDefaultCaches=false,
            ActiveProcessProvider=()=>[],MinModelBytes=1
        },CancellationToken.None);
        check(roots.Items.Count==1&&roots.Locations.Any(r=>r.Index==0&&r.Status=="Covered by another folder")&&
            roots.Locations.Any(r=>r.Index==1&&r.Status=="Active")&&roots.Locations.Any(r=>r.Index==2&&r.Status=="Path not found"),
            "Custom AI roots deduplicated with stable removal indices and missing path diagnosis");

        foreach(string scenario in new[]{"excluded","incomplete","late-reference","undo"}){
            string profile=Directory.CreateDirectory(Path.Combine(sandbox,"ai-"+scenario)).FullName;
            string local=Directory.CreateDirectory(Path.Combine(profile,"local")).FullName;
            FileGuard.CreateSettingsDirectory(Path.Combine(local,"CleanupStudio"));
            string models=Path.Combine(profile,".ollama","models");
            string blobs=Directory.CreateDirectory(Path.Combine(models,"blobs")).FullName;
            string manifests=Directory.CreateDirectory(Path.Combine(models,"manifests","registry.ollama.ai","library","tiny")).FullName;
            string a=Path.Combine(manifests,"a"),b=Path.Combine(manifests,"b"),other=Path.Combine(manifests,"other");
            byte[] weight="shared weights"u8.ToArray();
            string hex=Convert.ToHexString(SHA256.HashData(weight)).ToLowerInvariant();
            string blob=Path.Combine(blobs,"sha256-"+hex);
            File.WriteAllBytes(blob,weight);
            string manifest=JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+hex}}});
            File.WriteAllText(a,manifest);
            File.WriteAllText(b,manifest);
            var rules=new Exclusions(local,profile);
            if(scenario=="excluded")rules.Save([b]);
            var vault=new QuarantineStore(Path.Combine(local,"Vault"));
            var items=AiRadar.Scan(new AiRadarOptions{
                UserProfile=profile,LocalAppData=local,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
            },CancellationToken.None).Items.Where(i=>i.Platform=="Ollama").OrderBy(i=>i.Path).ToArray();
            check(items.Length==2&&items.All(i=>i.SharedBlobCount==1&&!i.Reviewable),"Ollama shared fixture "+scenario);

            // The inventory became incomplete after preview. A valid config alone
            // must not let a malformed layer list pass as a complete dependency set.
            if(scenario=="incomplete")File.WriteAllText(other,JsonSerializer.Serialize(new{
                config=new{digest="sha256:"+new string('f',64)},layers=new[]{new{digest="truncated"}}
            }));
            try{
                AiRadar.QuarantineSelected(items,rules,vault,CancellationToken.None,()=>[],(_,_,_,_,_)=>{
                    if(scenario=="late-reference"&&!File.Exists(other))File.WriteAllText(other,manifest);
                });
            }catch(IOException) when(scenario is "incomplete" or "late-reference"){
                // Refusing the operation is also safe. Verify the files below.
            }
            if(scenario=="undo"){
                check(!File.Exists(a)&&!File.Exists(b)&&!File.Exists(blob),"Ollama moves both manifests and shared weight");
                var reopened=new QuarantineStore(Path.Combine(local,"Vault"));
                var first=reopened.ListEntries().Single(e=>e.OriginalPath.Equals(a,StringComparison.OrdinalIgnoreCase));
                reopened.RestoreEntry(first.Id,CancellationToken.None);
                check(File.Exists(a)&&File.Exists(b)&&File.Exists(blob)&&File.ReadAllText(a)==manifest&&
                    File.ReadAllText(b)==manifest&&File.ReadAllBytes(blob).SequenceEqual(weight)&&reopened.ListEntries().Length==0,
                    "One Undo after restart restores both manifests and their shared weight");
            }else{
                if(scenario=="excluded")check(!File.Exists(a)&&File.Exists(b),"Ollama skips excluded selected manifest only");
                else check(File.Exists(other),"Ollama preserves unselected manifest "+scenario);
                check(File.Exists(blob)&&File.ReadAllBytes(blob).SequenceEqual(weight),"Ollama protects shared weight "+scenario);
            }
        }

        // Shared-blob dependency graph & exact reclaim estimator tests
        {
            // Case 1: Mixed Ollama model — model A has (shared + uniqueA), model B has (shared)
            string profile=Directory.CreateDirectory(Path.Combine(sandbox,"ai-graph-mixed")).FullName;
            string local=Directory.CreateDirectory(Path.Combine(profile,"local")).FullName;
            string models=Path.Combine(profile,".ollama","models");
            string blobs=Directory.CreateDirectory(Path.Combine(models,"blobs")).FullName;
            string manifests=Directory.CreateDirectory(Path.Combine(models,"manifests","registry.ollama.ai","library","grp")).FullName;
            byte[] sharedData="shared-layer-bytes-0123456789"u8.ToArray();
            byte[] uniqueData="unique-layer-a-bytes-abcdefghijklmno"u8.ToArray();
            string sharedHex=Convert.ToHexString(SHA256.HashData(sharedData)).ToLowerInvariant();
            string uniqueHex=Convert.ToHexString(SHA256.HashData(uniqueData)).ToLowerInvariant();
            File.WriteAllBytes(Path.Combine(blobs,"sha256-"+sharedHex),sharedData);
            File.WriteAllBytes(Path.Combine(blobs,"sha256-"+uniqueHex),uniqueData);
            string manifestA=JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+sharedHex},new{digest="sha256:"+uniqueHex}}});
            string manifestB=JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+sharedHex}}});
            string pathA=Path.Combine(manifests,"a"),pathB=Path.Combine(manifests,"b");
            File.WriteAllText(pathA,manifestA);
            File.WriteAllText(pathB,manifestB);
            long lenA=new FileInfo(pathA).Length,lenB=new FileInfo(pathB).Length;

            var res=AiRadar.Scan(new AiRadarOptions{
                UserProfile=profile,LocalAppData=local,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
            },CancellationToken.None);
            var itemA=res.Items.Single(i=>i.Path.Equals(pathA,StringComparison.OrdinalIgnoreCase));
            var itemB=res.Items.Single(i=>i.Path.Equals(pathB,StringComparison.OrdinalIgnoreCase));
            check(itemA.OtherModelRefs==1&&itemB.OtherModelRefs==1,"Graph tracks OtherModelRefs for shared blobs");
            check(itemA.RelationKind=="shared-blob"&&itemB.RelationKind=="shared-blob","Graph classifies shared-blob relation");
            long reclaimOnlyA=res.BlobGraph.EstimateReclaimable([itemA.Id]);
            long reclaimOnlyB=res.BlobGraph.EstimateReclaimable([itemB.Id]);
            long reclaimBoth=res.BlobGraph.EstimateReclaimable([itemA.Id,itemB.Id]);
            check(reclaimOnlyA==uniqueData.Length+lenA,"Mixed model A alone reclaims only unique blob + manifest A");
            check(reclaimOnlyB==lenB,"Shared-only model B alone reclaims only manifest B (0 shared bytes)");
            check(reclaimBoth==sharedData.Length+uniqueData.Length+lenA+lenB,"Selecting both reclaims shared + unique + both manifests without double-counting");

            // Case 2: Cross-ecosystem hardlink pair (Ollama/custom GGUF linked to LM Studio folder)
            string hlRoot=Directory.CreateDirectory(Path.Combine(sandbox,"ai-graph-hardlink")).FullName;
            string lmDir=Directory.CreateDirectory(Path.Combine(hlRoot,".lmstudio","models")).FullName;
            string customDir=Directory.CreateDirectory(Path.Combine(hlRoot,"extra")).FullName;
            string srcModel=Path.Combine(lmDir,"linked.gguf");
            string linkModel=Path.Combine(customDir,"linked-copy.gguf");
            byte[] hlBytes=new byte[128];
            for(int i=0;i<hlBytes.Length;i++)hlBytes[i]=(byte)(i+1);
            File.WriteAllBytes(srcModel,hlBytes);
            bool hlCreated=HardLinkTestHelper.TryCreate(linkModel,srcModel);
            if(hlCreated){
                var hlRes=AiRadar.Scan(new AiRadarOptions{
                    UserProfile=hlRoot,LocalAppData=Path.Combine(hlRoot,"local"),CustomFolders=[customDir],
                    IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1
                },CancellationToken.None);
                var lmItem=hlRes.Items.Single(i=>i.Path.Equals(srcModel,StringComparison.OrdinalIgnoreCase));
                var exItem=hlRes.Items.Single(i=>i.Path.Equals(linkModel,StringComparison.OrdinalIgnoreCase));
                check(hlRes.BlobGraph.EstimateReclaimable([lmItem.Id])==0,"Hardlink pair alone estimates 0 B reclaimable");
                check(hlRes.BlobGraph.EstimateReclaimable([lmItem.Id,exItem.Id])==hlBytes.Length,"Hardlink pair together estimates exact physical size once");
                check(lmItem.OtherModelRefs==1&&exItem.OtherModelRefs==1,"Cross-ecosystem hardlink reports OtherModelRefs=1");
            }

            // Case 3: Deleted/corrupted manifest does not break scan or overestimate
            string badManifest=Path.Combine(manifests,"broken");
            File.WriteAllText(badManifest,"{invalid json");
            var resBroken=AiRadar.Scan(new AiRadarOptions{
                UserProfile=profile,LocalAppData=local,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
            },CancellationToken.None);
            check(resBroken.Items.Count==2&&resBroken.Skipped>=1,"Corrupted manifest skipped without crashing graph build");
            File.Delete(badManifest);

            // Case 4: Independent copies with identical SHA-256
            string dupDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-graph-indep")).FullName;
            byte[] dupPayload="independent-copy-bytes-1234567890"u8.ToArray();
            string d1=Path.Combine(dupDir,"m1.gguf"),d2=Path.Combine(dupDir,"m2.gguf");
            File.WriteAllBytes(d1,dupPayload);
            File.WriteAllBytes(d2,dupPayload);
            var dupRes=AiRadar.Scan(new AiRadarOptions{
                CustomFolders=[dupDir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1
            },CancellationToken.None);
            var m1=dupRes.Items.Single(i=>i.Path.Equals(d1,StringComparison.OrdinalIgnoreCase));
            var m2=dupRes.Items.Single(i=>i.Path.Equals(d2,StringComparison.OrdinalIgnoreCase));
            check(m1.RelationKind=="independent-copy"&&m2.RelationKind=="independent-copy","Independent SHA-256 copies classified correctly");
            check(m1.OtherModelRefs==0&&m2.OtherModelRefs==0,"Independent copies share 0 physical blobs");
            check(dupRes.BlobGraph.EstimateReclaimable([m1.Id])==dupPayload.Length,"Independent copy alone reclaims its full size");
            check(dupRes.BlobGraph.EstimateReclaimable([m1.Id,m2.Id])==dupPayload.Length*2,"Both independent copies reclaim 2x size");

            // Case 5: File modified between scan and QuarantineSelected/VerifyPlan is rejected fail-closed
            File.WriteAllBytes(d1,dupPayload.Concat("!"u8.ToArray()).ToArray());
            bool stalePlanRefused=false;
            try{AiRadar.VerifyPlan([m1],dupRes.Items,CancellationToken.None);}
            catch(InvalidOperationException){stalePlanRefused=true;}
            bool staleQuarantineRefused=false;
            var staleRules=new Exclusions(local,profile);
            var staleVault=new QuarantineStore(Path.Combine(local,"StaleVault"));
            try{AiRadar.QuarantineSelected([m1],staleRules,staleVault,CancellationToken.None,()=>[]);}
            catch(IOException){staleQuarantineRefused=true;}
            catch(InvalidOperationException){staleQuarantineRefused=true;}
            check(stalePlanRefused&&staleQuarantineRefused&&File.Exists(d1),"Modified model between scan and plan/quarantine is rejected fail-closed");
        }
    }
}

internal static class HardLinkTestHelper {
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLinkW(string lpFileName,string lpExistingFileName,IntPtr lpSecurityAttributes);
    internal static bool TryCreate(string link,string existing)=>CreateHardLinkW(link,existing,IntPtr.Zero);
}
