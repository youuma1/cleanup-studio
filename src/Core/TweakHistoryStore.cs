using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio;
internal record Tweak(string Id,string Key,string Name,object Target,bool Privacy=false);
internal sealed partial class TweakHistoryStore(string local,string prefix="") {
    const string Explorer=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string Content=@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    internal static readonly IReadOnlyList<Tweak> Catalog=Array.AsReadOnly<Tweak>([
        new("extensions",Explorer,"HideFileExt",0),
        new("hidden",Explorer,"Hidden",1),
        new("classic",@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32","",""),
        new("web",@"Software\Policies\Microsoft\Windows\Explorer","DisableSearchBoxSuggestions",1,true),
        new("animations",@"Control Panel\Desktop\WindowMetrics","MinAnimate","0"),
        new("start",Explorer,"Start_IrisRecommendations",0,true),
        new("suggestions",Content,"SystemPaneSuggestionsEnabled",0,true),
        new("settings",Content,"SubscribedContent-338393Enabled",0,true),
        new("lock",Content,"RotatingLockScreenOverlayEnabled",0,true),
        new("ads",@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo","Enabled",0,true)
    ]);
    record State(RegistryValueKind Kind,string Json);
    record Saved(State Before,int MissingLevels,DateTime Utc);
    readonly string dir=AppSettings.AppDataDirectory(local);
    static State Value(RegistryValueKind kind,object data)=>new(kind,JsonSerializer.Serialize(data));
    static State Target(Tweak t)=>Value(t.Target is int?RegistryValueKind.DWord:RegistryValueKind.String,t.Target);
    static object Decode(State value)=>JsonSerializer.Deserialize(value.Json,value.Kind switch {
        RegistryValueKind.DWord=>typeof(int), RegistryValueKind.QWord=>typeof(long),
        RegistryValueKind.String or RegistryValueKind.ExpandString=>typeof(string),
        RegistryValueKind.MultiString=>typeof(string[]), RegistryValueKind.Binary=>typeof(byte[]),
        _=>throw new InvalidDataException()
    });
    State Current(Tweak t){
        using var key=Registry.CurrentUser.OpenSubKey(prefix+t.Key);
        object data=key?.GetValue(t.Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if(data==null||key==null){
            if(key!=null&&key.GetValueNames().Contains(t.Name,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException();
            return null;
        }
        var state=Value(key.GetValueKind(t.Name),data);
        Decode(state);
        return state;
    }
    HistoryFile<Saved> History=>new(dir,"tweaks.json");
    Dictionary<string,Saved> Load()=>History.Load();
    void Save(Dictionary<string,Saved> entries)=>History.Save(entries);
    internal Dictionary<string,DateTime> Dates()=>Load().ToDictionary(x=>x.Key,x=>x.Value.Utc);
    internal (bool Applied,bool Saved,bool Conflict) Status(Tweak t){
        var current=Current(t);
        var applied=current==Target(t);
        var saved=Load().GetValueOrDefault(t.Id);
        return (applied,saved!=null,saved!=null&&!applied&&current!=saved.Before);
    }
    internal void RestoreLegacy(string id){
        var t=Catalog.Single(x=>x.Id==id);
        var path=prefix+t.Key;
        var entries=Load();
        var current=Current(t);
        var saved=entries[id];
        if(saved.MissingLevels<0||saved.MissingLevels>RawRegistry.Paths(t.Key).Count())throw new InvalidDataException();
        if(current!=saved.Before){
            if(current!=Target(t))throw new InvalidOperationException();
            using var key=Registry.CurrentUser.OpenSubKey(path,true)??throw new IOException();
            if(Current(t)!=current)throw new InvalidOperationException();
            if(saved.Before==null)key.DeleteValue(t.Name);
            else key.SetValue(t.Name,Decode(saved.Before),saved.Before.Kind);
        }
        if(Current(t)!=saved.Before)throw new IOException();
        for(int i=0;i<saved.MissingLevels&&path.Length>prefix.Length;i++){
            using(var key=Registry.CurrentUser.OpenSubKey(path)){
                if(key==null||key.ValueCount!=0||key.SubKeyCount!=0)break;
            }
            Registry.CurrentUser.DeleteSubKey(path,false);
            path=Path.GetDirectoryName(path)??"";
        }
        entries.Remove(id);
        Save(entries);
    }
}
