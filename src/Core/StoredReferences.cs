using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CleanupStudio;

internal static class StoredReferences {
    internal record Row(string kind,int index,string state,string token,bool removable);
    static string Name(string kind)=>kind switch{
        "github"=>"github-tracked.json",
        "venv"=>"venv-roots.json",
        _=>throw new FormatException()
    };
    static JsonElement Read(FileGuard.VerifiedRead file){
        if(file==null)return JsonSerializer.SerializeToElement(Array.Empty<string>());
        FileGuard.ValidateSettingsFile(file);
        if(file.Stream.Length>262144)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(file.Stream,new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
        if(doc.RootElement.ValueKind!=JsonValueKind.Array||doc.RootElement.GetArrayLength()>1000)throw new InvalidDataException();
        return doc.RootElement.Clone();
    }
    static string RootState(string path){
        if(!FileGuard.IsAbsoluteDrivePath(path)||!LeftoverScanner.IsFixedReadyDrive(path))return "unavailable";
        try{using var held=FileGuard.HoldDirectory(path,reportPathErrors:true);return "valid";}
        catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode is 2 or 3){return "missing";}
        catch(DirectoryNotFoundException){return "missing";}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){return "unavailable";}
    }
    static string Repo(JsonElement entry){
        if(entry.ValueKind==JsonValueKind.Object)
            foreach(var p in entry.EnumerateObject())
                if(p.Name.Equals("Repo",StringComparison.OrdinalIgnoreCase)&&p.Value.ValueKind==JsonValueKind.String)return p.Value.GetString();
        return null;
    }
    static string Token(JsonElement doc)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(doc.GetRawText())));
    static Row[] Rows(JsonElement doc,string kind){
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string token=Token(doc);
        return doc.EnumerateArray().Select((x,i)=>{
            string state;
            if(kind=="github")state=UpdateProviderCatalog.IsValidGitHubRepo(Repo(x))?"valid":"corrupt";
            else{
                string path=x.ValueKind==JsonValueKind.String?x.GetString():null;
                state=RootState(path);
                if(path!=null&&!seen.Add(FileGuard.StripExtendedPrefix(path).TrimEnd('\\')))state="duplicate";
            }
            return new Row(kind,i,state,token,state=="missing"||kind=="github"&&state=="corrupt");
        }).Where(x=>x.state!="valid").ToArray();
    }
    internal static Row[] Inspect(string directory,string kind){
        using var file=AppSettings.OpenExisting(Path.Combine(directory,Name(kind)),false);
        return Rows(Read(file),kind);
    }
    internal static bool Remove(string directory,Row expected){
        using var guard=FileGuard.LockSettings(directory);
        string path=Path.Combine(directory,Name(expected.kind));
        using var file=AppSettings.OpenExisting(path,true);
        if(file==null)return false;
        var doc=Read(file);
        if(Token(doc)!=expected.token||!Rows(doc,expected.kind).Any(r=>r==expected&&r.removable))return false;
        var kept=doc.EnumerateArray().Where((_,i)=>i!=expected.index);
        AppSettings.WriteText(path,JsonSerializer.Serialize(kept),new UTF8Encoding(false),file,true);
        return true;
    }
    internal static string[] ExportRoots(string directory){
        using var file=AppSettings.OpenExisting(Path.Combine(directory,Name("venv")),false);
        return Read(file).EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Select(x=>x.GetString()).Take(64).ToArray();
    }
    internal static void RememberRoot(string directory,string path){
        if(RootState(path)!="valid")return;
        using var guard=FileGuard.LockSettings(directory);
        FileGuard.CreateSettingsDirectory(directory);
        string filePath=Path.Combine(directory,Name("venv"));
        using var file=AppSettings.OpenExisting(filePath,true);
        var doc=Read(file);
        if(doc.GetArrayLength()>=64||doc.EnumerateArray().Any(x=>x.ValueKind==JsonValueKind.String&&
            string.Equals(x.GetString()?.TrimEnd('\\'),path.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)))return;
        AppSettings.WriteText(filePath,JsonSerializer.Serialize(doc.EnumerateArray().Append(JsonSerializer.SerializeToElement(path))),Encoding.UTF8,file,true);
    }
}
