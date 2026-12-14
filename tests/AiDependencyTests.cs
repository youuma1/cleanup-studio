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
    }
}
