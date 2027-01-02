using System;
using System.Diagnostics;
using System.Linq;

using System.IO;
using System.Text;



namespace CleanupStudio {
    internal enum ThemeMode {
        System,
        Light,
        Dark
    }

    internal static class AppSettings {
        const int SettingsLimit=65536;

        public sealed class SettingsData {
            public int Version {get;set;}
            public string Language {get;set;}
            public bool HidePhotos {get;set;}
            public bool Privacy {get;set;}
            public string[] GameFolders {get;set;}
            public string[] AiFolders {get;set;}
            public string Schedule {get;set;}
            public string ScheduleTime {get;set;}
            public string ScheduleProfile {get;set;}
            public string ThemeMode {get;set;}
            public bool UseSystemAccent {get;set;}
            public int? Left {get;set;}
            public int? Top {get;set;}
            public int? Width {get;set;}
            public int? Height {get;set;}
            public bool Maximized {get;set;}
            public string CleanupProfile {get;set;}
            public string[][] Selections {get;set;}=[[],[],[],[]];
            public bool CheckUpdatesOnStartup {get;set;}
            public long LastUpdateCheckUtc {get;set;}
            public bool MinimizeToTray {get;set;}
            public int QuarantineTtlDays {get;set;}
            public int LowDiskThresholdPercent {get;set;}
            public string LastLowDiskNoticeDate {get;set;}

            public SettingsData() {
                Version=1;
                ThemeMode="System";
                UseSystemAccent=true;
                CleanupProfile="Basic";
                MinimizeToTray=false;
                QuarantineTtlDays=30;
                LowDiskThresholdPercent=15;
                LastLowDiskNoticeDate="";
            }
        }

        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        static string portableDataRoot;
        static string portableTargetLocal;

        internal static bool IsPortable {get{return !String.IsNullOrEmpty(portableDataRoot);}}
        internal static string PortableDataRoot {get{return portableDataRoot;}}

        internal static void ConfigurePortable(string dataDirectory,string interceptedLocalRoot=null) {
            portableDataRoot=String.IsNullOrWhiteSpace(dataDirectory)?null:Path.GetFullPath(dataDirectory);
            portableTargetLocal=String.IsNullOrWhiteSpace(interceptedLocalRoot)
                ?Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                :Path.GetFullPath(interceptedLocalRoot);
        }

        internal static void ResetPortable() {
            portableDataRoot=null;
            portableTargetLocal=null;
        }

        internal static string AppDataDirectory(string local) {
            string effectiveLocal=String.IsNullOrWhiteSpace(local)
                ?Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                :local;
            if(!String.IsNullOrEmpty(portableDataRoot) && !String.IsNullOrEmpty(portableTargetLocal) &&
                String.Equals(effectiveLocal.TrimEnd('\\'),portableTargetLocal.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)) {
                return portableDataRoot;
            }
            return Path.Combine(effectiveLocal,"CleanupStudio");
        }

