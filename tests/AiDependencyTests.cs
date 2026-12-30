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
        {
            var dir=Directory.CreateDirectory(Path.Combine(sandbox,"torch")).FullName;
            foreach(string suffix in new[]{"-00001-of-00002.bin","-00002-of-00002.bin",".bin.index.json"})
                File.WriteAllText(Path.Combine(dir,"pytorch_model"+suffix),"test");
            var model=AiRadar.Scan(new AiRadarOptions{CustomFolders=[dir],IncludeDefaultCaches=false,
                ActiveProcessProvider=()=>[],MinModelBytes=1},default).Items.Single();
            check(model.Blocks.Length==2&&model.SizeBytes==12&&model.Reviewable,"PyTorch index and shards form one unit");
            check(AiRadar.IsPlatformBusy("ComfyUI",["pythonw.exe"])&&AiRadar.IsPlatformBusy("vLLM",["python"])&&
                AiRadar.IsPlatformBusy("HuggingFace",["python.exe"])&&!AiRadar.IsPlatformBusy("Ollama",["python"]),"Python runtime guard");
            check(AiRadar.IsPlatformBusy("ComfyUI",["python3.12.exe"])&&AiRadar.IsPlatformBusy("vLLM",["python3"])&&
                !AiRadar.IsPlatformBusy("PyTorch",["python-helper","ipython","python3.1a"]),"versioned Python names and lookalikes");
            AiRadarItem a=new(),b=new(),c=new();
            PhysicalBlobEntry Entry(long bytes,int links,Guid first,Guid second,params string[] paths){
                var e=new PhysicalBlobEntry{Bytes=bytes,Links=links,FirstRef=first,Paths=new(paths,StringComparer.OrdinalIgnoreCase)};
                e.AddRef(second);
                return e;
            }
            var cycle=AiBlobGraph.Build([a,b,c],new System.Collections.Generic.Dictionary<string,PhysicalBlobEntry>{
                ["ab"]=Entry(10,2,a.Id,b.Id,"a","b"),
                ["bc"]=Entry(20,2,b.Id,c.Id,"b","c"),
                ["ca"]=Entry(40,3,c.Id,a.Id,"c","a")
            });
            check(cycle.EstimateReclaimable([a.Id,b.Id,c.Id])==30&&cycle.EstimateReclaimable([a.Id,c.Id])==0&&
                cycle.EstimateReclaimable([a.Id,b.Id])==10,"cyclic model references exclude external hardlinks");
            var node=new AiBlobNode("id",10,2,1,[Guid.NewGuid(),Guid.NewGuid()],"shared-blob");
            check(node.ExternalLinkCount==1,"Two models referencing one path cannot mask external links");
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

            var rules=new Exclusions(local,profile);
            if(scenario=="excluded")rules.Save([b]);
            var vault=new QuarantineStore(Path.Combine(local,"Vault"));
            var items=AiRadar.Scan(new AiRadarOptions{
                UserProfile=profile,LocalAppData=local,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
            },CancellationToken.None).Items.Where(i=>i.Platform=="Ollama").OrderBy(i=>i.Path).ToArray();
            check(items.Length==1&&items.Single().Reviewable,"Ollama unique fixture "+scenario);
            if(scenario=="excluded")File.WriteAllText(b,manifest);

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
                check(!File.Exists(a)&&!File.Exists(blob),"Ollama moves manifest and weight");
                var reopened=new QuarantineStore(Path.Combine(local,"Vault"));
                var first=reopened.ListEntries().Single(e=>e.OriginalPath.Equals(a,StringComparison.OrdinalIgnoreCase));
                reopened.RestoreEntry(first.Id,CancellationToken.None);
                check(File.Exists(a)&&File.Exists(blob)&&File.ReadAllText(a)==manifest&&
                    File.ReadAllBytes(blob).SequenceEqual(weight)&&reopened.ListEntries().Length==0,
                    "One Undo after restart restores manifest and its weight");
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
                check(lmItem.Reviewable&&lmItem.CanDirectDelete&&exItem.Reviewable,"Hardlinked models stay deletable without breaking their aliases");
                var hlRules=new Exclusions(Directory.CreateDirectory(Path.Combine(sandbox,"hl-rules")).FullName,hlRoot);
                var hlOut=AiRadar.DeleteSelected([lmItem],hlRules,CancellationToken.None,()=>[]);
                check(hlOut.QuarantinedCount==1&&!File.Exists(srcModel)&&File.Exists(linkModel)&&
                    File.ReadAllBytes(linkModel).SequenceEqual(hlBytes),
                    "Deleting one hardlink preserves the sibling model and its data");
            }else Console.WriteLine("SKIP hardlink pair unavailable on test volume");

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

            // Case 6: AI Radar 3.0 — 2026 runtimes, configs/pointers, shards + mmproj + ONNX.data + LiteRT-LM + Docker OCI
            TestAiRadar2026Ecosystem(sandbox,check);
        }
    }

    static void TestAiRadar2026Ecosystem(string sandbox,Action<bool,string> check){
        string prof=Directory.CreateDirectory(Path.Combine(sandbox,"ai2026-prof")).FullName;
        string local=Directory.CreateDirectory(Path.Combine(sandbox,"ai2026-local")).FullName;
        string appData=Directory.CreateDirectory(Path.Combine(sandbox,"ai2026-roaming")).FullName;

        // 1. LM Studio 0.4 .lmstudio-home-pointer -> relocated home -> settings.json downloadsFolder -> Gemma 4 12B (3 shards + mmproj) + .litertlm
        string lmHome=Directory.CreateDirectory(Path.Combine(sandbox,"lm-relocated")).FullName;
        string lmCustomModels=Directory.CreateDirectory(Path.Combine(sandbox,"lm-custom-models")).FullName;
        File.WriteAllText(Path.Combine(prof,".lmstudio-home-pointer"),lmHome+"\n");
        File.WriteAllText(Path.Combine(lmHome,"settings.json"),JsonSerializer.Serialize(new{downloadsFolder=lmCustomModels}));
        string gemmaDir=Directory.CreateDirectory(Path.Combine(lmCustomModels,"google","gemma-4-12b")).FullName;
        string sh1=Path.Combine(gemmaDir,"gemma-4-12b-Q4_K_M-00001-of-00003.gguf");
        string sh2=Path.Combine(gemmaDir,"gemma-4-12b-Q4_K_M-00002-of-00003.gguf");
        string sh3=Path.Combine(gemmaDir,"gemma-4-12b-Q4_K_M-00003-of-00003.gguf");
        string mmproj=Path.Combine(gemmaDir,"mmproj-gemma-4-12b-BF16.gguf");
        File.WriteAllBytes(sh1,new byte[2000]); File.WriteAllBytes(sh2,new byte[2100]); File.WriteAllBytes(sh3,new byte[2200]);
        File.WriteAllBytes(mmproj,new byte[800]); // smaller than MinModelBytes=1000, still bundled!
        string litertDir=Directory.CreateDirectory(Path.Combine(lmCustomModels,"google","gemma-4-e4b")).FullName;
        string litertPath=Path.Combine(litertDir,"gemma-4-e4b.litertlm");
        File.WriteAllBytes(litertPath,"LITERTLM"u8.ToArray().Concat(new byte[1500]).ToArray());

        // 2. Shared mmproj (2 GGUFs -> protected component) vs orphaned mmproj (0 GGUFs -> deletable component)
        string sharedMmDir=Directory.CreateDirectory(Path.Combine(lmCustomModels,"shared-mm")).FullName;
        File.WriteAllBytes(Path.Combine(sharedMmDir,"model-q4.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(sharedMmDir,"model-q8.gguf"),new byte[1600]);
        string sharedProj=Path.Combine(sharedMmDir,"mmproj-shared.gguf");
        File.WriteAllBytes(sharedProj,new byte[1400]);
        string orphanMmDir=Directory.CreateDirectory(Path.Combine(lmCustomModels,"orphan-mm")).FullName;
        string orphanProj=Path.Combine(orphanMmDir,"mmproj-orphan.gguf");
        File.WriteAllBytes(orphanProj,new byte[1400]);

        // 3. Microsoft Foundry Local (tiny model.onnx + large model.onnx.data)
        string foundryDir=Directory.CreateDirectory(Path.Combine(prof,".foundry","cache","models","phi-4-mini")).FullName;
        string onnxGraph=Path.Combine(foundryDir,"model.onnx");
        string onnxData=Path.Combine(foundryDir,"model.onnx.data");
        File.WriteAllBytes(onnxGraph,new byte[200]);
        File.WriteAllBytes(onnxData,new byte[5000]);
        string unrelated=Path.Combine(foundryDir,"other.onnx.data");
        File.WriteAllBytes(unrelated,new byte[5500]);

        // 4. Sharded Safetensors + index.json in ModelScope
        string msDir=Directory.CreateDirectory(Path.Combine(prof,".cache","modelscope","hub","qwen3")).FullName;
        string st1=Path.Combine(msDir,"model-00001-of-00002.safetensors");
        string st2=Path.Combine(msDir,"model-00002-of-00002.safetensors");
        string stIdx=Path.Combine(msDir,"model.safetensors.index.json");
        File.WriteAllBytes(st1,new byte[1800]); File.WriteAllBytes(st2,new byte[1900]);
        File.WriteAllText(stIdx,"{\"weight_map\":{}}");

        // 5. llama.cpp cache (extensionless GGUF with GGUF magic header)
        string llamaDir=Directory.CreateDirectory(Path.Combine(local,"llama.cpp")).FullName;
        string magicGguf=Path.Combine(llamaDir,"cached-gguf-blob");
        File.WriteAllBytes(magicGguf,"GGUF"u8.ToArray().Concat(new byte[1800]).ToArray());

        // 6. Lemonade config.json extra_models_dir, Unsloth, Atomic Chat, AnythingLLM, Open WebUI, GPT4All, Msty, LocalAI, Stability Matrix, InvokeAI, SwarmUI, Whisper
        string lemonExtra=Directory.CreateDirectory(Path.Combine(sandbox,"lemon-models")).FullName;
        Directory.CreateDirectory(Path.Combine(prof,".config","lemonade"));
        File.WriteAllText(Path.Combine(prof,".config","lemonade","config.json"),JsonSerializer.Serialize(new{extra_models_dir=lemonExtra}));
        File.WriteAllBytes(Path.Combine(lemonExtra,"lemon.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(prof,".unsloth","models")).FullName,"unsloth.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(appData,"Atomic Chat","data","llamacpp-upstream","models")).FullName,"atomic.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(appData,"anythingllm-desktop","storage","models")).FullName,"anything.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(local,"nomic.ai","GPT4All")).FullName,"gpt4all.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(appData,"Open WebUI","models")).FullName,"openwebui.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(appData,"Msty","models")).FullName,"msty.gguf"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(local,"LocalAI","models")).FullName,"localai.gguf"),new byte[1500]);

        string smLib=Directory.CreateDirectory(Path.Combine(sandbox,"sm-lib")).FullName;
        string smModels=Directory.CreateDirectory(Path.Combine(smLib,"Models")).FullName;
        Directory.CreateDirectory(Path.Combine(appData,"StabilityMatrix"));
        File.WriteAllText(Path.Combine(appData,"StabilityMatrix","settings.json"),JsonSerializer.Serialize(new{LibraryDir=smLib}));
        File.WriteAllBytes(Path.Combine(smModels,"flux.safetensors"),new byte[1500]);

        string invokeCustom=Directory.CreateDirectory(Path.Combine(sandbox,"invoke-models")).FullName;
        Directory.CreateDirectory(Path.Combine(prof,"invokeai"));
        File.WriteAllText(Path.Combine(prof,"invokeai","invokeai.yaml"),$"models_dir: \"{invokeCustom}\"\n");
        File.WriteAllBytes(Path.Combine(invokeCustom,"sdxl.safetensors"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(prof,"SwarmUI","Models")).FullName,"swarm.safetensors"),new byte[1500]);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(prof,".cache","whisper")).FullName,"large-v3.pt"),new byte[1500]);

        // 7. Docker Model Runner OCI store (.docker/models/manifests + blobs/sha256)
        string dmrBlobs=Directory.CreateDirectory(Path.Combine(prof,".docker","models","blobs","sha256")).FullName;
        string dmrManifests=Directory.CreateDirectory(Path.Combine(prof,".docker","models","manifests","ai","gemma4")).FullName;
        byte[] dmrLayer="GGUF"u8.ToArray().Concat(new byte[2400]).ToArray();
        string dmrHex=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(dmrLayer));
        File.WriteAllBytes(Path.Combine(dmrBlobs,dmrHex),dmrLayer);
        File.WriteAllText(Path.Combine(dmrManifests,"latest"),JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+dmrHex}}}));

        var opts=new AiRadarOptions{
            UserProfile=prof,LocalAppData=local,AppData=appData,
            MinModelBytes=1000,IncludeDefaultCaches=false,ActiveProcessProvider=()=>[]
        };
        var scan=AiRadar.Scan(opts,CancellationToken.None);

        check(scan.Locations.Any(l=>l.Platform=="LM Studio"&&l.Source=="Config"&&l.Status=="Active")&&
              scan.Locations.Any(l=>l.Platform=="Stability Matrix"&&l.Source=="Config"&&l.Status=="Active")&&
              scan.Locations.Any(l=>l.Platform=="InvokeAI"&&l.Source=="Config"&&l.Status=="Active"),
            "Config-discovered AI locations use localized Config source key");
        var gemma=scan.Items.SingleOrDefault(x=>x.Platform=="LM Studio"&&x.Name.Contains("gemma-4-12b-Q4_K_M.gguf",StringComparison.OrdinalIgnoreCase));
        check(gemma!=null&&gemma.Blocks.Length==3&&gemma.SizeBytes==7100&&gemma.Name.Contains("3 shards")&&gemma.Name.Contains("mmproj")&&gemma.Reviewable,
            "LM Studio pointer+settings discovers sharded Gemma 4 12B + exclusive mmproj as one reviewable bundle");
        check(scan.Items.Any(x=>x.Platform=="LM Studio"&&x.Format=="litertlm"&&x.Path.Equals(litertPath,StringComparison.OrdinalIgnoreCase)),
            "LiteRT-LM (.litertlm) Gemma 4 format discovered");
        var sharedComp=scan.Items.SingleOrDefault(x=>x.Path.Equals(sharedProj,StringComparison.OrdinalIgnoreCase));
        var orphanComp=scan.Items.SingleOrDefault(x=>x.Path.Equals(orphanProj,StringComparison.OrdinalIgnoreCase));
        check(sharedComp is {Kind:"component",InventoryOnly:false,Reviewable:true}&&orphanComp is {Kind:"component",InventoryOnly:false,Reviewable:true},
            "Shared and orphaned mmproj components are both reviewable and deletable");

        check(!scan.Items.Any(x=>x.Blocks?.Any(b=>b.Path==unrelated)==true),"ONNX never attaches another graph’s data to the sole visible graph");
        var foundry=scan.Items.SingleOrDefault(x=>x.Platform=="Foundry Local"&&x.Format=="onnx");
        check(foundry!=null&&foundry.Blocks.Length==1&&foundry.SizeBytes==5200&&foundry.Reviewable,
            "Foundry Local bundles tiny .onnx graph with external .onnx.data weights");

        var msModel=scan.Items.SingleOrDefault(x=>x.Platform=="ModelScope"&&x.Format=="safetensors");
        check(msModel!=null&&msModel.Blocks.Length==2&&msModel.Name.Contains("2 shards")&&msModel.Reviewable,
            "ModelScope bundles sharded safetensors + index.json");

        check(scan.Items.Any(x=>x.Platform=="llama.cpp"&&x.Format=="gguf"&&x.Path.Equals(magicGguf,StringComparison.OrdinalIgnoreCase)),
            "llama.cpp detects extensionless GGUF by magic header");

        foreach(string plat in new[]{"Lemonade","Unsloth","Atomic Chat","AnythingLLM","GPT4All","Open WebUI","Msty","LocalAI","Stability Matrix","InvokeAI","SwarmUI","Whisper / Audio"}){
            check(scan.Items.Any(x=>x.Platform==plat),"AI Radar 3.0 discovers "+plat);
        }
        var dmr=scan.Items.SingleOrDefault(x=>x.Platform=="Docker Model Runner");
        check(dmr!=null&&dmr.InventoryOnly&&!dmr.Reviewable&&dmr.BlockReason=="docker"&&dmr.SizeBytes>2400,
            "Docker Model Runner OCI model stays protected with a concrete docker reason");

        // Busy process guards for llmster and foundry
        var busyScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=prof,LocalAppData=local,AppData=appData,
            MinModelBytes=1000,IncludeDefaultCaches=false,ActiveProcessProvider=()=>["llmster","foundry"]
        },CancellationToken.None);
        check(busyScan.Items.Where(x=>x.Platform is "LM Studio" or "Foundry Local").All(x=>x.Busy),
            "llmster and foundry processes block LM Studio and Foundry Local quarantine");

        // Atomic grouped quarantine + restore of sharded Gemma 4 12B (+ mmproj) and Foundry ONNX (+ .onnx.data)
        var rules=new Exclusions(local,prof);
        var vault=new QuarantineStore(Path.Combine(local,"Ai2026Vault"));
        AiRadar.VerifyPlan([gemma,foundry],scan.Items,CancellationToken.None);
        var outcome=AiRadar.QuarantineSelected([gemma,foundry],rules,vault,CancellationToken.None,()=>[]);
        check(outcome.QuarantinedCount==6&&!File.Exists(sh1)&&!File.Exists(sh2)&&!File.Exists(sh3)&&!File.Exists(mmproj)&&
              !File.Exists(onnxGraph)&&!File.Exists(onnxData),
            "Grouped quarantine atomically moves all 3 GGUF shards + mmproj and ONNX + .onnx.data");
        var groups=vault.ListEntries(true).GroupBy(QuarantineStore.GroupKey).ToArray();
        check(groups.Length==2&&groups.Any(g=>g.Count()==4)&&groups.Any(g=>g.Count()==2),
            "Quarantine stores each multi-file model as one atomic group");
        var gemmaEntry=groups.Single(g=>g.Count()==4).First();
        vault.RestoreEntry(gemmaEntry.Id,CancellationToken.None);
        check(File.Exists(sh1)&&File.Exists(sh2)&&File.Exists(sh3)&&File.Exists(mmproj),
            "Single RestoreEntry restores all 3 GGUF shards + mmproj together");

        // 8. AI Radar 3.1: Freshness guard for Ollama *-partial, *.gguf.part, hf-incomplete, and HuggingFace Xet cache
        string olRoot=Directory.CreateDirectory(Path.Combine(prof,".ollama","models")).FullName;
        string olManDir=Directory.CreateDirectory(Path.Combine(olRoot,"manifests","registry.ollama.ai","library","demo")).FullName;
        string olBlobDir=Directory.CreateDirectory(Path.Combine(olRoot,"blobs")).FullName;
        string validHex=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("ok"u8.ToArray()));
        string validBlob=Path.Combine(olBlobDir,"sha256-"+validHex);
        File.WriteAllBytes(validBlob,new byte[1200]);
        File.WriteAllText(Path.Combine(olManDir,"latest"),JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+validHex}}}));
        string partialBlob=Path.Combine(olBlobDir,"sha256-"+validHex+"-partial");
        File.WriteAllBytes(partialBlob,new byte[2500]);
        string ggufPart=Path.Combine(lmCustomModels,"interrupted.gguf.part");
        File.WriteAllBytes(ggufPart,new byte[1600]);
        string xetDir=Directory.CreateDirectory(Path.Combine(prof,".cache","huggingface","xet","chunks")).FullName;
        string xetFile=Path.Combine(xetDir,"chunk.xet");
        File.WriteAllBytes(xetFile,new byte[3200]);

        // 8a. Fresh (just written) partials and Xet cache must be marked Busy (not reviewable) and rejected by quarantine
        var freshScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=prof,LocalAppData=local,AppData=appData,
            MinModelBytes=1000,IncludeDefaultCaches=true,ActiveProcessProvider=()=>[]
        },CancellationToken.None);
        var freshOl=freshScan.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Format=="ollama-partial");
        var freshPart=freshScan.Items.SingleOrDefault(x=>x.Format=="partial-download"&&x.Path.Equals(ggufPart,StringComparison.OrdinalIgnoreCase));
        var freshXet=freshScan.Items.SingleOrDefault(x=>x.Platform=="HuggingFace"&&x.Name=="HuggingFace Xet Cache");
        void Reject(Action act,string label){bool threw=false;try{act();}catch(IOException){threw=true;}check(threw,label);}
        check(freshOl is {Busy:true,Reviewable:false}&&freshPart is {Busy:true,Reviewable:false}&&freshXet is {Busy:true,Reviewable:false},
            "Fresh partial downloads and active HuggingFace Xet cache are marked Busy and protected from cleanup");
        Reject(()=>AiRadar.QuarantineSelected([freshPart],rules,vault,CancellationToken.None,()=>[]),
            "QuarantineSelected blocks fresh partial download");
        Reject(()=>AiRadar.QuarantineSelected([freshXet],rules,vault,CancellationToken.None,()=>[]),
            "QuarantineSelected blocks fresh HuggingFace Xet cache");

        // 8b. Aged Xet cache alongside a fresh hf-incomplete stays Busy (active HF download guard)
        var oldTime=DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(partialBlob,oldTime);
        File.SetLastWriteTimeUtc(ggufPart,oldTime);
        File.SetLastWriteTimeUtc(xetFile,oldTime);
        string hfBlobs=Directory.CreateDirectory(Path.Combine(prof,".cache","huggingface","hub","models--demo--live","blobs")).FullName;
        string liveHfInc=Path.Combine(hfBlobs,"active.incomplete");
        File.WriteAllBytes(liveHfInc,new byte[1400]);
        var xetWithActiveHf=AiRadar.Scan(new AiRadarOptions{
            UserProfile=prof,LocalAppData=local,AppData=appData,
            MinModelBytes=1000,IncludeDefaultCaches=true,ActiveProcessProvider=()=>[]
        },CancellationToken.None);
        var xetProtected=xetWithActiveHf.Items.SingleOrDefault(x=>x.Platform=="HuggingFace"&&x.Name=="HuggingFace Xet Cache");
        check(xetProtected is {Busy:true,Reviewable:false},
            "Aged HuggingFace Xet cache stays Busy while a fresh hf-incomplete download exists");
        File.SetLastWriteTimeUtc(liveHfInc,oldTime);

        // 8c. Once aged past 15 minutes, partials and Xet cache become reviewable
        var scan31=AiRadar.Scan(new AiRadarOptions{
            UserProfile=prof,LocalAppData=local,AppData=appData,
            MinModelBytes=1000,IncludeDefaultCaches=true,ActiveProcessProvider=()=>[]
        },CancellationToken.None);
        var olPartial=scan31.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Format=="ollama-partial");
        var lmPart=scan31.Items.SingleOrDefault(x=>x.Format=="partial-download"&&x.Path.Equals(ggufPart,StringComparison.OrdinalIgnoreCase));
        var hfXet=scan31.Items.SingleOrDefault(x=>x.Platform=="HuggingFace"&&x.Name=="HuggingFace Xet Cache");
        check(olPartial is {Kind:"incomplete",Reviewable:true}&&lmPart is {Kind:"incomplete",Reviewable:true}&&
              hfXet is {Kind:"cache",Reviewable:true,SizeBytes:3200},
            "AI Radar 3.1 discovers aged Ollama partial blobs, interrupted *.gguf.part downloads, and HuggingFace Xet cache");

        // 8d. Live freshness re-check: if a partial file is touched between Scan and QuarantineSelected, reject it
        File.SetLastWriteTimeUtc(ggufPart,DateTime.UtcNow);
        Reject(()=>AiRadar.QuarantineSelected([lmPart],rules,vault,CancellationToken.None,()=>[]),
            "QuarantineSelected live re-check blocks resumed partial download");
        File.SetLastWriteTimeUtc(ggufPart,oldTime);

        var q31=AiRadar.QuarantineSelected([olPartial,lmPart],rules,vault,CancellationToken.None,()=>[]);
        check(q31.QuarantinedCount==2&&!File.Exists(partialBlob)&&!File.Exists(ggufPart)&&File.Exists(validBlob),
            "AI Radar 3.1 quarantines aged Ollama partial blob and .gguf.part while keeping live Ollama blobs intact");

        // 9. Direct deletion: Ollama model with shared blob preserves shared blob and other model
        string olDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-ollama")).FullName;
        string olModels=Path.Combine(olDir,".ollama","models");
        string olBlobs=Directory.CreateDirectory(Path.Combine(olModels,"blobs")).FullName;
        string olManifests=Directory.CreateDirectory(Path.Combine(olModels,"manifests","registry.ollama.ai","library","qwen")).FullName;
        byte[] sharedW="qwen-shared-template-bytes"u8.ToArray();
        byte[] uniqueW1="qwen-35b-unique-weights-1"u8.ToArray();
        byte[] uniqueW2="qwen-7b-unique-weights-2"u8.ToArray();
        string shHex=Convert.ToHexStringLower(SHA256.HashData(sharedW));
        string u1Hex=Convert.ToHexStringLower(SHA256.HashData(uniqueW1));
        string u2Hex=Convert.ToHexStringLower(SHA256.HashData(uniqueW2));
        string shPath=Path.Combine(olBlobs,"sha256-"+shHex);
        string u1Path=Path.Combine(olBlobs,"sha256-"+u1Hex);
        string u2Path=Path.Combine(olBlobs,"sha256-"+u2Hex);
        File.WriteAllBytes(shPath,sharedW); File.WriteAllBytes(u1Path,uniqueW1); File.WriteAllBytes(u2Path,uniqueW2);
        string mf1=Path.Combine(olManifests,"35b"), mf2=Path.Combine(olManifests,"7b");
        File.WriteAllText(mf1,JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+shHex},new{digest="sha256:"+u1Hex}}}));
        File.WriteAllText(mf2,JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+shHex},new{digest="sha256:"+u2Hex}}}));
        var olScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=olDir,LocalAppData=Path.Combine(olDir,"local"),IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1
        },CancellationToken.None);
        var qwen35=olScan.Items.Single(x=>x.Path.Equals(mf1,StringComparison.OrdinalIgnoreCase));
        check(qwen35.SharedBlobCount==1&&qwen35.Reviewable&&qwen35.CanDirectDelete,
            "Ollama model with shared blob is selectable for quarantine and direct delete");
        Reject(()=>AiRadar.DeleteSelected([qwen35],rules,CancellationToken.None,()=>["ollama"]),
            "Direct delete blocks active ollama process");
        var delOl=AiRadar.DeleteSelected([qwen35],rules,CancellationToken.None,()=>[]);
        check(delOl.QuarantinedCount==2&&delOl.PreservedSharedBlobs==1&&!File.Exists(mf1)&&!File.Exists(u1Path)&&
            File.Exists(shPath)&&File.Exists(mf2)&&File.Exists(u2Path),
            "Direct delete removes Ollama manifest and unique blob while preserving shared blob and sibling model");

        // 10. 4-digit sharded GGUF + direct delete
        string shardDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-shards4")).FullName;
        string s1=Path.Combine(shardDir,"Qwen4-35B-A3B-0001-of-0002.gguf");
        string s2=Path.Combine(shardDir,"Qwen4-35B-A3B-0002-of-0002.gguf");
        string mm=Path.Combine(shardDir,"mmproj-Qwen4-35B.gguf");
        File.WriteAllBytes(s1,new byte[1500]); File.WriteAllBytes(s2,new byte[1600]); File.WriteAllBytes(mm,new byte[1200]);
        var shardScan=AiRadar.Scan(new AiRadarOptions{
            CustomFolders=[shardDir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
        },CancellationToken.None);
        var qwenShard=shardScan.Items.Single();
        check(qwenShard.Blocks.Length==2&&qwenShard.Reviewable&&qwenShard.CanDirectDelete,
            "4-digit sharded GGUF + mmproj bundled and deletable");
        using(var locked=File.Open(mm,FileMode.Open,FileAccess.Read,FileShare.None)){
            bool refused=false;string lockMessage=null;
            try{AiRadar.DeleteSelected([qwenShard],rules,default,()=>[]);}
            catch(System.ComponentModel.Win32Exception ex){refused=true;lockMessage=ex.Message;}
            catch(IOException ex){refused=true;lockMessage=ex.Message;}
            check(refused&&File.Exists(s1)&&File.Exists(s2),"Locked AI bundle member preserves earlier shards");
            check(lockMessage!=null&&lockMessage.StartsWith("aiFileBusy:",StringComparison.Ordinal)&&lockMessage.Contains(mm),
                "Locked AI bundle reports the concrete busy file path");
        }
        var deleteLog=new AuditLogStore(Path.Combine(sandbox,"ai-direct-audit"));
        Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-audit"));
        AiQuarantineOutcome delShard;
        using(var audit=deleteLog.Begin("ai",default,false)){
            delShard=AiRadar.DeleteSelected([qwenShard],rules,default,()=>[],onDeleted:audit.Record);
            audit.Complete();
        }
        check(deleteLog.Load().Single() is {Reversible:false,Count:3,Bytes:4300,Status:"ok"},
            "Permanent AI removal records actual files and bytes as irreversible");
        check(delShard.QuarantinedCount==3&&!File.Exists(s1)&&!File.Exists(s2)&&!File.Exists(mm),
            "Direct delete removes all GGUF shards and exclusive mmproj");

        // 11. HuggingFace models--* with internal snapshots -> blobs file symlink vs escaping symlink
        string hfProf=Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-hf")).FullName;
        string hfModel=Directory.CreateDirectory(Path.Combine(hfProf,".cache","huggingface","hub","models--Qwen--Qwen4-35B")).FullName;
        string hfDirectBlobs=Directory.CreateDirectory(Path.Combine(hfModel,"blobs")).FullName;
        string hfSnap=Directory.CreateDirectory(Path.Combine(hfModel,"snapshots","main")).FullName;
        string hfBlob=Path.Combine(hfDirectBlobs,"weight.bin");
        File.WriteAllBytes(hfBlob,new byte[2500]);
        string hfLink=Path.Combine(hfSnap,"model.safetensors");
        AiRadarItem ScanHfDirectory()=>AiRadar.Scan(new AiRadarOptions{
            UserProfile=hfProf,LocalAppData=Path.Combine(hfProf,"local"),IncludeDefaultCaches=false,
            ActiveProcessProvider=()=>[],MinModelBytes=1000
        },default).Items.Single(x=>x.Format=="hf-model");
        var beforeRename=ScanHfDirectory();
        string renamed=Path.Combine(hfDirectBlobs,"renamed.bin");
        File.Move(hfBlob,renamed);
        Reject(()=>AiRadar.DeleteSelected([beforeRename],rules,default,()=>[]),
            "AI direct delete refuses a renamed file with the same identity and size");
        check(File.Exists(renamed),"AI renamed file survived stale selection");
        File.Move(renamed,hfBlob);
        var beforeAddition=ScanHfDirectory();
        string lateFolder=Directory.CreateDirectory(Path.Combine(hfModel,"late-empty")).FullName;
        Reject(()=>AiRadar.DeleteSelected([beforeAddition],rules,default,()=>[]),
            "AI direct delete rejects new empty directories");
        check(Directory.Exists(lateFolder)&&File.Exists(hfBlob),"AI stale folder preserves the complete tree");
        var beforeEdit=ScanHfDirectory();
        File.SetLastWriteTimeUtc(hfBlob,DateTime.UtcNow.AddMinutes(-60));
        Reject(()=>AiRadar.DeleteSelected([beforeEdit],rules,default,()=>[]),
            "AI direct delete refuses changed timestamps even when the file size is stable");
        Reject(()=>FileGuard.InspectSnapshotLink(hfBlob,beforeEdit.Expected),
            "Snapshot link deletion rejects ordinary files");
        bool symCreated=false;
        try{File.CreateSymbolicLink(hfLink,hfBlob);symCreated=true;}catch{}
        if(symCreated){
            var hfScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=hfProf,LocalAppData=Path.Combine(hfProf,"local"),IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
            },CancellationToken.None);
            var hfItem=hfScan.Items.Single(x=>x.Format=="hf-model");
            check(hfItem.InventoryOnly&&hfItem.DirectOnly&&!hfItem.Reviewable&&hfItem.CanDirectDelete&&hfItem.Fingerprint!=null,
                "HuggingFace model with internal blob symlink allows direct delete only");
            AiRadar.VerifyPlan([hfItem],hfScan.Items,CancellationToken.None,direct:true);
            var delHf=AiRadar.DeleteSelected([hfItem],rules,CancellationToken.None,()=>[]);
            check(delHf.QuarantinedCount==1&&!Directory.Exists(hfModel),
                "Direct delete removes HuggingFace model with internal symlinks cleanly");
            // Escaping symlink must stay blocked
            string hfEsc=Directory.CreateDirectory(Path.Combine(hfProf,".cache","huggingface","hub","models--Evil--Escape")).FullName;
            Directory.CreateDirectory(Path.Combine(hfEsc,"blobs"));
            File.WriteAllBytes(Path.Combine(hfEsc,"blobs","ok.bin"),new byte[1500]);
            string outside=Path.Combine(hfProf,"outside.txt");
            File.WriteAllText(outside,"keep-me");
            string escSnap=Directory.CreateDirectory(Path.Combine(hfEsc,"snapshots","main")).FullName;
            File.CreateSymbolicLink(Path.Combine(escSnap,"escape.bin"),outside);
            var escScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=hfProf,LocalAppData=Path.Combine(hfProf,"local"),IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
            },CancellationToken.None);
            var escItem=escScan.Items.Single(x=>x.Format=="hf-model");
            check(!escItem.DirectOnly&&!escItem.CanDirectDelete&&escItem.ExternalLink&&escItem.BlockReason=="external-link",
                "Escaping HuggingFace symlink stays blocked with a concrete external-link reason");
            Reject(()=>AiRadar.DeleteSelected([escItem],rules,CancellationToken.None,()=>[]),
                "Direct delete rejects escaping HuggingFace symlink");
            check(File.Exists(outside),"Outside symlink target preserved");
        }else{
            var hfScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=hfProf,LocalAppData=Path.Combine(hfProf,"local"),IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
            },CancellationToken.None);
            var hfItem=hfScan.Items.Single(x=>x.Format=="hf-model");
            check(hfItem.Reviewable&&hfItem.CanDirectDelete&&hfItem.Fingerprint!=null,
                "Regular HuggingFace model without symlinks is selectable for quarantine and direct delete");
            AiRadar.VerifyPlan([hfItem],hfScan.Items,CancellationToken.None,direct:true);
            var delHf=AiRadar.DeleteSelected([hfItem],rules,CancellationToken.None,()=>[]);
            check(delHf.QuarantinedCount==1&&!Directory.Exists(hfModel),
                "Direct delete removes regular HuggingFace model directory cleanly");
        }

        // 12. Direct delete blocks ComfyUI output and exclusions
        string exclDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-excl")).FullName;
        string exclModel=Path.Combine(exclDir,"keep.gguf");
        File.WriteAllBytes(exclModel,new byte[1500]);
        string exclLocal=Directory.CreateDirectory(Path.Combine(sandbox,"ai-direct-excl-local")).FullName;
        FileGuard.CreateSettingsDirectory(Path.Combine(exclLocal,"CleanupStudio"));
        var exclRules=new Exclusions(exclLocal,sandbox);
        exclRules.Save([exclModel]);
        var exclScan=AiRadar.Scan(new AiRadarOptions{
            CustomFolders=[exclDir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
        },CancellationToken.None);
        var exclOut=AiRadar.DeleteSelected([exclScan.Items.Single()],exclRules,CancellationToken.None,()=>[]);
        check(exclOut.Skipped==1&&File.Exists(exclModel),"Direct delete respects exclusions");

        // 13. ReadOnly GGUF works for quarantine and direct delete; multi-shard PyTorch/ModelScope deletes directly
        string roDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-readonly-models")).FullName;
        string roQuarantine=Path.Combine(roDir,"readonly-quarantine.gguf");
        string roDelete=Path.Combine(roDir,"readonly-delete.gguf");
        File.WriteAllBytes(roQuarantine,new byte[1500]); File.WriteAllBytes(roDelete,new byte[1600]);
        File.SetAttributes(roQuarantine,FileAttributes.ReadOnly); File.SetAttributes(roDelete,FileAttributes.ReadOnly);
        var roScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=Path.Combine(sandbox,"ai-ro-prof"),LocalAppData=Path.Combine(sandbox,"ai-ro-local"),CustomFolders=[roDir],
            IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
        },CancellationToken.None);
        var roQ=roScan.Items.Single(x=>x.Path.Equals(roQuarantine,StringComparison.OrdinalIgnoreCase));
        var roD=roScan.Items.Single(x=>x.Path.Equals(roDelete,StringComparison.OrdinalIgnoreCase));
        check(roQ.Reviewable&&roQ.CanDirectDelete&&roD.Reviewable&&roD.CanDirectDelete,"ReadOnly model files are reviewable");
        var roVault=new QuarantineStore(Path.Combine(sandbox,"ai-ro-vault"));
        var roOut=AiRadar.QuarantineSelected([roQ],rules,roVault,CancellationToken.None,()=>[]);
        check(roOut.QuarantinedCount==1&&!File.Exists(roQuarantine),"ReadOnly model quarantines cleanly");
        roVault.RestoreEntry(roVault.ListEntries().Single().Id,CancellationToken.None);
        check(File.Exists(roQuarantine)&&File.GetAttributes(roQuarantine).HasFlag(FileAttributes.ReadOnly),"ReadOnly model restores with its original attribute");
        File.SetAttributes(roQuarantine,FileAttributes.Normal);
        var roDelOut=AiRadar.DeleteSelected([roD],rules,CancellationToken.None,()=>[]);
        check(roDelOut.QuarantinedCount==1&&!File.Exists(roDelete),"ReadOnly model deletes directly");

        AiRadar.VerifyPlan([msModel],scan.Items,CancellationToken.None,direct:true);
        var msDelete=AiRadar.DeleteSelected([msModel],rules,CancellationToken.None,()=>[]);
        check(!File.Exists(st1)&&!File.Exists(st2)&&!File.Exists(stIdx),"Multi-shard safetensors model deletes directly");

        // 14. Protected virtual disk and WSL root stay blocked with concrete reason
        var vhdxItem=new AiRadarItem{Platform="LM Studio",Kind="model",Name="disk.vhdx",
            Path=Path.Combine(sandbox,"disk.vhdx"),SizeBytes=100,UniqueBytes=100,Expected=FileGuard.Capture(exclModel)};
        check(!vhdxItem.Reviewable&&!vhdxItem.CanDirectDelete&&vhdxItem.BlockReason=="protected",
            "Virtual disk path reports protected block reason");
        Reject(()=>AiRadar.DeleteSelected([vhdxItem],rules,CancellationToken.None,()=>[]),
            "Virtual disk path cannot be deleted as an AI model");
        var oldLxss=ProtectedPaths.LxssBasePathsProvider;
        try{
            string wslRoot=Directory.CreateDirectory(Path.Combine(sandbox,"ai-protected-wsl")).FullName;
            string wslModel=Path.Combine(wslRoot,"rootfs.gguf");
            File.WriteAllBytes(wslModel,new byte[1500]);
            ProtectedPaths.LxssBasePathsProvider=()=>[wslRoot];
            var wslScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=Path.Combine(sandbox,"ai-wsl-prof"),LocalAppData=Path.Combine(sandbox,"ai-wsl-local"),
                CustomFolders=[wslRoot],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
            },CancellationToken.None);
            var wslItem=wslScan.Items.Single(x=>x.Path.Equals(wslModel,StringComparison.OrdinalIgnoreCase));
            check(wslItem.Protected&&!wslItem.Reviewable&&!wslItem.CanDirectDelete&&wslItem.BlockReason=="protected",
                "WSL/Docker protected root is marked protected fail-closed before planning");
            Reject(()=>AiRadar.DeleteSelected([wslItem],rules,CancellationToken.None,()=>[]),
                "WSL/Docker protected path cannot be deleted directly");
            check(File.Exists(wslModel),"WSL/Docker protected file survives rejected deletion");
        } finally {ProtectedPaths.LxssBasePathsProvider=oldLxss;}

        // 15. GGUF binary header parser, HardwareCapacity fit estimator, and Ollama orphan blob detection
        {
            static byte[] BuildGgufSample(string arch,string sizeLabel,uint fileType,uint ctx,uint blocks,uint heads,uint headsKv,uint embed){
                using var ms=new MemoryStream();
                using var bw=new BinaryWriter(ms,System.Text.Encoding.UTF8,true);
                void WriteStr(string s){var b=System.Text.Encoding.UTF8.GetBytes(s);bw.Write((ulong)b.Length);bw.Write(b);}
                void WriteKvStr(string k,string v){WriteStr(k);bw.Write(8u);WriteStr(v);}
                void WriteKvU32(string k,uint v){WriteStr(k);bw.Write(4u);bw.Write(v);}
                bw.Write(0x46554747u); // "GGUF"
                bw.Write(3u);          // v3
                bw.Write(0UL);         // tensor_count
                bw.Write(8UL);         // kv_count
                WriteKvStr("general.architecture",arch);
                WriteKvStr("general.size_label",sizeLabel);
                WriteKvU32("general.file_type",fileType);
                WriteKvU32(arch+".context_length",ctx);
                WriteKvU32(arch+".block_count",blocks);
                WriteKvU32(arch+".attention.head_count",heads);
                WriteKvU32(arch+".attention.head_count_kv",headsKv);
                WriteKvU32(arch+".embedding_length",embed);
                bw.Flush();
                return ms.ToArray();
            }

            byte[] ggufBytes=BuildGgufSample("llama","8B",15u,8192u,32u,32u,8u,4096u);
            var parsedGguf=GgufHeader.TryParse(ggufBytes);
            check(parsedGguf!=null&&parsedGguf.Architecture=="llama"&&parsedGguf.Quant=="Q4_K_M"&&
                parsedGguf.ParamLabel=="8B"&&parsedGguf.ContextLength==8192&&parsedGguf.BlockCount==32&&
                parsedGguf.HeadCountKv==8&&parsedGguf.HeadDim==128&&
                parsedGguf.KvBytesPer1kFp16==32L*8L*128L*4096L,
                "GGUF v3 header extracts architecture, quant, params, and exact KV cache per 1K tokens");
            check(GgufHeader.TryParse("NOT_GGUF_DATA_1234567890"u8)==null,"Invalid GGUF magic rejected cleanly");
            using var invalidHeader=new MemoryStream(new byte[512*1024]);
            check(GgufHeader.TryParse(invalidHeader)==null&&invalidHeader.Position==24,
                "GGUF scan rejects a mislabeled file after reading only the fixed header");
            using var modelHeader=new MemoryStream(ggufBytes);
            check(GgufHeader.TryParse(modelHeader)==parsedGguf,"Stream and span GGUF parsers agree");

            var hw16=new HardwareSnapshot(32L*1024*1024*1024,16L*1024*1024*1024,16L*1024*1024*1024,16L*1024*1024*1024,1,"Test GPU");
            var fitSmall=HardwareCapacity.EstimateFit(5L*1024*1024*1024,parsedGguf.KvBytesPer1kFp16,8,true,hw16);
            var fitMid=HardwareCapacity.EstimateFit(22L*1024*1024*1024,parsedGguf.KvBytesPer1kFp16,8,true,hw16);
            var fitHuge=HardwareCapacity.EstimateFit(60L*1024*1024*1024,parsedGguf.KvBytesPer1kFp16,8,true,hw16);
            check(fitSmall.Fit=="vram"&&fitMid.Fit=="hybrid"&&fitHuge.Fit=="too-large",
                "HardwareCapacity classifies vram, hybrid, and too-large models accurately");
            var hugeKv=GgufHeader.TryParse(BuildGgufSample("llama","8B",15u,8192u,int.MaxValue,1u,int.MaxValue,int.MaxValue));
            check(hugeKv.KvBytesPer1kFp16==long.MaxValue&&
                HardwareCapacity.EstimateFit(1,hugeKv.KvBytesPer1kFp16,128,false,hw16)==(long.MaxValue,"too-large"),
                "Oversized GGUF metadata cannot wrap into a small memory estimate");

            // Ollama orphan blob + GGUF metadata on Ollama primary weight
            string orphProf=Directory.CreateDirectory(Path.Combine(sandbox,"ai-ollama-orphan")).FullName;
            string orphModels=Path.Combine(orphProf,".ollama","models");
            string orphBlobs=Directory.CreateDirectory(Path.Combine(orphModels,"blobs")).FullName;
            string orphMan=Directory.CreateDirectory(Path.Combine(orphModels,"manifests","registry.ollama.ai","library","llama3")).FullName;
            string liveHex=Convert.ToHexString(SHA256.HashData(ggufBytes)).ToLowerInvariant();
            string liveBlob=Path.Combine(orphBlobs,"sha256-"+liveHex);
            File.WriteAllBytes(liveBlob,ggufBytes);
            using(var wrongParent=FileGuard.HoldDirectory(orphMan))
                check(GgufHeader.TryRead(liveBlob,wrongParent)==null,"GGUF reads reject a pin for an unrelated directory");
            File.WriteAllText(Path.Combine(orphMan,"8b"),JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+liveHex}}}));
            string orphanHex=new string('a',64);
            string orphanBlob=Path.Combine(orphBlobs,"sha256-"+orphanHex);
            File.WriteAllBytes(orphanBlob,new byte[2048]);
            File.SetLastWriteTimeUtc(orphanBlob,DateTime.UtcNow.AddHours(-2));

            var orphScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=orphProf,LocalAppData=Path.Combine(sandbox,"ai-orph-local"),
                IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],HardwareProvider=()=>hw16,MinModelBytes=100
            },CancellationToken.None);
            var liveItem=orphScan.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Kind=="model");
            var orphItem=orphScan.Items.SingleOrDefault(x=>x.Platform=="Ollama"&&x.Format=="ollama-orphan");
            check(liveItem?.Gguf?.Architecture=="llama"&&liveItem.Gguf.Quant=="Q4_K_M",
                "Ollama model populates GGUF metadata from primary weight blob");
            check(orphItem!=null&&orphItem.Kind=="incomplete"&&orphItem.Reviewable&&orphScan.Hardware==hw16,
                "Ollama unreferenced orphan blob detected and reviewable when manifest scan is complete");

            // If a manifest becomes corrupted/unreadable, orphan detection fails closed (never flags unknown blobs)
            File.WriteAllText(Path.Combine(orphMan,"corrupt"),"{broken");
            var partialOrphScan=AiRadar.Scan(new AiRadarOptions{
                UserProfile=orphProf,LocalAppData=Path.Combine(sandbox,"ai-orph-local"),
                IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],HardwareProvider=()=>hw16,MinModelBytes=100
            },CancellationToken.None);
            check(!partialOrphScan.Items.Any(x=>x.Format=="ollama-orphan"),
                "Ollama orphan detection fails closed if any manifest failed to parse");
        }

        // 16. Regression tests for AI Radar hang prevention: sparse multi-GB model, junction loop,
        // corrupt GGUF/safetensors, Ollama shared-blob aliases, streaming progress, and instant mid-hash cancel.
        TestAiRadarHangAndStreaming(sandbox,check);
    }

    static void TestAiRadarHangAndStreaming(string sandbox,Action<bool,string> check){
        // 16a. Large sparse GGUF (2 GiB logical) + corrupt GGUF + corrupt safetensors: bounded read, fast scan, no hang
        string sparseDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-sparse-corrupt")).FullName;
        string sparsePath=Path.Combine(sparseDir,"sparse-2gb.gguf");
        bool sparseCreated=SparseTestHelper.TryCreateSparseGguf(sparsePath,2L*1024*1024*1024);
        string corruptGguf=Path.Combine(sparseDir,"corrupt-truncated.gguf");
        File.WriteAllBytes(corruptGguf,"GGUF\x03\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\xff\xff\xff\xff\x00\x00\x00\x00\xff\xff\xff\xff\xff\xff\xff\xff"u8.ToArray().Concat(new byte[2000]).ToArray());
        string corruptSafe=Path.Combine(sparseDir,"corrupt-header.safetensors");
        File.WriteAllBytes(corruptSafe,new byte[]{0xff,0xff,0xff,0xff,0xff,0xff,0xff,0xff}.Concat(new byte[2000]).ToArray());

        // Junction loop inside the same scanned tree (if NTFS allows creating a directory junction)
        string loopParent=Directory.CreateDirectory(Path.Combine(sparseDir,"nested")).FullName;
        string loopLink=Path.Combine(loopParent,"loop-back");
        bool junctionCreated=false;
        try{
            var psi=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true};
            psi.ArgumentList.Add("/c");psi.ArgumentList.Add("mklink");psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(loopLink);psi.ArgumentList.Add(sparseDir);
            using var p=System.Diagnostics.Process.Start(psi);
            p?.WaitForExit(5000);
            junctionCreated=Directory.Exists(loopLink);
        }catch{}

        var streamed=new System.Collections.Generic.List<AiRadarItem>();
        var phases=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        var sw=System.Diagnostics.Stopwatch.StartNew();
        var res=AiRadar.Scan(new AiRadarOptions{
            CustomFolders=[sparseDir],
            IncludeDefaultCaches=false,
            ActiveProcessProvider=()=>[],
            MinModelBytes=1000,
            OnItemFound=item=>streamed.Add(item),
            OnProgress=p=>phases.Add(p.Phase)
        },CancellationToken.None);
        sw.Stop();
        check(sw.ElapsedMilliseconds<5000,"AI Radar scans sparse 2 GiB + corrupt files + junction loop without hanging ("+sw.ElapsedMilliseconds+" ms)");
        check(streamed.Count==res.Items.Count&&streamed.Count>=(sparseCreated?3:2),"AI Radar streams discovered items via OnItemFound");
        check(phases.Contains("scan")&&phases.Contains("inspect")&&phases.Contains("metadata"),"AI Radar emits scan/inspect/metadata phases");
        check(res.Items.Any(i=>i.Path.Equals(corruptGguf,StringComparison.OrdinalIgnoreCase)&&i.Gguf==null),
            "Corrupt/truncated GGUF header fails safely without crashing or hanging");
        check(res.Items.Any(i=>i.Path.Equals(corruptSafe,StringComparison.OrdinalIgnoreCase)),
            "Corrupt safetensors header does not block or crash scan");
        if(sparseCreated){
            var sp=res.Items.SingleOrDefault(i=>i.Path.Equals(sparsePath,StringComparison.OrdinalIgnoreCase));
            check(sp!=null&&sp.SizeBytes==2L*1024*1024*1024&&sp.Gguf==null,"Sparse 2 GiB GGUF scanned cleanly with bounded header read");
        }
        if(junctionCreated){
            check(res.Skipped>=1,"Directory junction loop skipped safely without infinite recursion");
            try{Directory.Delete(loopLink);}catch{}
        }

        // 16b. Two Ollama tags pointing at the exact same physical blob are shared-blob aliases, NOT independent duplicates
        string olProf=Directory.CreateDirectory(Path.Combine(sandbox,"ai-ollama-aliases")).FullName;
        string olBlobs=Directory.CreateDirectory(Path.Combine(olProf,".ollama","models","blobs")).FullName;
        string olMan=Directory.CreateDirectory(Path.Combine(olProf,".ollama","models","manifests","registry.ollama.ai","library","qwen")).FullName;
        byte[] sharedPayload=new byte[512*1024];
        new Random(42).NextBytes(sharedPayload);
        string blobHex=Convert.ToHexStringLower(SHA256.HashData(sharedPayload));
        File.WriteAllBytes(Path.Combine(olBlobs,"sha256-"+blobHex),sharedPayload);
        string manifestJson=JsonSerializer.Serialize(new{layers=new[]{new{digest="sha256:"+blobHex}}});
        File.WriteAllText(Path.Combine(olMan,"latest"),manifestJson);
        File.WriteAllText(Path.Combine(olMan,"32b"),manifestJson);
        var aliasPhases=new System.Collections.Generic.List<AiScanProgress>();
        var aliasScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=olProf,LocalAppData=Path.Combine(olProf,"local"),
            IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000,
            OnProgress=p=>aliasPhases.Add(p)
        },CancellationToken.None);
        check(aliasScan.Items.Count==2&&aliasScan.DuplicateGroupCount==0&&aliasScan.DuplicateBytes==0&&
              !aliasPhases.Any(p=>p.Phase=="hash"),
            "Ollama tags sharing the same physical blob skip SHA-256 hashing and report 0 duplicate bytes");

        // 16c. Genuine independent duplicate copies emit live hash progress and cancel cleanly mid-hash, then re-scan cleanly
        string dupHashDir=Directory.CreateDirectory(Path.Combine(sandbox,"ai-hash-cancel")).FullName;
        byte[] dupBuf=new byte[4*1024*1024];
        for(int i=0;i<dupBuf.Length;i++)dupBuf[i]=(byte)((i*31)&0xFF);
        File.WriteAllBytes(Path.Combine(dupHashDir,"copy-a.gguf"),dupBuf);
        File.WriteAllBytes(Path.Combine(dupHashDir,"copy-b.gguf"),dupBuf);
        using var cancelCts=new CancellationTokenSource();
        bool sawHashPhase=false,cancelledMidHash=false;
        try{
            AiRadar.Scan(new AiRadarOptions{
                CustomFolders=[dupHashDir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000,
                OnProgress=p=>{
                    if(p.Phase=="hash"&&p.TotalBytes==dupBuf.Length*2L){
                        sawHashPhase=true;
                        cancelCts.Cancel();
                    }
                }
            },cancelCts.Token);
        }catch(OperationCanceledException){cancelledMidHash=true;}
        check(sawHashPhase&&cancelledMidHash,"AI Radar emits determinate hash progress and cancels cleanly mid-hash");

        // Immediate re-scan after cancel succeeds cleanly and detects the duplicate pair
        var rescan=AiRadar.Scan(new AiRadarOptions{
            CustomFolders=[dupHashDir],IncludeDefaultCaches=false,ActiveProcessProvider=()=>[],MinModelBytes=1000
        },CancellationToken.None);
        check(rescan.DuplicateGroupCount==1&&rescan.DuplicateBytes==dupBuf.Length,
            "AI Radar quick re-scan after cancellation completes cleanly and finds duplicate pair");

        // 16d. Single-pass cache scan verifies identically under VerifyPlan (fail-closed if modified)
        string cacheProf=Directory.CreateDirectory(Path.Combine(sandbox,"ai-cache-singlepass")).FullName;
        string torchDir=Directory.CreateDirectory(Path.Combine(cacheProf,".cache","torch","hub")).FullName;
        string cacheFile=Path.Combine(torchDir,"weights.pt");
        File.WriteAllBytes(cacheFile,new byte[4096]);
        var settledUtc=new DateTime(2025,6,1,12,0,0,DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(cacheFile,settledUtc);
        Directory.SetLastWriteTimeUtc(torchDir,settledUtc);
        var cacheScan=AiRadar.Scan(new AiRadarOptions{
            UserProfile=cacheProf,LocalAppData=Path.Combine(cacheProf,"local"),AppData=Path.Combine(cacheProf,"roaming"),
            IncludeDefaultCaches=true,ActiveProcessProvider=()=>[],MinModelBytes=1000
        },CancellationToken.None);
        var torchItem=cacheScan.Items.SingleOrDefault(i=>i.Platform=="PyTorch"&&i.Kind=="cache");
        check(torchItem!=null&&torchItem.DirectoryDigest!=null&&torchItem.Fingerprint!=null&&torchItem.CachedFileEntries==null,
            "Cache directory scanned in single pass with digest/fingerprint ready and temp entries released");
        AiRadar.VerifyPlan([torchItem],cacheScan.Items,CancellationToken.None,direct:true);
        File.WriteAllBytes(cacheFile,new byte[4097]);
        bool cacheChangedRejected=false;
        try{AiRadar.VerifyPlan([torchItem],cacheScan.Items,CancellationToken.None,direct:true);}
        catch(InvalidOperationException){cacheChangedRejected=true;}
        check(cacheChangedRejected,"Modified cache directory still rejected fail-closed by VerifyPlan");
    }
}

