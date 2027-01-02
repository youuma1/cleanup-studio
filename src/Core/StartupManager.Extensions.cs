using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace CleanupStudio {
    internal sealed partial class StartupManager {
        // Read-only inspection of Chrome, Edge and Firefox extension metadata (never reads cookies, passwords or tokens).
        static void LoadBrowserExtensionsSource(StartupSourceConfig cfg,List<StartupItem> target) {
            if(String.IsNullOrEmpty(cfg.BrowserRootPath) || !Directory.Exists(cfg.BrowserRootPath))return;
            if(String.Equals(cfg.BrowserKind,"Firefox",StringComparison.OrdinalIgnoreCase)) {
                ScanFirefoxExtensions(cfg.BrowserRootPath,target);
            } else {
                ScanChromiumExtensions(cfg.BrowserKind??"Browser",cfg.BrowserRootPath,target);
            }
        }

        internal static StartupItem[] ScanBrowserExtensions(string chromeUserData,string edgeUserData,string firefoxProfiles,string preferredLocale=null) {
            var list=new List<StartupItem>();
            if(!String.IsNullOrEmpty(chromeUserData))ScanChromiumExtensions("Chrome",chromeUserData,list,preferredLocale);
            if(!String.IsNullOrEmpty(edgeUserData))ScanChromiumExtensions("Edge",edgeUserData,list,preferredLocale);
            if(!String.IsNullOrEmpty(firefoxProfiles))ScanFirefoxExtensions(firefoxProfiles,list);
            return list.OrderBy(x=>x.Publisher,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        static void ScanChromiumExtensions(string browser,string userDataDir,List<StartupItem> target,string preferredLocale=null) {
            if(!Directory.Exists(userDataDir) || !FileGuard.SafeDirectory(userDataDir))return;
            const int MaxPerBrowser=120;
            int found=0;
            try {
                foreach(string profileDir in Directory.EnumerateDirectories(userDataDir)) {
                    string profileName=Path.GetFileName(profileDir);
                    if(!profileName.Equals("Default",StringComparison.OrdinalIgnoreCase) &&
                       !profileName.StartsWith("Profile ",StringComparison.OrdinalIgnoreCase))continue;
                    string extRoot=Path.Combine(profileDir,"Extensions");
                    if(!Directory.Exists(extRoot) || !FileGuard.SafeDirectory(extRoot))continue;
                    foreach(string extDir in Directory.EnumerateDirectories(extRoot)) {
                        if(found>=MaxPerBrowser)return;
                        string extId=Path.GetFileName(extDir);
                        if(String.IsNullOrEmpty(extId) || !FileGuard.SafeDirectory(extDir))continue;
                        string latestVerDir=null;
                        try {
                            latestVerDir=Directory.EnumerateDirectories(extDir).OrderByDescending(Path.GetFileName,StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
                            Debug.WriteLine(ex.GetType().Name);
                            continue;
                        }
                        if(String.IsNullOrEmpty(latestVerDir))continue;
                        string manifestPath=Path.Combine(latestVerDir,"manifest.json");
                        if(!File.Exists(manifestPath))continue;
                        try {
                            using var opened=FileGuard.OpenRegularRead(manifestPath,allowHardLinks:true);
                            if(opened.Stream.Length is <=0 or >262144)continue;
                            using var doc=JsonDocument.Parse(opened.Stream,new JsonDocumentOptions{MaxDepth=8});
                            var root=doc.RootElement;
                            if(root.ValueKind!=JsonValueKind.Object)continue;
                            string name=root.TryGetProperty("name",out var n) && n.ValueKind==JsonValueKind.String ? n.GetString()?.Trim() : "";
                            string version=root.TryGetProperty("version",out var v) && v.ValueKind==JsonValueKind.String ? v.GetString()?.Trim() : "";
                            string defaultLocale=root.TryGetProperty("default_locale",out var dl) && dl.ValueKind==JsonValueKind.String ? dl.GetString()?.Trim() : null;
                            if(!String.IsNullOrEmpty(name) && name.StartsWith("__MSG_",StringComparison.Ordinal) && name.EndsWith("__",StringComparison.Ordinal)) {
                                string resolved=ResolveChromiumMsg(latestVerDir,name[6..^2],defaultLocale,preferredLocale??L.Code);
                                if(!String.IsNullOrEmpty(resolved))name=resolved;
                            }
                            if(String.IsNullOrEmpty(name))name=extId;
                            ClassifyExtensionPermissions(root,out var permTags,out var permRisk);
                            target.Add(new StartupItem {
                                Name=name,
                                ApprovedValueName=extId,
                                Source=StartupSource.BrowserExtension,
                                Location=$"{browser} · {profileName}",
                                Command=$"{extId}{(String.IsNullOrEmpty(version)?"":" · v"+version)}",
                                ExecutablePath="",
                                ResolvedPath="",
                                Publisher=browser,
                                SignatureStatus="unchecked",
                                PermissionTags=permTags,
                                PermissionRisk=permRisk,
                                Enabled=true,
                                FileExists=true,
                                RequiresAdmin=false,
                                IsCritical=false
                            });
                            found++;
                        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
                            Debug.WriteLine(ex.GetType().Name);
                        }
                    }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
                Debug.WriteLine(ex.GetType().Name);
            }
        }

        static bool IsSafeLocaleToken(string loc)=>
            !String.IsNullOrWhiteSpace(loc) && loc.Length<=16 &&
            !loc.Contains("..",StringComparison.Ordinal) &&
            loc.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

        internal static string ResolveChromiumMsg(string versionDir,string key,string defaultLocale=null,string preferredLocale=null) {
            var candidates=new List<string>();
            void Add(string raw){
                if(!IsSafeLocaleToken(raw))return;
                string under=raw.Replace('-','_');
                if(!candidates.Contains(under,StringComparer.OrdinalIgnoreCase))candidates.Add(under);
                if(!candidates.Contains(raw,StringComparer.OrdinalIgnoreCase))candidates.Add(raw);
                int sep=under.IndexOf('_');
                if(sep>0){
                    string baseLang=under[..sep];
                    if(!candidates.Contains(baseLang,StringComparer.OrdinalIgnoreCase))candidates.Add(baseLang);
                }
            }
            Add(preferredLocale);
            Add(defaultLocale);
            Add("en");
            Add("en_US");
            Add("en-US");
            foreach(string loc in candidates) {
                string msgPath=Path.Combine(versionDir,"_locales",loc,"messages.json");
                if(!File.Exists(msgPath))continue;
                try {
                    using var opened=FileGuard.OpenRegularRead(msgPath,allowHardLinks:true);
                    if(opened.Stream.Length is <=0 or >262144)continue;
                    using var doc=JsonDocument.Parse(opened.Stream,new JsonDocumentOptions{MaxDepth=6});
                    if(doc.RootElement.ValueKind!=JsonValueKind.Object)continue;
                    foreach(var prop in doc.RootElement.EnumerateObject()) {
                        if(prop.Name.Equals(key,StringComparison.OrdinalIgnoreCase) &&
                           prop.Value.ValueKind==JsonValueKind.Object &&
                           prop.Value.TryGetProperty("message",out var msg) &&
                           msg.ValueKind==JsonValueKind.String) {
                            string val=msg.GetString()?.Trim();
                            if(!String.IsNullOrEmpty(val))return val;
                        }
                    }
                } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
                    Debug.WriteLine(ex.GetType().Name);
                }
            }
            return null;
        }

        internal static void ClassifyExtensionPermissions(JsonElement root,out string[] tags,out string risk) {
            var set=new HashSet<string>(StringComparer.Ordinal);
            void InspectArray(string propName){
                if(!root.TryGetProperty(propName,out var arr) || arr.ValueKind!=JsonValueKind.Array)return;
                foreach(var el in arr.EnumerateArray()){
                    if(el.ValueKind!=JsonValueKind.String)continue;
                    string p=el.GetString()?.Trim()??"";
                    if(p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*" || p.StartsWith("*://*.",StringComparison.Ordinal))
                        set.Add("all-sites");
                    else if(p is "nativeMessaging" or "debugger" or "proxy" or "webRequestBlocking" or "declarativeNetRequestWithHostAccess")
                        set.Add("native");
                    else if(p is "tabs" or "history" or "bookmarks" or "topSites" or "webNavigation" or "cookies")
                        set.Add("tabs-history");
                    else if(p is "clipboardRead" or "clipboardWrite")
                        set.Add("clipboard");
                    else if(p is "downloads")
                        set.Add("downloads");
                }
            }
            InspectArray("origins");
            InspectArray("permissions");
            InspectArray("host_permissions");
            InspectArray("optional_permissions");
            if(set.Count==0){tags=["low"];risk="low";return;}
            tags=set.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            risk=(set.Contains("all-sites")||set.Contains("native"))?"high":"medium";
        }

        static void LoadShellExtensionsSource(List<StartupItem> target) {
            const int MaxHandlers=120;
            var seenClsid=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scopes=new[] {
                (Hive:RegistryHive.ClassesRoot,Path:@"*\shellex\ContextMenuHandlers",Label:"Explorer · *"),
                (Hive:RegistryHive.ClassesRoot,Path:@"Directory\shellex\ContextMenuHandlers",Label:"Explorer · Directory"),
                (Hive:RegistryHive.ClassesRoot,Path:@"Directory\Background\shellex\ContextMenuHandlers",Label:"Explorer · Background"),
                (Hive:RegistryHive.CurrentUser,Path:@"Software\Classes\*\shellex\ContextMenuHandlers",Label:"HKCU · *")
            };
            int added=0;
            var nativeView=Environment.Is64BitOperatingSystem?RegistryView.Registry64:RegistryView.Default;
            foreach(var scope in scopes) {
                if(added>=MaxHandlers)break;
                try {
                    using var baseKey=RegistryKey.OpenBaseKey(scope.Hive,nativeView);
                    using var root=baseKey.OpenSubKey(scope.Path,false);
                    if(root==null)continue;
                    foreach(string handlerName in root.GetSubKeyNames()) {
                        if(added>=MaxHandlers)break;
                        try {
                            using var sub=root.OpenSubKey(handlerName,false);
                            string rawVal=(sub?.GetValue(null) as string)?.Trim();
                            string clsid=!String.IsNullOrEmpty(rawVal) && rawVal.StartsWith('{') ? rawVal :
                                         handlerName.StartsWith('{') ? handlerName : null;
                            if(String.IsNullOrEmpty(clsid) || !Guid.TryParse(clsid,out _) || !seenClsid.Add(clsid))continue;
                            string dllPath=ResolveClsidInprocServer(clsid,nativeView);
                            if(String.IsNullOrWhiteSpace(dllPath))continue;
                            var item=BuildShellExtensionItem(handlerName,scope.Label,clsid,dllPath);
                            if(item!=null){target.Add(item);added++;}
                        }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
                    }
                }catch(Exception ex) when(ex is SecurityException or UnauthorizedAccessException or IOException) {
                    Debug.WriteLine(ex.GetType().Name);
                }
            }
        }

        static string ResolveClsidInprocServer(string clsid,RegistryView view) {
            foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.ClassesRoot}) {
                string sub=hive==RegistryHive.CurrentUser?$@"Software\Classes\CLSID\{clsid}\InprocServer32":$@"CLSID\{clsid}\InprocServer32";
                try {
                    using var b=RegistryKey.OpenBaseKey(hive,view);
                    using var k=b.OpenSubKey(sub,false);
                    string raw=k?.GetValue(null,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if(!String.IsNullOrWhiteSpace(raw))return ExpandEnvSafe(raw).Trim('"');
                }catch(Exception ex){Debug.WriteLine(ex.GetType().Name);}
            }
            return null;
        }

        internal static StartupItem BuildShellExtensionItem(string handlerName,string scopeLabel,string clsid,string dllPath) {
            if(String.IsNullOrWhiteSpace(dllPath))return null;
            string cleanName=handlerName.StartsWith('{')?Path.GetFileNameWithoutExtension(dllPath):handlerName;
            if(String.IsNullOrWhiteSpace(cleanName))cleanName=clsid;
            bool exists=TryResolveTarget(dllPath,out string resolved);
            return new StartupItem {
                Name=cleanName,
                ApprovedValueName=clsid,
                Source=StartupSource.ShellExtension,
                Location=scopeLabel,
                Command=dllPath,
                ExecutablePath=dllPath,
                ResolvedPath=resolved,
                Publisher="",
                Enabled=true,
                FileExists=exists,
                RequiresAdmin=true,
                IsCritical=IsCriticalSystemEntry(cleanName,dllPath,resolved,out string crit),
                CriticalReason=crit
            };
        }

        static void ScanFirefoxExtensions(string profilesDir,List<StartupItem> target) {
            if(!Directory.Exists(profilesDir) || !FileGuard.SafeDirectory(profilesDir))return;
            const int MaxPerBrowser=120;
            int found=0;
            try {
                foreach(string profileDir in Directory.EnumerateDirectories(profilesDir)) {
                    if(found>=MaxPerBrowser)return;
                    if(!FileGuard.SafeDirectory(profileDir))continue;
                    string extFile=Path.Combine(profileDir,"extensions.json");
                    if(!File.Exists(extFile))continue;
                    try {
                        using var opened=FileGuard.OpenRegularRead(extFile,allowHardLinks:true);
                        if(opened.Stream.Length is <=0 or >4194304)continue;
                        using var doc=JsonDocument.Parse(opened.Stream,new JsonDocumentOptions{MaxDepth=12});
                        if(!doc.RootElement.TryGetProperty("addons",out var addons) || addons.ValueKind!=JsonValueKind.Array)continue;
                        foreach(var addon in addons.EnumerateArray()) {
                            if(found>=MaxPerBrowser)return;
                            if(addon.ValueKind!=JsonValueKind.Object)continue;
                            if(!addon.TryGetProperty("type",out var tp) || tp.ValueKind!=JsonValueKind.String || tp.GetString()!="extension")continue;
                            string loc=addon.TryGetProperty("location",out var l) && l.ValueKind==JsonValueKind.String ? l.GetString() : "";
                            if(loc is "app-builtin" or "app-system-defaults")continue;
                            string id=addon.TryGetProperty("id",out var idProp) && idProp.ValueKind==JsonValueKind.String ? idProp.GetString() : "";
                            string ver=addon.TryGetProperty("version",out var vProp) && vProp.ValueKind==JsonValueKind.String ? vProp.GetString() : "";
                            bool active=!addon.TryGetProperty("active",out var aProp) || aProp.ValueKind!=JsonValueKind.False;
                            string name=id;
                            if(addon.TryGetProperty("defaultLocale",out var dl) && dl.ValueKind==JsonValueKind.Object &&
                               dl.TryGetProperty("name",out var nm) && nm.ValueKind==JsonValueKind.String && !String.IsNullOrWhiteSpace(nm.GetString())) {
                                name=nm.GetString().Trim();
                            }
                            if(addon.TryGetProperty("locales",out var locales)&&locales.ValueKind==JsonValueKind.Array){
                                foreach(var translation in locales.EnumerateArray()){
                                    if(translation.ValueKind!=JsonValueKind.Object||!translation.TryGetProperty("locales",out var codes)||
                                       codes.ValueKind!=JsonValueKind.Array||!translation.TryGetProperty("name",out var title)||
                                       title.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(title.GetString()))continue;
                                    if(codes.EnumerateArray().Any(c=>c.ValueKind==JsonValueKind.String&&
                                        string.Equals(c.GetString()?.Split('-')[0],L.Code.Split('-')[0],StringComparison.OrdinalIgnoreCase))){
                                        name=title.GetString();break;
                                    }
                                }
                            }
                            if(String.IsNullOrWhiteSpace(name))continue;
                            name=SupportDiagnostics.DisplayLine(name);
                            ClassifyExtensionPermissions(addon.TryGetProperty("userPermissions",out var grants)&&grants.ValueKind==JsonValueKind.Object?grants:addon,
                                out var tags,out var risk);
                            bool foreign=addon.TryGetProperty("foreignInstall",out var side)&&side.ValueKind==JsonValueKind.True;
                            bool unsigned=addon.TryGetProperty("signedState",out var state)&&state.ValueKind==JsonValueKind.Number&&
                                state.TryGetInt32(out int signed)&&signed is -1 or 0;
                            target.Add(new StartupItem {
                                Name=name,
                                ApprovedValueName=id,
                                Source=StartupSource.BrowserExtension,
                                Location="Firefox · "+Path.GetFileName(profileDir),
                                Command=$"{id}{(String.IsNullOrEmpty(ver)?"":" · v"+ver)}",
                                ExecutablePath="",
                                ResolvedPath="",
                                Publisher="Firefox",
                                PermissionTags=foreign?[..tags,"sideloaded"]:tags,
                                PermissionRisk=foreign||unsigned?"high":risk,
                                SignatureStatus=unsigned?"unsigned":"unchecked",
                                Enabled=active,
                                FileExists=true,
                                RequiresAdmin=false,
                                IsCritical=false
                            });
                            found++;
                        }
                    } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) {
                        Debug.WriteLine(ex.GetType().Name);
                    }
                }
            } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or SecurityException) {
                Debug.WriteLine(ex.GetType().Name);
            }
        }
    }
}
