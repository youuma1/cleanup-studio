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
    static bool IsValidSha256Digest(string digest,out string blobFileName){
        blobFileName=null;
        if(string.IsNullOrEmpty(digest)||!digest.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase))return false;
        string hex=digest.Substring(7);
        if(hex.Length!=64)return false;
        for(int i=0;i<hex.Length;i++){
            char c=hex[i];
            if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F')))return false;
        }
        blobFileName="sha256-"+hex.ToLowerInvariant();
        return true;
    }

    static bool TryParseOllamaManifest(string manifestPath,string blobsDir,out List<string> blobs){
        blobs=new List<string>();
        try{
            using var file=FileGuard.OpenRegularRead(manifestPath);
            if(file.Stream.Length<=0||file.Stream.Length>512*1024)return false;
            using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return false;
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Add(JsonElement obj){
                if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty("digest",out var digest)||
                   digest.ValueKind!=JsonValueKind.String||!IsValidSha256Digest(digest.GetString(),out var blob))return false;
                unique.Add(Path.Combine(blobsDir,blob));
                return true;
            }
            if(root.TryGetProperty("config",out var cfg)&&!Add(cfg))return false;
            if(!root.TryGetProperty("layers",out var layers)||layers.ValueKind!=JsonValueKind.Array)return false;
            foreach(var layer in layers.EnumerateArray())if(!Add(layer))return false;
            if(unique.Count==0)return false;
            blobs.AddRange(unique);
            return true;
        }catch{return false;}
    }

    static string FormatOllamaName(string manifestsDir,string manifestPath){
        string rel=manifestPath.Length>manifestsDir.Length?manifestPath.Substring(manifestsDir.Length).TrimStart('\\'):Path.GetFileName(manifestPath);
        var parts=rel.Split('\\',StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length>=4)return parts[1].Equals("library",StringComparison.OrdinalIgnoreCase)?$"{parts[2]}:{parts[^1]}":$"{parts[1]}/{parts[2]}:{parts[^1]}";
        if(parts.Length>=2)return $"{parts[^2]}:{parts[^1]}";
        return rel;
    }

    static void RecordTotals(AiRadarResult result,string platform,ScanTotals totals){
        result.Skipped+=totals.Skipped;
        result.Errors+=totals.Errors;
        if(totals.Errors>0&&result.ErrorDetails.Count<50){
            if(totals.Details.Count>0){
                foreach(var detail in totals.Details){
                    if(result.ErrorDetails.Count>=50)break;
                    var parts=detail.Split(" · ",2,StringSplitOptions.None);
                    string p=parts.Length>0?parts[0]:"";
                    string reason=ClassifyError(parts.Length>1?parts[1]:"");
                    result.ErrorDetails.Add(new(platform,p,reason));
                }
            }else if(totals.FirstError!=null){
                result.ErrorDetails.Add(new(platform,"",ClassifyException(totals.FirstError)));
            }
        }
    }

    static string ClassifyException(Exception ex){
        if(ex is UnauthorizedAccessException)return "access-denied";
        if(ex is FileNotFoundException or DirectoryNotFoundException)return "not-found";
        if(ex is System.ComponentModel.Win32Exception w){
            if(w.NativeErrorCode==5)return "access-denied";
            if(w.NativeErrorCode is 2 or 3)return "not-found";
            if(w.NativeErrorCode is 32 or 33)return "in-use";
        }
        return "io-error";
    }

    static string ClassifyError(string raw){
        if(string.IsNullOrWhiteSpace(raw))return "io-error";
        string low=raw.ToLowerInvariant();
        if(low.Contains("denied")||low.Contains("отказано")||low.Contains("доступ")||low.Contains("unauthorized"))return "access-denied";
        if(low.Contains("used by another")||low.Contains("занят")||low.Contains("sharing"))return "in-use";
        if(low.Contains("not found")||low.Contains("не найден"))return "not-found";
        return "io-error";
    }

    static bool IsValidSha256BlobName(string name){
        if(string.IsNullOrEmpty(name)||name.Length!=71||!name.StartsWith("sha256-",StringComparison.OrdinalIgnoreCase))return false;
        for(int i=7;i<71;i++){
            char c=name[i];
            if(!((c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F')))return false;
        }
        return true;
    }

    static void ScanOllama(string root,long minModelBytes,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        string manifestsDir=Path.Combine(root,"manifests");
        string blobsDir=Path.Combine(root,"blobs");
        if(!Directory.Exists(manifestsDir)||!Directory.Exists(blobsDir))return;
        if(!FileGuard.SafeDirectory(manifestsDir)||!FileGuard.SafeDirectory(blobsDir)){result.Skipped++;return;}

        var totals=new ScanTotals();
        var manifestEntries=new List<ScanEntry>();
        foreach(var entry in FastScanner.Walk(manifestsDir,totals,token,false,false,DateTime.MinValue,false)){
            if(!entry.Directory)manifestEntries.Add(entry);
        }
        RecordTotals(result,"Ollama",totals);

        var parsed=new List<(ScanEntry entry,List<string> blobs)>();
        var refCounts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        int skippedManifests=0,missingBlobRefs=0;
        var corruptNames=new List<string>();
        foreach(var entry in manifestEntries){
            token.ThrowIfCancellationRequested();
            if(!TryParseOllamaManifest(entry.Path,blobsDir,out var blobs)){
                result.Skipped++;skippedManifests++;
                if(corruptNames.Count<20)corruptNames.Add(FormatOllamaName(manifestsDir,entry.Path));
                continue;
            }
            parsed.Add((entry,blobs));
            foreach(var b in blobs){
                refCounts[b]=refCounts.TryGetValue(b,out var n)?n+1:1;
            }
        }
        bool completeManifestScan=totals.Errors==0&&totals.Skipped==0&&!totals.RootUnavailable&&skippedManifests==0;

        foreach(var (entry,blobs) in parsed){
            token.ThrowIfCancellationRequested();
            if(!seenPaths.Add(entry.Path))continue;
            long totalBytes=entry.Length;
            long uniqueBytes=entry.Length;
            int sharedCount=0;
            DateTime lastUsed=entry.Written;
            string largestBlob=null;
            long largestSize=-1;
            var existingBlobs=new List<string>();
            var blocks=new List<ScanEntry>();
            bool partial=false;

            foreach(var blob in blobs){
                if(!File.Exists(blob)){missingBlobRefs++;partial=true;continue;}
                try{
                    var attr=File.GetAttributes(blob);
                    if((attr&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0){result.Skipped++;continue;}
                    var fi=new FileInfo(blob);
                    long len=fi.Length;
                    totalBytes+=len;
                    if(refCounts.TryGetValue(blob,out var count)&&count>1)sharedCount++;
                    else uniqueBytes+=len;
                    if(fi.LastWriteTimeUtc>lastUsed)lastUsed=fi.LastWriteTimeUtc;
                    if(len>largestSize){largestSize=len;largestBlob=blob;}
                    existingBlobs.Add(blob);
                    try {
                        blocks.Add(FileGuard.Capture(blob,false,true));
                    } catch(Exception ex) {
                        partial=true;
                        result.Errors++;
                        if(result.ErrorDetails.Count<50)result.ErrorDetails.Add(new("Ollama",blob,ClassifyException(ex)));
                    }
                }catch(Exception ex){
                    result.Errors++;
                    if(result.ErrorDetails.Count<50)result.ErrorDetails.Add(new("Ollama",blob,ClassifyException(ex)));
                }
            }

            result.Items.Add(new AiRadarItem{
                Platform="Ollama",
                Kind="model",
                Format="ollama",
                Name=FormatOllamaName(manifestsDir,entry.Path),
                Expected=entry,Path=entry.Path,
                SizeBytes=totalBytes,
                UniqueBytes=uniqueBytes,
                LastUsedUtc=lastUsed,
                PrimaryWeightPath=largestBlob,
                OllamaRoot=root,
                Blocks=blocks.ToArray(),OllamaBlobs=existingBlobs.ToArray(),
                SharedBlobCount=sharedCount,
                IsDirectory=false,Partial=partial
            });
        }

        // Detect interrupted/partial and unreferenced orphan Ollama blobs in blobs/.
        long minOrphanBytes=Math.Min(Math.Max(1L,minModelBytes),1024L*1024L);
        var blobTotals=new ScanTotals();
        int orphanCount=0,partialCount=0;
        long orphanBytes=0,partialBytes=0,storeBytes=0;
        foreach(var blob in FastScanner.Walk(blobsDir,blobTotals,token,false,false,DateTime.MinValue,false)){
            token.ThrowIfCancellationRequested();
            if(blob.Directory||blob.Length<=0)continue;
            storeBytes+=blob.Length;
            if(!blob.Name.StartsWith("sha256-",StringComparison.OrdinalIgnoreCase))continue;
            bool isPartial=blob.Name.Contains("-partial",StringComparison.OrdinalIgnoreCase);
            bool isOrphan=!isPartial&&completeManifestScan&&blob.Length>=minOrphanBytes&&IsValidSha256BlobName(blob.Name);
            if(!isPartial&&!isOrphan)continue;
            if(refCounts.ContainsKey(blob.Path)||!seenPaths.Add(blob.Path))continue;
            if(isPartial){partialCount++;partialBytes+=blob.Length;}
            else{orphanCount++;orphanBytes+=blob.Length;}
            result.Items.Add(new AiRadarItem{
                Platform="Ollama",
                Kind="incomplete",
                Format=isPartial?"ollama-partial":"ollama-orphan",
                Name=isPartial?"Ollama · "+blob.Name:"Ollama · "+blob.Name[..Math.Min(19,blob.Name.Length)],
                Expected=blob,Path=blob.Path,
                OllamaRoot=root,
                SizeBytes=blob.Length,
                UniqueBytes=blob.Length,
                LastUsedUtc=blob.Written,
                IsDirectory=false
            });
        }
        RecordTotals(result,"Ollama",blobTotals);
        result.OllamaAudit=new OllamaStoreAudit(
            root,parsed.Count,skippedManifests,corruptNames.ToArray(),missingBlobRefs,
            refCounts.Count,orphanCount,orphanBytes,partialCount,partialBytes,storeBytes);
    }

    static void ScanHuggingFace(string hubRoot,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        if(!FileGuard.SafeDirectory(hubRoot)){result.Skipped++;return;}
        var topTotals=new ScanTotals();
        foreach(var dir in FastScanner.Walk(hubRoot,topTotals,token,true,false,DateTime.MinValue,true)){
            token.ThrowIfCancellationRequested();
            if(!dir.Directory)continue;
            // Strictly models--* only. Never touch datasets--*, spaces--*, or configs.
            if(!dir.Name.StartsWith("models--",StringComparison.OrdinalIgnoreCase))continue;
            if(!FileGuard.SafeDirectory(dir.Path)){result.Skipped++;continue;}
            if(!seenPaths.Add(dir.Path))continue;

            var innerTotals=new ScanTotals();
            long modelBytes=0;
            bool downloading=false;
            DateTime latest=dir.Written;
            string largestWeight=null;
            long largestWeightSize=-1;

            foreach(var item in FastScanner.Walk(dir.Path,innerTotals,token,false,false,DateTime.MinValue,false)){
                if(item.Directory)continue;
                if(item.Written>latest)latest=item.Written;
                if(item.Name.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase)){
                    downloading=true;
                    if(seenPaths.Add(item.Path)){
                        result.Items.Add(new AiRadarItem{
                            Platform="HuggingFace",
                            Kind="incomplete",
                            Format="hf-incomplete",
                            Name=dir.Name.Substring(8).Replace("--","/")+" · "+item.Name,
                            Expected=item,Path=item.Path,Unverified=item.CloudOnly,
                            SizeBytes=item.Length,
                            UniqueBytes=item.Length,
                            LastUsedUtc=item.Written,
                            IsDirectory=false
                        });
                    }
                    continue;
                }
                modelBytes+=item.Length;
                string ext=Path.GetExtension(item.Name);
                if((ModelExtensions.Contains(ext)||item.Length>10*1024*1024)&&item.Length>largestWeightSize){
                    largestWeightSize=item.Length;
                    largestWeight=item.Path;
                }
            }
            RecordTotals(result,"HuggingFace",innerTotals);
            if(modelBytes>0){
                bool directOnly=!downloading&&innerTotals.Skipped!=0&&innerTotals.Errors==0&&innerTotals.CloudOnly==0&&
                    HasOnlyInternalHfSymlinks(dir.Path,token,out _,out _);
                bool externalLink=!downloading&&innerTotals.Skipped!=0&&innerTotals.Errors==0&&innerTotals.CloudOnly==0&&!directOnly;
                result.Items.Add(new AiRadarItem{
                    Platform="HuggingFace",
                    Kind="model",
                    Format="hf-model",
                    InventoryOnly=downloading||innerTotals.Skipped!=0||innerTotals.Errors!=0||innerTotals.CloudOnly!=0,
                    DirectOnly=directOnly,
                    ExternalLink=externalLink,
                    Name=dir.Name.Substring(8).Replace("--","/"),
                    Expected=dir,Path=dir.Path,
                    SizeBytes=modelBytes,
                    UniqueBytes=modelBytes,
                    LastUsedUtc=latest,
                    PrimaryWeightPath=largestWeight,
                    IsDirectory=true
                });
            }
        }
        RecordTotals(result,"HuggingFace",topTotals);
    }

    static bool HasOnlyInternalHfSymlinks(string modelDir,CancellationToken token,out List<string> internalSymlinks,out bool hasIncomplete){
        internalSymlinks=new List<string>();
        hasIncomplete=false;
        try{
            if(string.IsNullOrWhiteSpace(modelDir)||!FileGuard.SafeDirectory(modelDir))return false;
            string normModel=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(modelDir)));
            string blobsDir=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.Combine(normModel,"blobs"))));
            string snapshotsDir=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(Path.Combine(normModel,"snapshots"))));
            if(!Directory.Exists(FileGuard.NativePath(blobsDir))||!FileGuard.SafeDirectory(blobsDir))return false;
            string blobsPrefix=blobsDir+"\\";
            string snapshotsPrefix=snapshotsDir+"\\";
            var stack=new Stack<(string Dir,int Depth)>();
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase){normModel};
            int seen=0;
            stack.Push((normModel,0));
            while(stack.Count>0){
                token.ThrowIfCancellationRequested();
                var (cur,depth)=stack.Pop();
                if(depth>64)return false;
                foreach(string entry in Directory.EnumerateFileSystemEntries(FileGuard.NativePath(cur))){
                    token.ThrowIfCancellationRequested();
                    if(++seen>200_000)return false;
                    string cleanEntry=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(entry));
                    var attr=File.GetAttributes(entry);
                    if((attr&FileAttributes.Directory)!=0){
                        if((attr&FileAttributes.ReparsePoint)!=0)return false;
                        if(!visited.Add(cleanEntry))return false;
                        stack.Push((cleanEntry,depth+1));
                        continue;
                    }
                    if((attr&FileAttributes.ReparsePoint)!=0){
                        if(!cleanEntry.StartsWith(snapshotsPrefix,StringComparison.OrdinalIgnoreCase))return false;
                        var info=new FileInfo(entry);
                        string target=info.LinkTarget;
                        if(string.IsNullOrWhiteSpace(target))return false;
                        string resolved=Path.IsPathRooted(target)?target:Path.Combine(Path.GetDirectoryName(cleanEntry)??"",target);
                        resolved=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(resolved));
                        if(!resolved.StartsWith(blobsPrefix,StringComparison.OrdinalIgnoreCase))return false;
                        if(ProtectedPaths.IsVirtualDiskPath(resolved))return false;
                        internalSymlinks.Add(cleanEntry);
                        continue;
                    }
                    if(cleanEntry.EndsWith(".incomplete",StringComparison.OrdinalIgnoreCase))hasIncomplete=true;
                }
            }
            return internalSymlinks.Count>0;
        }catch(OperationCanceledException){throw;}
        catch{return false;}
    }

    static List<ModelFile> EnumerateHfRegularFiles(string modelDir,CancellationToken token,out List<string> dirs,out List<string> symlinks,out bool hasIncomplete){
        dirs=new List<string>();
        var files=new List<ModelFile>();
        hasIncomplete=false;
        if(!HasOnlyInternalHfSymlinks(modelDir,token,out symlinks,out hasIncomplete))return null;
        try{
            string normModel=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(modelDir)));
            var stack=new Stack<(string Dir,int Depth)>();
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase){normModel};
            int seen=0;
            stack.Push((normModel,0));
            while(stack.Count>0){
                token.ThrowIfCancellationRequested();
                var (cur,depth)=stack.Pop();
                if(depth>64)return null;
                foreach(string entry in Directory.EnumerateFileSystemEntries(FileGuard.NativePath(cur))){
                    token.ThrowIfCancellationRequested();
                    if(++seen>200_000)return null;
                    string cleanEntry=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(entry));
                    var attr=File.GetAttributes(entry);
                    if((attr&FileAttributes.Directory)!=0){
                        if((attr&FileAttributes.ReparsePoint)!=0)return null;
                        if(!visited.Add(cleanEntry))return null;
                        dirs.Add(cleanEntry);
                        stack.Push((cleanEntry,depth+1));
                        continue;
                    }
                    if((attr&FileAttributes.ReparsePoint)!=0)continue;
                    var info=new FileInfo(entry);
                    string rel=cleanEntry.Length>normModel.Length?cleanEntry[(normModel.Length+1)..]:info.Name;
                    files.Add(new ModelFile{Path=cleanEntry,Relative=rel,Length=info.Length});
                }
            }
            return files;
        }catch(OperationCanceledException){throw;}
        catch{return null;}
    }

    static bool IsComfyRoot(string path){
        try{
            if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return false;
            string name=Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if(name.Contains("comfyui",StringComparison.OrdinalIgnoreCase))return true;
            return File.Exists(Path.Combine(path,"extra_model_paths.yaml"))||
                   (Directory.Exists(Path.Combine(path,"models"))&&Directory.Exists(Path.Combine(path,"output"))&&File.Exists(Path.Combine(path,"main.py")));
        }catch{return false;}
    }

    internal static bool IsProtectedComfyOutput(string path,string[] protectedComfyOutputs=null){
        if(string.IsNullOrWhiteSpace(path))return false;
        if(protectedComfyOutputs!=null)
            foreach(string root in protectedComfyOutputs)
                if(IsUnderDirectory(path,root))return true;
        var parts=path.Split(['\\','/'],StringSplitOptions.RemoveEmptyEntries);
        for(int i=0;i<parts.Length-1;i++){
            if(parts[i].Contains("comfyui",StringComparison.OrdinalIgnoreCase)&&
               parts[i+1].Equals("output",StringComparison.OrdinalIgnoreCase))return true;
        }
        return false;
    }

    static bool IsUnderDirectory(string path,string directory){
        if(string.IsNullOrWhiteSpace(path)||string.IsNullOrWhiteSpace(directory))return false;
        string cleanPath=FileGuard.StripExtendedPrefix(path).TrimEnd('\\','/');
        string cleanDir=FileGuard.StripExtendedPrefix(directory).TrimEnd('\\','/');
        if(cleanDir.Length==0)return false;
        return cleanPath.Equals(cleanDir,StringComparison.OrdinalIgnoreCase)||
               cleanPath.StartsWith(cleanDir+"\\",StringComparison.OrdinalIgnoreCase);
    }

    internal static string[] ParseComfyExtraModelPaths(string yamlPath,string[] protectedComfyOutputs=null){
        var paths=new List<string>();
        try{
            if(string.IsNullOrWhiteSpace(yamlPath)||!File.Exists(yamlPath))return [];
            using var verified=FileGuard.OpenRegularRead(yamlPath);
            if(verified.Stream.Length<=0||verified.Stream.Length>256*1024)return [];
            var lines=new List<string>();
            using(var reader=new StreamReader(verified.Stream))while(reader.ReadLine() is string line)lines.Add(line);
            string currentBase=null;
            var modelKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
                "checkpoints","loras","vae","clip","clip_vision","unet","diffusion_models","controlnet","embeddings",
                "upscale_models","text_encoders","hypernetworks","style_models","gligen","photomaker","model_patches",
                "audio_encoders","latent_upscale_models"
            };
            int Indent(string text){int n=0;while(n<text.Length&&(text[n]==' '||text[n]=='\t'))n++;return n;}
            string StripComment(string text){
                bool single=false,dbl=false,escaped=false;
                for(int i=0;i<text.Length;i++){
                    char c=text[i];
                    if(dbl){
                        if(escaped){escaped=false;continue;}
                        if(c=='\\'){escaped=true;continue;}
                        if(c=='"')dbl=false;
                    }else if(single){
                        if(c=='\'')single=false;
                    }else{
                        if(c=='"')dbl=true;
                        else if(c=='\'')single=true;
                        else if(c=='#'&&(i==0||char.IsWhiteSpace(text[i-1])))return text[..i];
                    }
                }
                return text;
            }
            string Unquote(string text){
                text=text.Trim();
                if(text.Length>=2&&((text[0]=='"'&&text[^1]=='"')||(text[0]=='\''&&text[^1]=='\'')))return text[1..^1];
                return text;
            }
            void AddCandidate(string candidate,string baseAtParse,bool relativeToBase){
                try{
                    string normalized=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(candidate)));
                    if(relativeToBase&&!string.IsNullOrWhiteSpace(baseAtParse)){
                        string normBase=Path.TrimEndingDirectorySeparator(FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(baseAtParse)));
                        if(!normalized.Equals(normBase,StringComparison.OrdinalIgnoreCase)&&
                           !normalized.StartsWith(normBase+"\\",StringComparison.OrdinalIgnoreCase))return;
                    }
                    if(FileGuard.IsAbsoluteDrivePath(normalized)&&!IsProtectedComfyOutput(normalized,protectedComfyOutputs)&&!paths.Contains(normalized,StringComparer.OrdinalIgnoreCase))
                        paths.Add(normalized);
                }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
            for(int i=0;i<lines.Count;i++){
                string stripped=StripComment(lines[i]);
                if(string.IsNullOrWhiteSpace(stripped))continue;
                int indent=Indent(stripped);
                string trimmed=stripped.Trim();
                int colon=trimmed.IndexOf(':');
                if(colon<=0)continue;
                string key=Unquote(trimmed[..colon]);
                string value=trimmed[(colon+1)..].Trim();
                bool indented=indent>0;
                bool block=value.StartsWith('|')||value.StartsWith('>');
                var values=new List<string>();
                if(block){
                    while(i+1<lines.Count){
                        string next=lines[i+1];
                        if(string.IsNullOrWhiteSpace(next)){i++;continue;}
                        if(Indent(next)<=indent)break;
                        i++;
                        string content=StripComment(next).Trim();
                        if(content.StartsWith("- ",StringComparison.Ordinal))content=content[2..].Trim();
                        content=Unquote(content);
                        if(!string.IsNullOrWhiteSpace(content))values.Add(content);
                    }
                }else{
                    value=Unquote(value);
                    if(value.StartsWith('[')&&value.EndsWith(']')){
                        var parts=new List<string>();
                        var current=new System.Text.StringBuilder();
                        char quote='\0';
                        foreach(char c in value[1..^1]){
                            if(quote!='\0'){current.Append(c);if(c==quote)quote='\0';}
                            else if(c=='"'||c=='\'')quote=c;
                            else if(c==','){parts.Add(current.ToString());current.Clear();}
                            else current.Append(c);
                        }
                        parts.Add(current.ToString());
                        values.AddRange(parts.Select(Unquote));
                    }else if(!string.IsNullOrWhiteSpace(value))values.Add(value);
                }
                if(!indented){
                    currentBase=null;
                    continue;
                }
                if(key.Equals("base_path",StringComparison.OrdinalIgnoreCase)){
                    string baseValue=values.FirstOrDefault()??"";
                    currentBase=FileGuard.IsAbsoluteDrivePath(baseValue)?baseValue.Replace('/','\\'):null;
                    continue;
                }
                if(!modelKeys.Contains(key))continue;
                string baseAtParse=currentBase;
                foreach(string rawValue in values){
                    if(string.IsNullOrWhiteSpace(rawValue))continue;
                    string candidate=rawValue.Replace('/','\\');
                    bool relative=!FileGuard.IsAbsoluteDrivePath(candidate);
                    if(relative){
                        if(string.IsNullOrWhiteSpace(baseAtParse))continue;
                        candidate=Path.Combine(baseAtParse,candidate);
                    }
                    AddCandidate(candidate,baseAtParse,relative);
                }
            }
        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
        return paths.ToArray();
    }

    static void ScanDockerModelRunner(string root,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token){
        string manifestsDir=Path.Combine(root,"manifests");
        string blobsDir=Path.Combine(root,"blobs","sha256");
        if(!FileGuard.SafeDirectory(root))return;
        var parsed=new List<(ScanEntry entry,List<string> blobs)>();
        var refCount=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
        if(Directory.Exists(manifestsDir)&&FileGuard.SafeDirectory(manifestsDir)&&Directory.Exists(blobsDir)&&FileGuard.SafeDirectory(blobsDir)){
            var totals=new ScanTotals();
            foreach(var entry in FastScanner.Walk(manifestsDir,totals,token,false,false,DateTime.MinValue,false)){
                if(entry.Directory||!seenPaths.Add(entry.Path))continue;
                if(!TryParseOciManifest(entry.Path,blobsDir,out var blobs))continue;
                parsed.Add((entry,blobs));
                foreach(var blob in blobs)refCount[blob]=refCount.TryGetValue(blob,out int n)?n+1:1;
            }
            RecordTotals(result,"Docker Model Runner",totals);
        }
        var trackedBlobs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (entry,blobs) in parsed){
            var blocks=new List<ScanEntry>();
            long totalBytes=entry.Length,uniqueBytes=entry.Length;
            int shared=0;
            bool incomplete=false;
            string primary=null;
            long largest=-1;
            DateTime latest=entry.Written;
            foreach(var blobPath in blobs){
                trackedBlobs.Add(blobPath);
                if(!File.Exists(blobPath)){incomplete=true;continue;}
                try{
                    var captured=FileGuard.Capture(blobPath,allowHardLinks:true);
                    blocks.Add(captured);
                    totalBytes+=captured.Length;
                    if(captured.Written>latest)latest=captured.Written;
                    if(captured.Length>largest){largest=captured.Length;primary=blobPath;}
                    if(refCount[blobPath]>1)shared++;
                    else uniqueBytes+=captured.Length;
                }catch{incomplete=true;}
            }
            result.Items.Add(new AiRadarItem{
                Platform="Docker Model Runner",
                Kind="model",
                Format="oci",
                Name=FormatOllamaName(manifestsDir,entry.Path),
                Expected=entry,Path=entry.Path,
                Blocks=blocks.ToArray(),
                InventoryOnly=true,
                SizeBytes=totalBytes,
                UniqueBytes=uniqueBytes,
                LastUsedUtc=latest,
                PrimaryWeightPath=primary,
                SharedBlobCount=shared,
                IsDirectory=false,
                Partial=incomplete
            });
        }
        if(parsed.Count==0&&Directory.Exists(blobsDir)&&FileGuard.SafeDirectory(blobsDir)){
            var blobTotals=new ScanTotals();
            foreach(var blob in FastScanner.Walk(blobsDir,blobTotals,token,false,false,DateTime.MinValue,false)){
                if(blob.Directory||blob.Length<10L*1024*1024||!seenPaths.Add(blob.Path))continue;
                string magic=TryDetectWeightMagic(blob.Path);
                if(magic==null)continue;
                result.Items.Add(new AiRadarItem{
                    Platform="Docker Model Runner",
                    Kind="model",
                    Format=magic,
                    Name=blob.Name.Length>16?string.Concat(blob.Name.AsSpan(0,16),"…"):blob.Name,
                    Expected=blob,Path=blob.Path,
                    InventoryOnly=true,
                    SizeBytes=blob.Length,
                    UniqueBytes=blob.Length,
                    LastUsedUtc=blob.Written,
                    PrimaryWeightPath=blob.Path,
                    IsDirectory=false
                });
            }
            RecordTotals(result,"Docker Model Runner",blobTotals);
        }
    }

    static bool TryParseOciManifest(string manifestPath,string blobsSha256Dir,out List<string> blobs){
        blobs=new List<string>();
        try{
            using var file=FileGuard.OpenRegularRead(manifestPath);
            if(file.Stream.Length<=0||file.Stream.Length>512*1024)return false;
            using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=8});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return false;
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool Add(JsonElement obj){
                if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty("digest",out var digest)||
                   digest.ValueKind!=JsonValueKind.String||!IsValidSha256Digest(digest.GetString(),out var blobName))return false;
                string hex=blobName.Substring(7); // strip "sha256-"
                string plain=Path.Combine(blobsSha256Dir,hex);
                unique.Add(File.Exists(plain)?plain:Path.Combine(blobsSha256Dir,blobName));
                return true;
            }
            if(root.TryGetProperty("config",out var cfg)&&!Add(cfg))return false;
            if(!root.TryGetProperty("layers",out var layers)||layers.ValueKind!=JsonValueKind.Array)return false;
            foreach(var layer in layers.EnumerateArray())if(!Add(layer))return false;
            if(unique.Count==0)return false;
            blobs.AddRange(unique);
            return true;
        }catch{return false;}
    }

    static bool IsProjectorFile(string fileName)=>
        fileName.StartsWith("mmproj-",StringComparison.OrdinalIgnoreCase)||
        fileName.StartsWith("mtp-",StringComparison.OrdinalIgnoreCase)||
        (fileName.EndsWith(".gguf",StringComparison.OrdinalIgnoreCase)&&
         fileName.Contains("mmproj",StringComparison.OrdinalIgnoreCase));

    static bool IsOnnxDataFile(string fileName)=>
        fileName.EndsWith(".onnx.data",StringComparison.OrdinalIgnoreCase)||
        fileName.EndsWith(".onnx_data",StringComparison.OrdinalIgnoreCase);

    static readonly string[] PartialSuffixes=[".part",".download",".tmp",".incomplete"];
    static bool IsPartialWeightDownload(string fileName){
        foreach(string suffix in PartialSuffixes){
            if(!fileName.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))continue;
            string inner=fileName.Substring(0,fileName.Length-suffix.Length);
            if(IsOnnxDataFile(inner))return true;
            string innerExt=Path.GetExtension(inner);
            if(ModelExtensions.Contains(innerExt))return true;
        }
        return false;
    }

    static string ComfyComponent(string root,string path){
        foreach(var part in Path.GetRelativePath(root,path).Split(Path.DirectorySeparatorChar)){
            string key=part.ToLowerInvariant();
            if(key is "checkpoints" or "loras" or "lora" or "vae" or "controlnet" or "clip" or "embeddings" or "unet" or "diffusion_models" or "text_encoders" or "stable-diffusion" or "esrgan")return key;
        }
        return null;
    }

    static void ScanWeightDirectory(string root,string platform,HashSet<string> allowedExtensions,long minBytes,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token,bool skipComfyOutput=false,string[] protectedComfyOutputs=null,bool inventoryOnly=false){
        if(!FileGuard.SafeDirectory(root)){result.Skipped++;return;}
        var totals=new ScanTotals();
        var allowed=allowedExtensions.GetAlternateLookup<ReadOnlySpan<char>>();
        var byDir=new Dictionary<string,List<ScanEntry>>(StringComparer.OrdinalIgnoreCase);
        string lastDir=null;
        List<ScanEntry> lastList=null;
        foreach(var item in FastScanner.Walk(root,totals,token,false,false,DateTime.MinValue,false,includeCloud:true)){
            token.ThrowIfCancellationRequested();
            if(item.Directory)continue;
            if((skipComfyOutput||protectedComfyOutputs!=null)&&IsProtectedComfyOutput(item.Path,protectedComfyOutputs))continue;
            int sep=item.Path.LastIndexOf('\\');
            ReadOnlySpan<char> dirSpan=sep>0?(sep==2?item.Path.AsSpan(0,3):item.Path.AsSpan(0,sep)):root.AsSpan();
            if(lastDir!=null&&dirSpan.Equals(lastDir.AsSpan(),StringComparison.OrdinalIgnoreCase)){
                lastList.Add(item);
            }else{
                string dir=sep>0?(sep==2?item.Path.Substring(0,3):item.Path.Substring(0,sep)):root;
                if(!byDir.TryGetValue(dir,out var list))byDir[dir]=list=new List<ScanEntry>();
                list.Add(item);
                lastDir=dir;
                lastList=list;
            }
        }
        foreach(var (_,files) in byDir){
            token.ThrowIfCancellationRequested();
            Dictionary<(string Base,string Ext),(int Total,List<(int Idx,ScanEntry Entry)> Shards)> shardGroups=null;
            List<ScanEntry> projectors=null, onnxFiles=null, partialDownloads=null;
            var standalone=new List<(ScanEntry Entry,string Format)>(files.Count);

            foreach(var item in files){
                if(IsPartialWeightDownload(item.Name)){
                    if(item.LogicalBytes>=minBytes)(partialDownloads??=new()).Add(item);
                    continue;
                }
                if(IsProjectorFile(item.Name)&&allowedExtensions.Contains(".gguf")){
                    (projectors??=new()).Add(item);
                    continue;
                }
                var m=item.Name.Contains("-of-",StringComparison.OrdinalIgnoreCase)?ShardRegex.Match(item.Name):Match.Empty;
                if(m.Success&&allowedExtensions.Contains(m.Groups["ext"].Value)){
                    string baseName=m.Groups["base"].Value;
                    string shardExt=m.Groups["ext"].Value.ToLowerInvariant();
                    int idx=int.Parse(m.Groups["idx"].Value,System.Globalization.CultureInfo.InvariantCulture);
                    int total=int.Parse(m.Groups["total"].Value,System.Globalization.CultureInfo.InvariantCulture);
                    var key=(baseName.ToLowerInvariant(),shardExt);
                    shardGroups??=new();
                    if(!shardGroups.TryGetValue(key,out var grp))shardGroups[key]=grp=(total,new List<(int,ScanEntry)>());
                    grp.Shards.Add((idx,item));
                    continue;
                }
                if(item.Name.EndsWith(".onnx",StringComparison.OrdinalIgnoreCase)&&allowedExtensions.Contains(".onnx")){
                    (onnxFiles??=new()).Add(item);
                    continue;
                }
                if(IsOnnxDataFile(item.Name)||item.Name.EndsWith(".index.json",StringComparison.OrdinalIgnoreCase))
                    continue;
                string format=null;
                ReadOnlySpan<char> extSpan=Path.GetExtension(item.Name.AsSpan());
                if(!extSpan.IsEmpty){
                    string knownFormat=extSpan.Equals(".gguf",StringComparison.OrdinalIgnoreCase)?"gguf":
                        extSpan.Equals(".safetensors",StringComparison.OrdinalIgnoreCase)?"safetensors":
                        extSpan.Equals(".bin",StringComparison.OrdinalIgnoreCase)?"bin":
                        extSpan.Equals(".pt",StringComparison.OrdinalIgnoreCase)?"pt":
                        extSpan.Equals(".pth",StringComparison.OrdinalIgnoreCase)?"pth":
                        extSpan.Equals(".ckpt",StringComparison.OrdinalIgnoreCase)?"ckpt":
                        extSpan.Equals(".basalt",StringComparison.OrdinalIgnoreCase)?"basalt":
                        extSpan.Equals(".litertlm",StringComparison.OrdinalIgnoreCase)?"litertlm":
                        extSpan.Equals(".task",StringComparison.OrdinalIgnoreCase)?"task":null;
                    if(knownFormat!=null&&allowed.Contains(extSpan)){
                        if(knownFormat=="bin"){
                            if(item.LogicalBytes>100L*1024*1024)format="bin";
                            else if(item.LogicalBytes>=minBytes&&!item.CloudOnly)format=TryDetectWeightMagic(item.Path);
                        }else if(item.LogicalBytes>=minBytes){
                            format=knownFormat;
                        }
                    }else if(knownFormat==null){
                        if(allowed.Contains(extSpan)&&item.LogicalBytes>=minBytes)
                            format=extSpan[1..].ToString().ToLowerInvariant();
                    }
                }else if(item.LogicalBytes>=minBytes&&!item.CloudOnly){
                    format=TryDetectWeightMagic(item.Path);
                }
                if(format!=null)standalone.Add((item,format));
            }

            // Count primary GGUF models in this directory to decide exclusive vs shared mmproj ownership.
            int ggufModels=(shardGroups?.Keys.Count(k=>k.Ext==".gguf")??0)+standalone.Count(s=>s.Format=="gguf");
            bool attachProjectors=!inventoryOnly&&ggufModels==1&&projectors is {Count:>0};
            var consumed=(shardGroups!=null||onnxFiles!=null||projectors!=null||partialDownloads!=null)
                ?new HashSet<string>(StringComparer.OrdinalIgnoreCase):null;

            void AddBundle(ScanEntry primary,List<ScanEntry> companions,string format,string displayName,bool isComponent=false,bool forceReadOnly=false){
                if(companions is {Count:>0}){
                    if(seenPaths.Contains(primary.Path))return;
                    foreach(var f in companions)if(seenPaths.Contains(f.Path))return;
                    seenPaths.Add(primary.Path);
                }else if(!seenPaths.Add(primary.Path))return;
                consumed?.Add(primary.Path);
                long diskBytes=primary.Length,logicalBytes=primary.LogicalBytes;
                DateTime latest=primary.Written;
                bool anyCloud=primary.CloudOnly;
                if(companions is {Count:>0}){
                    foreach(var f in companions){
                        seenPaths.Add(f.Path);
                        consumed?.Add(f.Path);
                        diskBytes+=f.Length;
                        logicalBytes+=f.LogicalBytes;
                        if(f.Written>latest)latest=f.Written;
                        if(f.CloudOnly)anyCloud=true;
                    }
                }
                if(logicalBytes<minBytes)return;
                result.Items.Add(new AiRadarItem{
                    Platform=platform,
                    ComponentFolder=platform is "ComfyUI" or "Stable Diffusion WebUI"?ComfyComponent(root,primary.Path):null,
                    Kind=isComponent?"component":"model",
                    InventoryOnly=inventoryOnly||forceReadOnly,
                    Format=format,
                    Name=displayName,
                    Expected=primary,Path=primary.Path,
                    Blocks=companions is {Count:>0}?companions.ToArray():[],
                    LogicalBytesOverride=anyCloud?logicalBytes:null,
                    Unverified=anyCloud,
                    SizeBytes=diskBytes,
                    UniqueBytes=diskBytes,
                    LastUsedUtc=latest,
                    PrimaryWeightPath=primary.Path,
                    IsDirectory=false
                });
            }

            // 1. Sharded GGUF & Safetensors bundles (plus .index.json and exclusive mmproj)
            if(shardGroups!=null)
            foreach(var ((_,shardExt),(total,shards)) in shardGroups){
                shards.Sort((a,b)=>a.Idx.CompareTo(b.Idx));
                var ordered=shards.Select(s=>s.Entry).ToList();
                var primary=ordered[0];
                var companions=ordered.Skip(1).ToList();
                var firstMatch=ShardRegex.Match(primary.Name);
                string rawBase=firstMatch.Groups["base"].Value;
                int totalWidth=firstMatch.Groups["total"].Value.Length;
                if(shardExt is ".safetensors" or ".bin"){
                    var indexFile=files.FirstOrDefault(f=>
                        f.Name.Equals(rawBase+shardExt+".index.json",StringComparison.OrdinalIgnoreCase)||
                        (shardExt==".safetensors"&&shardGroups.Keys.Count(k=>k.Ext==".safetensors")==1&&f.Name.Equals("model.safetensors.index.json",StringComparison.OrdinalIgnoreCase)));
                    if(indexFile!=null&&!consumed.Contains(indexFile.Path))companions.Add(indexFile);
                }
                bool withMmproj=attachProjectors&&shardExt==".gguf";
                if(withMmproj)companions.AddRange(projectors);
                string shardTag=ordered.Count==total?$"{ordered.Count} shards":$"{ordered.Count}/{total} shards";
                string label=$"{rawBase}{shardExt} ({shardTag}{(withMmproj?" + mmproj":"")})";
                bool complete=ordered.Count==total&&shards.Select((s,i)=>{
                    var sm=ShardRegex.Match(s.Entry.Name);
                    return s.Idx==i+1&&
                        sm.Groups["total"].Value.Length==totalWidth&&
                        int.Parse(sm.Groups["total"].Value,System.Globalization.CultureInfo.InvariantCulture)==total;
                }).All(ok=>ok);
                AddBundle(primary,companions,shardExt.TrimStart('.'),label,forceReadOnly:!complete);
            }

            // 2. ONNX models + external weight data (.onnx.data / .onnx_data / <stem>.data)
            // Match sidecars by exact graph name. Even a single graph does not own every data file.
            if(onnxFiles!=null){
                var weights = files.Where(f=>IsOnnxDataFile(f.Name)||
                    f.Name.EndsWith(".data",StringComparison.OrdinalIgnoreCase)).ToLookup(f=>f.Name,StringComparer.OrdinalIgnoreCase);
                foreach(var onnx in onnxFiles){
                    token.ThrowIfCancellationRequested();
                    string stem=Path.GetFileNameWithoutExtension(onnx.Name);
                    var dataFiles=new List<ScanEntry>();
                    foreach(string name in new[]{onnx.Name+".data",stem+".onnx_data",stem+".data"})
                        foreach(var f in weights[name])if(!consumed.Contains(f.Path))dataFiles.Add(f);
                    long combinedLogical=onnx.LogicalBytes+dataFiles.Sum(d=>d.LogicalBytes);
                    if(combinedLogical<minBytes)continue;
                    string label=dataFiles.Count>0?$"{onnx.Name} (+ data)":onnx.Name;
                    AddBundle(onnx,dataFiles,"onnx",label);
                }
            }

            // 3. Standalone weights (+ exclusive mmproj for single GGUF in directory)
            foreach(var (entry,format) in standalone){
                bool withMmproj=attachProjectors&&format=="gguf";
                var companions=withMmproj?projectors:null;
                string label=withMmproj?$"{entry.Name} (+ mmproj)":entry.Name;
                AddBundle(entry,companions,format,label);
            }

            // 4. Remaining projectors are listed as standalone components so deleting one GGUF never removes a shared projector.
            if(!attachProjectors&&projectors!=null){
                foreach(var proj in projectors){
                    if(consumed.Contains(proj.Path))continue;
                    AddBundle(proj,null,"gguf",proj.Name,isComponent:true);
                }
            }

            // 5. Interrupted weight downloads (*.gguf.part, *.safetensors.download, etc.)
            if(partialDownloads!=null)
            foreach(var part in partialDownloads){
                if(consumed.Contains(part.Path)||!seenPaths.Add(part.Path))continue;
                result.Items.Add(new AiRadarItem{
                    Platform=platform,
                    Kind="incomplete",
                    Format="partial-download",
                    Name=part.Name,
                    Expected=part,Path=part.Path,
                    InventoryOnly=inventoryOnly,
                    Unverified=part.CloudOnly,
                    SizeBytes=part.Length,
                    UniqueBytes=part.Length,
                    LastUsedUtc=part.Written,
                    IsDirectory=false
                });
            }
        }
        RecordTotals(result,platform,totals);
    }

    static void ScanCacheDir(string path,string platform,string displayName,AiRadarResult result,HashSet<string> seenPaths,CancellationToken token,string formatOverride=null,string[] protectedComfyOutputs=null){
        if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return;
        string normalized=FileGuard.StripExtendedPrefix(FileGuard.NormalizePath(path)).TrimEnd('\\');
        if(IsProtectedComfyOutput(normalized,protectedComfyOutputs)){result.Skipped++;return;}
        if(!FileGuard.SafeDirectory(normalized)){result.Skipped++;return;}
        if(!seenPaths.Add(normalized))return;
        ScanEntry rootExpected;
        try{rootExpected=FileGuard.Capture(normalized,true);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){result.Skipped++;return;}
        var totals=new ScanTotals();
        long totalBytes=0;
        var fileEntries=new List<ScanEntry>();
        var dirEntries=new List<ScanEntry>();
        bool allHaveIds=true;
        DateTime latest=DateTime.MinValue;
        foreach(var item in FastScanner.Walk(normalized,totals,token,false,false,DateTime.MinValue,true)){
            if(!item.HasIdentity)allHaveIds=false;
            if(item.Directory){
                dirEntries.Add(item);
                continue;
            }
            fileEntries.Add(item);
            totalBytes+=item.Length;
            if(item.Written>latest)latest=item.Written;
        }
        RecordTotals(result,platform,totals);
        if(fileEntries.Count==0||totalBytes<=0)return;
        bool clean=allHaveIds&&totals.FirstError==null&&!totals.RootUnavailable&&totals.Errors==0&&totals.Skipped==0&&totals.CloudOnly==0;
        string digest=null;
        List<(string Path,string Key,long Length)> cached=null;
        if(clean){
            digest=ComputeDirectoryDigest(fileEntries,dirEntries,Array.Empty<ScanEntry>(),token);
            cached=new List<(string,string,long)>(fileEntries.Count);
            foreach(var f in fileEntries)cached.Add((f.Path,f.Id.Key,f.Length));
        }
        result.Items.Add(new AiRadarItem{
            Platform=platform,
            Kind="cache",
            Format=formatOverride??"cache",
            Name=displayName,
            Expected=rootExpected,Path=normalized,
            SizeBytes=totalBytes,
            UniqueBytes=totalBytes,
            LastUsedUtc=latest==DateTime.MinValue?DateTime.UtcNow:latest,
            IsDirectory=true,
            DirectoryDigest=digest,
            CachedFileEntries=cached,
            Unverified=!clean
        });
    }
}