        internal static bool TryActivatePortable(string exeDirectory,bool cliPortable,string defaultLocalAppData,out string dataDirectory) {
            dataDirectory=null;
            if(String.IsNullOrWhiteSpace(exeDirectory))return false;
            string fullExeDir;
            try {
                if(!FileGuard.IsAbsoluteDrivePath(exeDirectory))return false;
                fullExeDir=Path.GetFullPath(FileGuard.StripExtendedPrefix(exeDirectory));
            } catch(Exception) {return false;}
            string markerPath=Path.Combine(fullExeDir,"portable.marker");
            if(!cliPortable && !File.Exists(markerPath))return false;
            string candidate=Path.Combine(fullExeDir,"Data");
            try {
                using(FileGuard.HoldDirectory(fullExeDir,reportPathErrors:true)) {
                    FileGuard.CreateSettingsDirectory(candidate);
                    FileGuard.ValidateSettingsDirectory(candidate);
                    using(FileGuard.HoldDirectory(candidate,reportPathErrors:true)) {
                        string probe=Path.Combine(candidate,".write-probe-"+Guid.NewGuid().ToString("N")+".tmp");
                        try {
                            using(var handle=FileGuard.CreateExclusiveNewFile(probe))
                            using(var stream=new FileStream(handle,FileAccess.Write,64)) {
                                stream.WriteByte(0x31);
                                stream.Flush(true);
                            }
                        } finally {
                            if(FileGuard.PathExists(probe)) {
                                try {FileGuard.RemoveFileSafe(probe);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
                            }
                        }
                    }
                }
                ConfigurePortable(candidate,defaultLocalAppData);
                dataDirectory=candidate;
                return true;
            } catch(Exception error) {
                Trace.TraceWarning("Portable mode fallback to LocalAppData: {0}",error.Message);
                ResetPortable();
                return false;
            }
        }

        internal static SettingsData Defaults() {
            return new SettingsData();
        }

        internal static ThemeMode ParseThemeMode(string value) {
            if(String.Equals(value,"Light",StringComparison.OrdinalIgnoreCase))return ThemeMode.Light;
            if(String.Equals(value,"Dark",StringComparison.OrdinalIgnoreCase))return ThemeMode.Dark;
            return ThemeMode.System;
        }

        internal static string FormatThemeMode(ThemeMode mode) {
            switch(mode) {
                case ThemeMode.Light: return "Light";
                case ThemeMode.Dark: return "Dark";
                default: return "System";
            }
        }

        internal static CleanupProfile ParseCleanupProfile(string value) {
            if(String.Equals(value,"GamerMedia",StringComparison.OrdinalIgnoreCase))return CleanupProfile.GamerMedia;
            if(String.Equals(value,"Developer",StringComparison.OrdinalIgnoreCase))return CleanupProfile.Developer;
            if(String.Equals(value,"All",StringComparison.OrdinalIgnoreCase))return CleanupProfile.All;
            return CleanupProfile.Basic;
        }

        internal static string FormatCleanupProfile(CleanupProfile profile) {
            switch(profile) {
                case CleanupProfile.GamerMedia: return "GamerMedia";
                case CleanupProfile.Developer: return "Developer";
                case CleanupProfile.All: return "All";
                default: return "Basic";
            }
        }

        internal static bool ValidSelection(string[] ids,int index) =>
            ids!=null && ids.Length<=CleanupCatalog.Rules.Length &&
            ids.Distinct(StringComparer.Ordinal).Count()==ids.Length &&
            ids.All(id=>CleanupCatalog.Rules.Any(r=>r.Id==id&&CleanupCatalog.MatchesProfile(r.Profile,(CleanupProfile)index)));

        internal static SettingsData Normalize(SettingsData source) {
            var data=source??Defaults();
            var normalized=new SettingsData {
                Version=1,
                Language=L.Valid(source?.Language)?source.Language:null, Privacy=data.Privacy, HidePhotos=data.HidePhotos,
                GameFolders=data.GameFolders??[],
                AiFolders=data.AiFolders??[],
                Schedule=data.Schedule??"Off",ScheduleTime=data.ScheduleTime??"09:00",ScheduleProfile=data.ScheduleProfile??"Basic",
                ThemeMode=data.ThemeMode is "Midnight" or "Graphite" or "AMOLED"?data.ThemeMode:FormatThemeMode(ParseThemeMode(data.ThemeMode)),
                UseSystemAccent=data.UseSystemAccent,
                Maximized=data.Maximized,
                Selections=Enumerable.Range(0,4).Select(i=>data.Selections is {Length:4} &&
                    ValidSelection(data.Selections[i],i)?data.Selections[i].ToArray():Array.Empty<string>()).ToArray(),
                CleanupProfile=FormatCleanupProfile(ParseCleanupProfile(data.CleanupProfile)),
                CheckUpdatesOnStartup=data.CheckUpdatesOnStartup,LastUpdateCheckUtc=data.LastUpdateCheckUtc,
                MinimizeToTray=data.MinimizeToTray,
                QuarantineTtlDays=data.QuarantineTtlDays==0?0:Math.Max(1,Math.Min(365,data.QuarantineTtlDays<0?30:data.QuarantineTtlDays)),
                LowDiskThresholdPercent=Math.Max(1,Math.Min(90,data.LowDiskThresholdPercent<=0?15:data.LowDiskThresholdPercent)),
                LastLowDiskNoticeDate=data.LastLowDiskNoticeDate??""
            };
            if(data.Left.HasValue && data.Top.HasValue && data.Width.HasValue && data.Height.HasValue &&
                data.Width.Value>=200 && data.Width.Value<=16384 &&
                data.Height.Value>=150 && data.Height.Value<=16384 &&
                data.Left.Value>=-32768 && data.Left.Value<=32768 &&
                data.Top.Value>=-32768 && data.Top.Value<=32768) {
                normalized.Left=data.Left;
                normalized.Top=data.Top;
                normalized.Width=data.Width;
                normalized.Height=data.Height;
            }
            return normalized;
        }

        internal static FileGuard.VerifiedRead OpenExisting(string path,bool allowReplace=true) {
            try {return FileGuard.OpenRegularRead(path,allowReplace);}
            catch(System.ComponentModel.Win32Exception error) {
                if(error.NativeErrorCode!=2 && error.NativeErrorCode!=3)throw;
                return null;
            }
        }
        internal static void WriteText(string output,string text,Encoding encoding,FileGuard.VerifiedRead existing,bool settings=false)=>
            WriteFile(output,stream=>{
                using var writer=new StreamWriter(stream,encoding,4096,true);
                writer.Write(text);
            },existing,settings);

        internal static void WriteFile(string output,Action<FileStream> write,FileGuard.VerifiedRead existing,bool settings) {
            if(!FileGuard.IsAbsoluteDrivePath(output))throw new IOException("Ожидался обычный путь к JSON-файлу.");
            var path=Path.GetFullPath(output);
            using(FileGuard.HoldDirectory(Path.GetDirectoryName(path))) {
                var temporary=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
                try {
                    using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                        write(stream);
                        stream.Flush(true);
                    }
                    if(settings)FileGuard.PublishSettingsFile(temporary,path,existing);
                    else FileGuard.PublishRegularFile(temporary,path,existing);
                } finally {if(File.Exists(temporary))File.Delete(temporary);}
            }
        }
        internal static string SettingsJsonFile(string local) {
            return Path.Combine(AppDataDirectory(local),"settings.json");
        }
        static string LegacyWindowStateFile(string local) {
            return Path.Combine(AppDataDirectory(local),"window-state.txt");
        }