internal static class SparseTestHelper {
    const uint FsctlSetSparse=0x000900C4;
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,uint dwIoControlCode,
        IntPtr lpInBuffer,int nInBufferSize,IntPtr lpOutBuffer,int nOutBufferSize,out int lpBytesReturned,IntPtr lpOverlapped);
    internal static bool TryCreateSparseGguf(string path,long logicalLength){
        try{
            using var fs=new FileStream(path,FileMode.Create,FileAccess.ReadWrite,FileShare.None);
            if(!DeviceIoControl(fs.SafeFileHandle,FsctlSetSparse,IntPtr.Zero,0,IntPtr.Zero,0,out _,IntPtr.Zero))return false;
            fs.SetLength(logicalLength);
            fs.Position=0;
            fs.Write("GGUF\x03\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00"u8);
            fs.Flush();
            return true;
        }catch{
            try{if(File.Exists(path))File.Delete(path);}catch{}
            return false;
        }
    }
}

internal static class HardLinkTestHelper {
    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLinkW(string lpFileName,string lpExistingFileName,IntPtr lpSecurityAttributes);
    internal static bool TryCreate(string link,string existing)=>
        CreateHardLinkW(FileGuard.NativePath(link),FileGuard.NativePath(existing),IntPtr.Zero);
}
