using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio;
internal enum TweakScope { Hkcu, ReadOnlyDiagnostic }
internal enum TweakCategory { Explorer, Taskbar, Input, Privacy }
internal enum RefreshHint { None, ExplorerRefresh, SignOut }
internal sealed record WindowsBuild(int Build,int Ubr) {
    internal static WindowsBuild Current(){
        using var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return new(Environment.OSVersion.Version.Build,(int)(key?.GetValue("UBR")??-1));
    }
}
internal sealed record RegistryTarget(string SubKey,string ValueName,RegistryValueKind ValueKind,ImmutableArray<byte> TargetBytes,int ClearMask=0);
internal sealed record Definition(string Id,TweakCategory Category,RefreshHint Refresh,ImmutableArray<RegistryTarget> Targets,
    bool Windows11Only=false,TweakScope Scope=TweakScope.Hkcu,int Revision=1){
    internal string TitleKey=>Id;
    internal string HintKey=>Scope==TweakScope.Hkcu?Refresh.ToString():"Policy only";
    internal bool Compatible(int build)=>build>=26100||(!Windows11Only&&build==19045);
}
internal static class TweakCatalog {
    const string Advanced=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    internal const string Policies=@"Software\Policies\Microsoft\Windows\";
    const string Explorer=Policies+"Explorer", Cloud=Policies+"CloudContent", Mouse=@"Control Panel\Mouse";
    static RegistryTarget D(string name,int value=1,string path=Advanced)=>new(path,name,RegistryValueKind.DWord,[..BitConverter.GetBytes(value)]);
    static RegistryTarget Zero(string name)=>new(Mouse,name,RegistryValueKind.String,[..Encoding.Unicode.GetBytes("0\0")]);
    static Definition Policy(string id,string name,string path=Policies+"WindowsAI")=>
        new(id,TweakCategory.Privacy,RefreshHint.None,[new(path,name,RegistryValueKind.DWord,[])],true,TweakScope.ReadOnlyDiagnostic);
    internal static readonly ImmutableArray<Definition> All=[
        new("extensions",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("HideFileExt",0)]),
        new("hidden",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("Hidden")]),
        new("explorer.launchToPc",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("LaunchTo")]),
        new("explorer.searchHistory",TweakCategory.Explorer,RefreshHint.SignOut,[D("DisableSearchBoxSuggestions",1,Explorer)]),
        new("taskbar.endTask",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarEndTask",1,Advanced+@"\TaskbarDeveloperSettings")],true),
        new("taskbar.alignLeft",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarAl",0)],true),
        new("taskbar.lastActiveClick",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("LastActiveClick")]),
        new("ux.disableShake",TweakCategory.Taskbar,RefreshHint.SignOut,[D("DisallowShaking")]),
        new("input.noMouseAccel",TweakCategory.Input,RefreshHint.SignOut,[Zero("MouseSpeed"),Zero("MouseThreshold1"),Zero("MouseThreshold2")]),
        new("input.noStickyKeysPrompt",TweakCategory.Input,RefreshHint.SignOut,
            [new(@"Control Panel\Accessibility\StickyKeys","Flags",RegistryValueKind.String,[],4)]),
        new("start.section",TweakCategory.Privacy,RefreshHint.SignOut,[D("HideRecommendedSection",1,Explorer)],true),
        new("start.sites",TweakCategory.Privacy,RefreshHint.SignOut,[D("HideRecommendedPersonalizedSites",1,Explorer)],true),
        new("spotlight.thirdParty",TweakCategory.Privacy,RefreshHint.SignOut,[D("DisableThirdPartySuggestions",1,Cloud)]),
        new("privacy.tailored",TweakCategory.Privacy,RefreshHint.SignOut,[D("DisableTailoredExperiencesWithDiagnosticData",1,Cloud)]),
        Policy("ai.recall","DisableAIDataAnalysis"),Policy("ai.clickToDo","DisableClickToDo"),
        Policy("ai.copilot","TurnOffWindowsCopilot",Policies+"WindowsCopilot")
    ];
    internal static Definition Active(string id)=>All.Single(x=>x.Id==id&&x.Scope==TweakScope.Hkcu);
    internal static string[] Validate(string[] ids){
        if(ids is not {Length:>0 and <=64}||ids.Distinct().Count()!=ids.Length)throw new FormatException();
        foreach(var id in ids)Active(id);
        return ids;
    }
    internal static string Export(string[] ids)=>JsonSerializer.Serialize(new {schema=1,catalog=1,ids=Validate(ids)});
    internal static string[] Import(string json){
        if(json==null||Encoding.UTF8.GetByteCount(json)>32768)throw new InvalidDataException();
        using var doc=JsonDocument.Parse(json,new(){MaxDepth=2,AllowDuplicateProperties=false});
        var p=doc.RootElement;
        if(p.ValueKind!=JsonValueKind.Object||p.EnumerateObject().Count()!=3||
            !p.TryGetProperty("schema",out var s)||s.GetInt32()!=1||!p.TryGetProperty("catalog",out var c)||c.GetInt32()!=1||
            !p.TryGetProperty("ids",out var ids)||ids.GetArrayLength()>64)throw new FormatException();
        return Validate(ids.EnumerateArray().Select(i=>i.GetString()).ToArray());
    }
}