        static SettingsData TryReadSettingsJsonUnlocked(string path,out bool fileExists) {
            fileExists=false;
            using(var file=OpenExisting(path,false)) {
                if(file==null)return null;
                fileExists=true;
                FileGuard.ValidateSettingsFile(file);
                if(file.Stream.Length<=0 || file.Stream.Length>SettingsLimit)return null;
                string json;
                using(var reader=new StreamReader(file.Stream,Utf8,false)) {
                    json=reader.ReadToEnd().TrimStart('\uFEFF');
                }
                if(String.IsNullOrWhiteSpace(json))return null;
                var parsed=new LegacyJson().Deserialize<SettingsData>(json);
                if(parsed==null || parsed.Version!=1)return null;
                return Normalize(parsed);
            }
        }

        static WindowMode? ReadLegacyWindowStateUnlocked(string path) {
            try {
                using(var file=OpenExisting(path,false)) {
                    if(file==null)return null;
                    if(file.Stream.Length>32)return WindowMode.Normal;
                    using(var reader=new StreamReader(file.Stream,Utf8)) {
                        return reader.ReadToEnd().Trim()=="Maximized"?WindowMode.Maximized:WindowMode.Normal;
                    }
                }
            } catch(IOException) {return null;}
            catch(UnauthorizedAccessException) {return null;}
            catch(System.ComponentModel.Win32Exception) {return null;}
        }

        internal static SettingsData Load(string local) {
            if(String.IsNullOrWhiteSpace(local))return Defaults();
            string path=SettingsJsonFile(local);
            string directory=Path.GetDirectoryName(path);
            try {
                using(FileGuard.LockSettings(directory)) {
                    bool exists;
                    var loaded=TryReadSettingsJsonUnlocked(path,out exists);
                    if(loaded!=null)return loaded;
                    if(!exists) {
                        var migrated=Defaults();
                        var legacy=ReadLegacyWindowStateUnlocked(LegacyWindowStateFile(local));
                        if(legacy.HasValue)migrated.Maximized=legacy.Value==WindowMode.Maximized;
                        return migrated;
                    }
                }
            } catch(Exception error) {
                var root=error.GetBaseException();
                if(!(error is IOException || error is UnauthorizedAccessException ||
                    error is System.ComponentModel.Win32Exception ||
                    error is ArgumentException || error is InvalidOperationException ||
                    root is FormatException || root is OverflowException))throw;
                Trace.TraceWarning("Settings fallback to defaults: {0}",error.Message);
            }
            return Defaults();
        }

        internal static void Save(string local,SettingsData data) {
            if(String.IsNullOrWhiteSpace(local))return;
            var normalized=Normalize(data);
            string json=LegacyJson.Serialize(normalized);
            if(Utf8.GetByteCount(json)>SettingsLimit)throw new IOException("Файл настроек слишком велик.");
            SaveLocal(local,SettingsJsonFile(local),json);
        }

        static void SaveLocal(string local,string path,string text) {
            string directory=Path.GetDirectoryName(path);
            string parent=Path.GetDirectoryName(directory);
            if(String.IsNullOrEmpty(parent))parent=local;
            try {
                using(FileGuard.LockSettings(directory))
                using(FileGuard.HoldDirectory(parent)) {
                    FileGuard.CreateSettingsDirectory(directory);
                    using(FileGuard.HoldDirectory(directory)) {
                        FileGuard.ValidateSettingsDirectory(directory);
                        using(var existing=OpenExisting(path,true)) {
                            if(existing!=null)FileGuard.ValidateSettingsFile(existing);
                            WriteText(path,text,Utf8,existing,true);
                        }
                    }
                }
            } catch(Exception error) {
                if(!(error is IOException || error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception))throw;
                Trace.TraceWarning(error.Message);
            }
        }
    }
}
