using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio;
internal sealed class HistoryFile<T>(string dir,string name,JsonSerializerOptions options=null) {
    internal Dictionary<string,T> Load(){
        if(!Directory.Exists(dir))return new();
        using var guard=FileGuard.LockSettings(dir);
        if(!Directory.Exists(dir))return new();
        FileGuard.ValidateSettingsDirectory(dir);
        using var f=AppSettings.OpenExisting(Path.Combine(dir,name),false);
        if(f==null)return new();
        FileGuard.ValidateSettingsFile(f);
        if(f.Stream.Length>1048576)throw new InvalidDataException();
        var entries=JsonSerializer.Deserialize<Dictionary<string,T>>(f.Stream,options??LegacyJson.Options);
        if(entries==null||entries.Any(pair=>string.IsNullOrWhiteSpace(pair.Key)||pair.Value is null))
            throw new InvalidDataException();
        return entries;
    }
    internal void Save(Dictionary<string,T> entries){
        var json=JsonSerializer.Serialize(entries,options);
        if(Encoding.UTF8.GetByteCount(json)>1048576)throw new InvalidDataException();
        using var guard=FileGuard.LockSettings(dir);
        using var parent=FileGuard.HoldDirectory(Path.GetDirectoryName(dir));
        FileGuard.CreateSettingsDirectory(dir);
        using var held=FileGuard.HoldDirectory(dir);
        FileGuard.ValidateSettingsDirectory(dir);
        var path=Path.Combine(dir,name);
        using var old=AppSettings.OpenExisting(path,true);
        if(old!=null)FileGuard.ValidateSettingsFile(old);
        AppSettings.WriteText(path,json,new UTF8Encoding(false,true),old,true);
    }
}
