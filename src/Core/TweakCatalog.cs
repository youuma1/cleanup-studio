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
    bool Windows11Only=false,TweakScope Scope=TweakScope.Hkcu,int Revision=1,int MinBuild=22000){
    internal string TitleKey=>Id;
    internal string HintKey=>Scope==TweakScope.Hkcu?Refresh.ToString():"Policy only";
    internal bool Compatible(int build)=>Windows11Only?build>=MinBuild:build>=19044;
}
internal static class TweakCatalog {
    const string Advanced=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string ExplorerKey=@"Software\Microsoft\Windows\CurrentVersion\Explorer";
    const string CabinetState=ExplorerKey+@"\CabinetState";
    const string SearchKey=@"Software\Microsoft\Windows\CurrentVersion\Search";
    const string Desktop=@"Control Panel\Desktop";
    const string WindowMetrics=Desktop+@"\WindowMetrics";
    const string ClassicMenu=@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32";
    const string BlockedExt=@"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    const string Personalize=@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    const string GameConfig=@"System\GameConfigStore";
    const string GameDvr=@"Software\Microsoft\Windows\CurrentVersion\GameDVR";
    const string GameBar=@"Software\Microsoft\GameBar";
    const string KeyboardKey=@"Control Panel\Keyboard";
    const string Advertising=@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo";
    const string Content=@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    const string SiufRules=@"Software\Microsoft\Siuf\Rules";
    const string Engagement=@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement";
    const string SearchSettings=@"Software\Microsoft\Windows\CurrentVersion\SearchSettings";
    internal const string Policies=@"Software\Policies\Microsoft\Windows\";
    const string Explorer=Policies+"Explorer", Cloud=Policies+"CloudContent", Mouse=@"Control Panel\Mouse";
    static RegistryTarget D(string name,int value=1,string path=Advanced)=>new(path,name,RegistryValueKind.DWord,[..BitConverter.GetBytes(value)]);
    static RegistryTarget S(string name,string value,string path=Desktop)=>new(path,name,RegistryValueKind.String,[..Encoding.Unicode.GetBytes(value+"\0")]);
    static RegistryTarget Zero(string name)=>new(Mouse,name,RegistryValueKind.String,[..Encoding.Unicode.GetBytes("0\0")]);
    static Definition Policy(string id,string name,string path=Policies+"WindowsAI")=>
        new(id,TweakCategory.Privacy,RefreshHint.None,[new(path,name,RegistryValueKind.DWord,[])],true,TweakScope.ReadOnlyDiagnostic);
    internal static readonly ImmutableArray<Definition> All=[
        new("extensions",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("HideFileExt",0)]),
        new("hidden",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("Hidden")]),
        new("explorer.launchToPc",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("LaunchTo")]),
        new("explorer.searchHistory",TweakCategory.Explorer,RefreshHint.SignOut,[D("DisableSearchBoxSuggestions",1,Explorer)]),
        new("explorer.classicMenu",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[S("","",ClassicMenu)],true),
        new("explorer.compactMode",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("UseCompactMode")],true),
        new("explorer.fullPath",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("FullPath",1,CabinetState)]),
        new("explorer.noSyncAds",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("ShowSyncProviderNotifications",0)]),
        new("explorer.noRecentFiles",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("ShowRecent",0,ExplorerKey),D("ShowFrequent",0,ExplorerKey)]),
        new("explorer.showEmptyDrives",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("HideDrivesWithNoMedia",0)]),
        new("explorer.noClipchampMenu",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[S("{8AB635EC-1C17-494E-A575-0550187E7485}","",BlockedExt)],true),
        new("explorer.statusBar",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("ShowStatusBar")]),
        new("explorer.noCheckBoxes",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("AutoCheckSelect",0)]),
        new("explorer.separateProcess",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("SeparateProcess")]),
        new("explorer.noSharingWizard",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("SharingWizardOn",0)]),
        new("explorer.expandToCurrent",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("NavPaneExpandToCurrentFolder")]),
        new("explorer.ntfsColor",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("ShowEncryptCompressedColor")]),
        new("explorer.showAllFolders",TweakCategory.Explorer,RefreshHint.ExplorerRefresh,[D("NavPaneShowAllFolders")]),
        new("taskbar.endTask",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarEndTask",1,Advanced+@"\TaskbarDeveloperSettings")],true,MinBuild:22631),
        new("taskbar.alignLeft",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarAl",0)],true),
        new("taskbar.lastActiveClick",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("LastActiveClick")]),
        new("ux.disableShake",TweakCategory.Taskbar,RefreshHint.SignOut,[D("DisallowShaking")]),
        new("taskbar.clockSeconds",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("ShowSecondsInSystemClock")],true,MinBuild:22621),
        new("taskbar.hideTaskView",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("ShowTaskViewButton",0)]),
        new("taskbar.hideSearch",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("SearchboxTaskbarMode",0,SearchKey)]),
        new("taskbar.hideWidgets",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarDa",0)],true),
        new("ux.snappyMenus",TweakCategory.Taskbar,RefreshHint.SignOut,[S("MenuShowDelay","20",Desktop),S("MinAnimate","0",WindowMetrics)]),
        new("ux.disableTransparency",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("EnableTransparency",0,Personalize)]),
        new("ux.bestPerformanceVisuals",TweakCategory.Taskbar,RefreshHint.SignOut,[D("TaskbarAnimations",0),D("ListviewAlphaSelect",0),D("ListviewShadow",0)]),
        new("ux.fastShutdown",TweakCategory.Taskbar,RefreshHint.SignOut,[S("WaitToKillAppTimeout","5000",Desktop),S("HungAppTimeout","2000",Desktop)]),
        new("ux.jpegWallpaperQuality",TweakCategory.Taskbar,RefreshHint.SignOut,[D("JPEGImportQuality",100,Desktop)]),
        new("taskbar.noBadges",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("TaskbarBadges",0)],true),
        new("taskbar.hideCopilotButton",TweakCategory.Taskbar,RefreshHint.ExplorerRefresh,[D("ShowCopilotButton",0)],true),
        new("input.noMouseAccel",TweakCategory.Input,RefreshHint.SignOut,[Zero("MouseSpeed"),Zero("MouseThreshold1"),Zero("MouseThreshold2")]),
        new("input.noStickyKeysPrompt",TweakCategory.Input,RefreshHint.SignOut,
            [new(@"Control Panel\Accessibility\StickyKeys","Flags",RegistryValueKind.String,[],4)]),
        new("gaming.disableGameDvr",TweakCategory.Input,RefreshHint.SignOut,[D("GameDVR_Enabled",0,GameConfig),D("AppCaptureEnabled",0,GameDvr)]),
        new("input.noFilterKeysPrompt",TweakCategory.Input,RefreshHint.SignOut,
            [new(@"Control Panel\Accessibility\Keyboard Response","Flags",RegistryValueKind.String,[],4)]),
        new("gaming.disableFsoGlobal",TweakCategory.Input,RefreshHint.SignOut,[
            D("GameDVR_FSEBehaviorMode",2,GameConfig),
            D("GameDVR_HonorUserFSEBehaviorMode",1,GameConfig),
            D("GameDVR_DXGIHonorFSEWindowsCompatible",1,GameConfig)
        ]),
        new("gaming.hideGameBarTips",TweakCategory.Input,RefreshHint.SignOut,[D("ShowStartupPanel",0,GameBar),D("UseNexusForGameBarEnabled",0,GameBar)]),
        new("input.noToggleKeysPrompt",TweakCategory.Input,RefreshHint.SignOut,
            [new(@"Control Panel\Accessibility\ToggleKeys","Flags",RegistryValueKind.String,[],4)]),
        new("input.printScreenSnip",TweakCategory.Input,RefreshHint.SignOut,[D("PrintScreenKeyForSnippingEnabled",1,KeyboardKey)]),
        new("input.focusScroll",TweakCategory.Input,RefreshHint.SignOut,[D("MouseWheelRouting",0,Desktop)]),
        new("start.section",TweakCategory.Privacy,RefreshHint.SignOut,[D("HideRecommendedSection",1,Explorer)],true),
        new("start.sites",TweakCategory.Privacy,RefreshHint.SignOut,[D("HideRecommendedPersonalizedSites",1,Explorer)],true),
        new("spotlight.thirdParty",TweakCategory.Privacy,RefreshHint.SignOut,[D("DisableThirdPartySuggestions",1,Cloud)]),
        new("privacy.tailored",TweakCategory.Privacy,RefreshHint.SignOut,[D("DisableTailoredExperiencesWithDiagnosticData",1,Cloud)]),
        new("privacy.advertisingId",TweakCategory.Privacy,RefreshHint.SignOut,[D("Enabled",0,Advertising)]),
        new("privacy.noTips",TweakCategory.Privacy,RefreshHint.SignOut,[
            D("SubscribedContent-338389Enabled",0,Content),
            D("SubscribedContent-338393Enabled",0,Content),
            D("SubscribedContent-353694Enabled",0,Content),
            D("SubscribedContent-310093Enabled",0,Content),
            D("SoftLandingEnabled",0,Content)
        ]),
        new("privacy.noLockTips",TweakCategory.Privacy,RefreshHint.SignOut,[
            D("RotatingLockScreenOverlayEnabled",0,Content),
            D("SubscribedContent-338387Enabled",0,Content)
        ]),
        new("privacy.noConsumerFeatures",TweakCategory.Privacy,RefreshHint.SignOut,[
            D("SilentInstalledAppsEnabled",0,Content),
            D("PreInstalledAppsEnabled",0,Content),
            D("OemPreInstalledAppsEnabled",0,Content)
        ]),
        new("privacy.noFeedbackPrompts",TweakCategory.Privacy,RefreshHint.SignOut,[D("NumberOfSIUFInPeriod",0,SiufRules)]),
        new("privacy.noFinishSetupNag",TweakCategory.Privacy,RefreshHint.SignOut,[D("ScoobeSystemSettingEnabled",0,Engagement)]),
        new("privacy.noSearchHighlights",TweakCategory.Privacy,RefreshHint.SignOut,[D("IsDynamicSearchBoxEnabled",0,SearchSettings)]),
        Policy("ai.recall","DisableAIDataAnalysis"),Policy("ai.clickToDo","DisableClickToDo"),
        Policy("ai.copilot","TurnOffWindowsCopilot",Policies+"WindowsCopilot")
    ];
    internal static Definition Active(string id)=>All.Single(x=>x.Id==id&&x.Scope==TweakScope.Hkcu);
    internal static string[] Validate(string[] ids){
        if(ids is not {Length:>0 and <=64}||ids.Distinct().Count()!=ids.Length)throw new FormatException();
        foreach(var id in ids)Active(id);
        return ids;
    }
    internal static string Export(string[] ids)=>JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string,object>{
        ["schema"]=1,["catalog"]=1,["ids"]=Validate(ids)
    });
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
