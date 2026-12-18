using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio;
// v1.4 writer retained only for disposable test hives.
internal sealed class LegacyFixture(string local,string prefix) {
    static IReadOnlyList<Tweak> Catalog=>TweakHistoryStore.Catalog;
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
        if(data==null){
            if(key!=null&&key.GetValueNames().Contains(t.Name,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException();
            return null;
        }
        var state=Value(key.GetValueKind(t.Name),data);
        Decode(state);
        return state;
    }
    int Missing(Tweak t){
        string path=t.Key;
        int n=0;
        while(!string.IsNullOrEmpty(path)){
            using var k=Registry.CurrentUser.OpenSubKey(prefix+path);
            if(k!=null)break;
            n++;
            path=Path.GetDirectoryName(path);
        }
        return n;
    }
    HistoryFile<Saved> History=>new(dir,"tweaks.json");
    Dictionary<string,Saved> Load()=>History.Load();
    void Save(Dictionary<string,Saved> entries)=>History.Save(entries);
    internal void Seed(string id){
        if(prefix.Length<20)throw new InvalidOperationException();
        var t=Catalog.Single(x=>x.Id==id);
        var path=prefix+t.Key;
        var entries=Load();
        var current=Current(t);
        if(current==Target(t))return;
        if(entries.TryGetValue(id,out var prior)&&current!=prior.Before)throw new InvalidOperationException();
        // Share ownership of newly created parents so individual undos work in any order.
        int missing=Missing(t);
        foreach(var sibling in Catalog){
            if(!entries.TryGetValue(sibling.Id,out var other))continue;
            string parent=sibling.Key;
            for(int i=0;i<other.MissingLevels && !string.IsNullOrEmpty(parent);i++){
                if(t.Key==parent || t.Key.StartsWith(parent+@"\",StringComparison.OrdinalIgnoreCase)){
                    missing=Math.Max(missing,1+t.Key[parent.Length..].Count(c=>c=='\\'));
                    break;
                }
                parent=Path.GetDirectoryName(parent);
            }
        }
        entries.TryAdd(id,new(current,missing,DateTime.UtcNow));
        Save(entries);
        if(Current(t)!=current)throw new InvalidOperationException();
        using var key=Registry.CurrentUser.CreateSubKey(path);
        key.SetValue(t.Name,t.Target,Target(t).Kind);
        if(Current(t)!=Target(t))throw new IOException();
    }
}
