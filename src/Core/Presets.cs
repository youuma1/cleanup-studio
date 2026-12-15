using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CleanupStudio;

internal sealed partial class Exclusions {
    const int PresetLimit=128*1024;
    static bool PortableMask(string mask)=>mask is {Length:>=3 and <=18}&&mask.StartsWith("*.",StringComparison.Ordinal)
        &&mask.Skip(2).All(char.IsAsciiLetterOrDigit)&&!ProtectedPaths.IsVirtualDiskPath(mask);

    static void CheckPresetPath(string path){
        if(!Path.IsPathFullyQualified(path)||!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||
            path.AsSpan(2).Contains(':')||ProtectedPaths.IsInProtectedVirtualDiskRoot(path))throw new InvalidDataException();
    }

    internal void ExportPreset(string path,AppSettings.SettingsData prefs){
        CheckPresetPath(path);
        if(State!=ExclusionStorageState.Ready)throw new IOException();
        var masks=TypedRules.Where(r=>r.Kind==ExclusionKind.Mask&&r.Path.StartsWith(profile,StringComparison.OrdinalIgnoreCase))
            .Select(r=>r.Path[profile.Length..]).Where(PortableMask).ToArray();
        var data=JsonSerializer.SerializeToUtf8Bytes(new {version=1,theme=prefs.ThemeMode,language=prefs.Language??"auto",hidePhotos=prefs.HidePhotos,masks});
        if(data.Length>PresetLimit)throw new InvalidDataException();
        using var parent=FileGuard.HoldDirectory(Path.GetDirectoryName(path));
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        output.Write(data);
        output.Flush(true);
    }

    internal AppSettings.SettingsData ImportPreset(string path,AppSettings.SettingsData prefs){
        CheckPresetPath(path);
        if(State!=ExclusionStorageState.Ready)throw new IOException();
        using var input=FileGuard.OpenRegularRead(path);
        if(input.Stream.Length is <2 or >PresetLimit)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(input.Stream,new JsonDocumentOptions{MaxDepth=3});
        var obj=doc.RootElement;
        if(obj.EnumerateObject().Count()!=5||obj.GetProperty("version").GetInt32()!=1)throw new InvalidDataException();
        var updated=AppSettings.Normalize(prefs);
        updated.ThemeMode=obj.GetProperty("theme").GetString();
        updated.Language=obj.GetProperty("language").GetString();
        updated.HidePhotos=obj.GetProperty("hidePhotos").GetBoolean();
        var masks=obj.GetProperty("masks");
        if(updated.ThemeMode is not ("System" or "Light" or "Dark" or "Midnight" or "Graphite" or "AMOLED")||
            !L.Valid(updated.Language)||masks.GetArrayLength()>2000)throw new InvalidDataException();
        var before=TypedRules;
        var merged=before.ToList();
        var seen=Rules.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var element in masks.EnumerateArray()){
            var mask=element.GetString();
            if(!PortableMask(mask))throw new InvalidDataException();
            if(seen.Add(profile+mask))merged.Add(CreateRule(profile+mask,ExclusionKind.Mask));
        }
        // Both stores publish atomically under the same recursive settings mutex.
        using var guard=FileGuard.LockSettings(folder);
        bool changed=merged.Count!=before.Length;
        if(changed)SaveRules(merged);
        try {AppSettings.Save(local,updated);}
        catch {if(changed)SaveRules(before);throw;}
        return updated;
    }
}
