using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace CleanupStudio {
    internal enum CleanupProfile { Basic, GamerMedia, Developer, All }
    internal enum CleanupRootBase { LocalAppData, RoamingAppData, UserProfile }
    internal enum CleanupTargetKind { StaticSubdir, WildcardChild, ChildSubdirs, ChromiumProfiles, FirefoxProfiles }

    internal static class CleanupGroups {
        internal const string System = "Система";
        internal const string Browsers = "Браузеры";
        internal const string GraphicsAndGames = "Графика и игры";
        internal const string MessengersAndMedia = "Мессенджеры и медиа";
        internal const string Development = "Разработка";

        internal static readonly string[] Ordered = new[] {
            System, Browsers, GraphicsAndGames, MessengersAndMedia, Development
        };
    }

    internal sealed class CleanupTargetSpec {
        internal CleanupRootBase Base;
        internal CleanupTargetKind Kind;
        internal string RelativePath;
        internal string Wildcard;
        internal string[] Subdirs;

        internal static CleanupTargetSpec Static(CleanupRootBase rootBase,string relativePath) {
            return new CleanupTargetSpec {
                Base=rootBase,
                Kind=CleanupTargetKind.StaticSubdir,
                RelativePath=relativePath,
                Subdirs=CleanupCatalog.EmptyStrings
            };
        }

        internal static CleanupTargetSpec WildcardChild(CleanupRootBase rootBase,string parentRelativePath,string wildcard) {
            return new CleanupTargetSpec {
                Base=rootBase,
                Kind=CleanupTargetKind.WildcardChild,
                RelativePath=parentRelativePath,
                Wildcard=wildcard,
                Subdirs=CleanupCatalog.EmptyStrings
            };
        }

        internal static CleanupTargetSpec ChildSubdirs(CleanupRootBase rootBase,string parentRelativePath,params string[] subdirs) {
            return new CleanupTargetSpec {
                Base=rootBase,
                Kind=CleanupTargetKind.ChildSubdirs,
                RelativePath=parentRelativePath,
                Subdirs=subdirs??CleanupCatalog.EmptyStrings
            };
        }

        internal static CleanupTargetSpec Chromium(string userDataRelativePath) {
            return new CleanupTargetSpec {
                Base=CleanupRootBase.LocalAppData,
                Kind=CleanupTargetKind.ChromiumProfiles,
                RelativePath=userDataRelativePath,
                Subdirs=CleanupCatalog.ChromiumCacheSubdirs
            };
        }

        internal static CleanupTargetSpec Firefox(string profilesRelativePath) {
            return new CleanupTargetSpec {
                Base=CleanupRootBase.LocalAppData,
                Kind=CleanupTargetKind.FirefoxProfiles,
                RelativePath=profilesRelativePath,
                Subdirs=CleanupCatalog.FirefoxCacheSubdirs
            };
        }
    }

    internal sealed class CleanupCategoryRule {
        internal string Id;
        internal string Name;
        internal string Group;
        internal CleanupProfile Profile;
        internal bool DefaultChecked;
        internal string Note;
        internal string[] BlockingProcesses;
        internal CleanupTargetSpec[] Targets;
        internal string[] Extensions;
        internal string Mode;
        internal int Days;
    }

    internal sealed class ResolvedCategory {
        internal CleanupCategoryRule Rule;
        internal string[] Roots;
        internal readonly List<string> SkippedRoots=new List<string>();
        internal string DiscoveryError;
    }

    internal static class CleanupCatalog {
        internal static readonly string[] EmptyStrings=[];
        internal static readonly string[] ChromiumCacheSubdirs=new[]{"Cache","Code Cache","GPUCache"};
        internal static readonly string[] FirefoxCacheSubdirs=new[]{"cache2"};
        static readonly Regex ChromiumProfileName=new Regex(@"^Profile [0-9]+$",RegexOptions.Compiled);

        internal static readonly CleanupCategoryRule[] Rules=new[] {
            // Система (Basic)
            new CleanupCategoryRule {
                Id="user-temp-files",
                Name="Временные файлы пользователя (.tmp, .temp)",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=true,
                Note="Удаляются только старые временные файлы .tmp и .temp старше 7 дней в %LocalAppData%\\Temp. Активные и личные файлы не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                Extensions=new[]{".tmp",".temp"},
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="user-temp-folders",
                Name="Старые подпапки Temp",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note="Удаляются устаревшие подпапки в %LocalAppData%\\Temp старше 7 дней. Файлы в корне Temp и свежие папки сохраняются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                Extensions=EmptyStrings,
                Mode="OldFolders",
                Days=7
            },
            new CleanupCategoryRule {
                Id="windows-thumbnails",
                Name="Миниатюры Windows",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note="Удаляются только файлы кэша эскизов thumbcache_*.db Проводника. Они автоматически пересоздаются при просмотре папок.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\Explorer")},
                Extensions=EmptyStrings,
                Mode="Thumbnails",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-crash-dumps",
                Name="Старые дампы сбоев приложений (.dmp, 30 дней)",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note="Удаляются только диагностические файлы сбоев .dmp старше 30 дней из CrashDumps. Настройки и данные программ не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"CrashDumps")},
                Extensions=new[]{".dmp"},
                Mode="",
                Days=30
            },

            // Браузеры (Basic)
            BrowserRule("browser-chrome","Chrome","chrome",CleanupTargetSpec.Chromium(@"Google\Chrome\User Data"),
                "Удаляются только временные файлы кэша страниц Chrome (Cache, Code Cache, GPUCache). Закладки, пароли, история и авторизация не затрагиваются."),
            BrowserRule("browser-edge","Edge","msedge",CleanupTargetSpec.Chromium(@"Microsoft\Edge\User Data"),
                "Удаляются только временные файлы кэша страниц Microsoft Edge (Cache, Code Cache, GPUCache). Закладки, пароли и авторизация не затрагиваются."),
            BrowserRule("browser-brave","Brave","brave",CleanupTargetSpec.Chromium(@"BraveSoftware\Brave-Browser\User Data"),
                "Удаляются только временные файлы кэша страниц Brave (Cache, Code Cache, GPUCache). Закладки, пароли и авторизация не затрагиваются."),
            BrowserRule("browser-vivaldi","Vivaldi","vivaldi",CleanupTargetSpec.Chromium(@"Vivaldi\User Data"),
                "Удаляются только временные файлы кэша страниц Vivaldi (Cache, Code Cache, GPUCache). Закладки, пароли и авторизация не затрагиваются."),
            BrowserRule("browser-yandex","Яндекс Браузер","browser",CleanupTargetSpec.Chromium(@"Yandex\YandexBrowser\User Data"),
                "Удаляются только временные файлы кэша страниц Яндекс Браузера (Cache, Code Cache, GPUCache). Закладки, пароли и авторизация не затрагиваются."),
            BrowserRule("browser-firefox","Firefox","firefox",CleanupTargetSpec.Firefox(@"Mozilla\Firefox\Profiles"),
                "Удаляется только файловый кэш страниц Firefox (cache2). Закладки, пароли, история и авторизация не затрагиваются."),
            new CleanupCategoryRule {
                Id="browser-opera",
                Name="Opera / Opera GX",
                Group=CleanupGroups.Browsers,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша страниц Opera и Opera GX (Cache, Code Cache, GPUCache). Закладки, пароли и авторизация не затрагиваются.",
                BlockingProcesses=new[]{"opera"},
                Targets=new[]{
                    CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,"Opera Software","Cache","Code Cache","GPUCache"),
                    CleanupTargetSpec.Chromium(@"Opera Software\Opera Stable"),
                    CleanupTargetSpec.Chromium(@"Opera Software\Opera GX Stable")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="browser-arc",
                Name="Arc",
                Group=CleanupGroups.Browsers,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша страниц Arc (Cache, Code Cache, GPUCache). Пространства, пароли и авторизация не затрагиваются.",
                BlockingProcesses=new[]{"Arc"},
                Targets=new[]{
                    CleanupTargetSpec.Chromium(@"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4\LocalCache\Local\Arc\User Data"),
                    CleanupTargetSpec.Chromium(@"Arc\User Data")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            BrowserRule("browser-zen","Zen Browser","zen",CleanupTargetSpec.Firefox(@"zen\Profiles"),
                "Удаляется только файловый кэш страниц Zen Browser (cache2). Закладки, пароли, история и авторизация не затрагиваются."),
            BrowserRule("browser-librewolf","LibreWolf","librewolf",CleanupTargetSpec.Firefox(@"LibreWolf\Profiles"),
                "Удаляется только файловый кэш страниц LibreWolf (cache2). Закладки, пароли, история и авторизация не затрагиваются."),

            // Графика и игры (GamerMedia)
            new CleanupCategoryRule {
                Id="gpu-directx-shaders",
                Name="Кэш шейдеров DirectX",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются скомпилированные шейдеры DirectX (D3DSCache). При запуске игр они пересоздаются автоматически; сохранения игр не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"D3DSCache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="gpu-nvidia-shaders",
                Name="Кэш шейдеров NVIDIA",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются временные кэши шейдеров NVIDIA (DXCache, GLCache, NV_Cache, OptixCache, PerDriverVersion\\DXCache). Настройки драйвера и сохранения игр не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\DXCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\GLCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\OptixCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA Corporation\NV_Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@"AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="gpu-amd-shaders",
                Name="Кэш шейдеров AMD",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются временные кэши шейдеров AMD (DxCache, GLCache, DxcCache, VkCache). Профили Radeon и сохранения игр не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\DxCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\GLCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\DxcCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\VkCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-steam-cache",
                Name="Кэш Steam",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляется только веб- и HTTP-кэш встроенного браузера Steam (htmlcache). Установленные игры, сохранения и авторизация не затрагиваются.",
                BlockingProcesses=new[]{"steam","steamwebhelper"},
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Steam\htmlcache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-epic-webcache",
                Name="Кэш Epic Games Launcher",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только веб-кэш (webcache*) и журналы лаунчера Epic Games (Saved\\Logs). Установленные игры, сохранения и вход не затрагиваются.",
                BlockingProcesses=new[]{"EpicGamesLauncher"},
                Targets=new[]{
                    CleanupTargetSpec.WildcardChild(CleanupRootBase.LocalAppData,@"EpicGamesLauncher\Saved","webcache*"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"EpicGamesLauncher\Saved\Logs")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="gpu-intel-shaders",
                Name="Кэш шейдеров Intel",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются временные кэши шейдеров Intel (ShaderCache, D3DSCache). Настройки графики и сохранения игр не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Intel\ShaderCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Intel\D3DSCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-battlenet-cache",
                Name="Кэш Battle.net",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляется только веб-кэш клиента Battle.net (BrowserCache, Cache). Установленные игры, сохранения и авторизация не затрагиваются.",
                BlockingProcesses=new[]{"Battle.net"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Battle.net\BrowserCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Battle.net\Cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-ea-cache",
                Name="Кэш EA App",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только веб-кэш и журналы EA App (cache, CEF\\Cache, Logs). Установленные игры, сохранения и вход не затрагиваются.",
                BlockingProcesses=new[]{"EADesktop"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\CEF\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\Logs")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-ubisoft-cache",
                Name="Кэш Ubisoft Connect",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только веб-кэш и журналы Ubisoft Connect (cache, logs). Установленные игры, сохранения и авторизация не затрагиваются.",
                BlockingProcesses=new[]{"upc"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Ubisoft Game Launcher\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Ubisoft Game Launcher\logs")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-gog-cache",
                Name="Кэш GOG Galaxy",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляется только веб-кэш клиента GOG Galaxy (webcache, Cache). Игры, сохранения и библиотека не затрагиваются.",
                BlockingProcesses=new[]{"GalaxyClient"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"GOG.com\Galaxy\webcache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"GOG.com\Galaxy\Cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="media-obs-logs",
                Name="Старые логи OBS Studio (> 14 дней)",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только старые текстовые журналы OBS Studio старше 14 дней в %AppData%\\obs-studio\\logs. Сцены, профили и записи не затрагиваются.",
                BlockingProcesses=new[]{"obs64","obs32"},
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obs-studio\logs")},
                Extensions=new[]{".txt",".log"},
                Mode="",
                Days=14
            },
            new CleanupCategoryRule {
                Id="media-adobe-cache",
                Name="Adobe Media Cache",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются временные файлы кэша медиа Adobe (Media Cache, Media Cache Files). Проекты, пресеты и исходные файлы не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache Files")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },

            // Мессенджеры и медиа (GamerMedia)
            new CleanupCategoryRule {
                Id="app-discord-cache",
                Name="Discord",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Discord (Cache, Code Cache, GPUCache). Авторизация, чаты и настройки не затрагиваются.",
                BlockingProcesses=new[]{"Discord"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-discord-ptb-cache",
                Name="Discord PTB",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Discord PTB (Cache, Code Cache, GPUCache). Авторизация и настройки не затрагиваются.",
                BlockingProcesses=new[]{"DiscordPTB"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-telegram-cache",
                Name="Кэш Telegram Desktop",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш медиафайлов Telegram (user_data\\cache и media_cache). Сессия tdata, авторизация и переписка не затрагиваются.",
                BlockingProcesses=new[]{"Telegram"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Telegram Desktop\tdata\user_data\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Telegram Desktop\tdata\user_data\media_cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-spotify-cache",
                Name="Кэш Spotify",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только кэшированные треки и временные данные Spotify (Data, Storage). Авторизация, плейлисты и настройки не затрагиваются.",
                BlockingProcesses=new[]{"Spotify"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Spotify\Data"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Spotify\Storage")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-webview2-cache",
                Name="Кэш Microsoft Edge WebView2",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша WebView2 (Cache, Code Cache, GPUCache). Авторизация и настройки приложений не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-slack-cache",
                Name="Slack",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Slack (Cache, Code Cache, GPUCache). Авторизация, рабочие пространства и переписка не затрагиваются.",
                BlockingProcesses=new[]{"slack"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-msteams-cache",
                Name="Microsoft Teams (MSIX)",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша WebView нового клиента Microsoft Teams (Cache, Code Cache, GPUCache). Авторизация и чаты не затрагиваются.",
                BlockingProcesses=new[]{"ms-teams"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-notion-cache",
                Name="Notion",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Notion (Cache, Code Cache, GPUCache). Авторизация, локальные базы и рабочие пространства не затрагиваются.",
                BlockingProcesses=new[]{"Notion"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-figma-cache",
                Name="Figma",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Figma (Cache, Code Cache, GPUCache). Авторизация и макеты не затрагиваются.",
                BlockingProcesses=new[]{"Figma"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-obsidian-cache",
                Name="Obsidian",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Obsidian (Cache, Code Cache, GPUCache). Хранилища заметок (vault), плагины и настройки не затрагиваются.",
                BlockingProcesses=new[]{"obsidian"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-claude-cache",
                Name="Claude Desktop",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Claude Desktop (Cache, Code Cache, GPUCache). Авторизация, чаты и конфигурации MCP не затрагиваются.",
                BlockingProcesses=new[]{"Claude"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-discord-canary-cache",
                Name="Discord Canary",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Discord Canary (Cache, Code Cache, GPUCache). Авторизация и настройки не затрагиваются.",
                BlockingProcesses=new[]{"DiscordCanary"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },

            // Разработка (Developer)
            new CleanupCategoryRule {
                Id="dev-vscode-cache",
                Name="Visual Studio Code",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша VS Code (Cache, CachedData, GPUCache, Code Cache). Расширения, настройки и проекты не затрагиваются.",
                BlockingProcesses=new[]{"Code"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\GPUCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\Code Cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-vscode-insiders-cache",
                Name="VS Code Insiders",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша VS Code Insiders (Cache, CachedData, Code Cache, GPUCache). Расширения, настройки и проекты не затрагиваются.",
                BlockingProcesses=new[]{"Code - Insiders"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-npm-cache",
                Name="Кэш npm",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш загруженных пакетов npm (npm-cache). Проекты и папки node_modules не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"npm-cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,"npm-cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-pip-cache",
                Name="Кэш pip",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш загруженных архивов pip (pip\\Cache). Установленные пакеты и виртуальные окружения не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"pip\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-nuget-cache",
                Name="Кэш NuGet (HTTP/v3)",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только HTTP- и плагин-кэши NuGet (v3-cache, plugins-cache). Глобальные пакеты .nuget\\packages не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NuGet\v3-cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NuGet\plugins-cache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-jetbrains-cache",
                Name="Кэш и логи JetBrains",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только подпапки caches и log внутри каталогов IDE в %LocalAppData%\\JetBrains. Настройки, лицензии и проекты не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,"JetBrains","caches","log")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-uv-cache",
                Name="Кэш uv",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш загруженных пакетов uv (%LocalAppData%\\uv\\cache). Виртуальные окружения и проекты не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"uv\cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-pnpm-cache",
                Name="Кэш pnpm",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш загрузок pnpm (%LocalAppData%\\pnpm-cache). Проекты и node_modules не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"pnpm-cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-yarn-cache",
                Name="Кэш Yarn",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш пакетов Yarn (%LocalAppData%\\Yarn\\Cache). Проекты и node_modules не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Yarn\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-bun-cache",
                Name="Кэш Bun",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш установщика пакетов Bun (%UserProfile%\\.bun\\install\\cache). Проекты и зависимости не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".bun\install\cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-go-build-cache",
                Name="Кэш сборок Go",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш компиляции Go (%LocalAppData%\\go-build). Исходный код и модули Go не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"go-build")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-cargo-cache",
                Name="Кэш реестра Cargo",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только загруженные архивы крейтов Cargo (%UserProfile%\\.cargo\\registry\\cache). Установленные бинарники и проекты Rust не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".cargo\registry\cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-gradle-cache",
                Name="Кэш Gradle",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш сборок и артефактов Gradle (%UserProfile%\\.gradle\\caches). Настройки gradle.properties и проекты не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".gradle\caches")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-cursor-cache",
                Name="Cursor",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Cursor (Cache, CachedData, Code Cache, GPUCache). Расширения, настройки, авторизация и проекты не затрагиваются.",
                BlockingProcesses=new[]{"Cursor"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-windsurf-cache",
                Name="Windsurf",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляются только временные файлы кэша Windsurf (Cache, CachedData, Code Cache, GPUCache). Расширения, настройки, авторизация и проекты не затрагиваются.",
                BlockingProcesses=new[]{"Windsurf"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\GPUCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-ruff-cache",
                Name="Кэш Ruff",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш линтера Ruff (%LocalAppData%\\ruff\\cache). Проекты и конфигурации не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"ruff\cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-poetry-cache",
                Name="Кэш Poetry",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только локальный кэш пакетов Poetry (%LocalAppData%\\pypoetry\\Cache). Проекты и виртуальные окружения не затрагиваются.",
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"pypoetry\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-vs-component-cache",
                Name="Visual Studio ComponentModelCache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                Note="Удаляется только кэш MEF-компонентов Visual Studio (VisualStudio\\*\\ComponentModelCache). Настройки IDE, расширения и проекты не затрагиваются.",
                BlockingProcesses=new[]{"devenv"},
                Targets=new[]{CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,@"Microsoft\VisualStudio","ComponentModelCache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            }
        };

        static CleanupCategoryRule BrowserRule(string id,string name,string process,CleanupTargetSpec target,string note) {
            return new CleanupCategoryRule {
                Id=id,
                Name=name,
                Group=CleanupGroups.Browsers,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                Note=note,
                BlockingProcesses=new[]{process},
                Targets=new[]{target},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            };
        }

        internal static bool MatchesProfile(CleanupProfile ruleProfile,CleanupProfile activeProfile) {
            if(activeProfile==CleanupProfile.All)return true;
            if(activeProfile==CleanupProfile.Basic)return ruleProfile==CleanupProfile.Basic;
            if(activeProfile==CleanupProfile.GamerMedia)
                return ruleProfile==CleanupProfile.Basic || ruleProfile==CleanupProfile.GamerMedia;
            if(activeProfile==CleanupProfile.Developer)
                return ruleProfile==CleanupProfile.Basic || ruleProfile==CleanupProfile.Developer;
            return false;
        }

        internal static bool TryParseCliProfile(string value,out CleanupProfile profile) {
            profile=CleanupProfile.Basic;
            if(String.IsNullOrEmpty(value))return false;
            if(String.Equals(value,"basic",StringComparison.OrdinalIgnoreCase)) {profile=CleanupProfile.Basic;return true;}
            if(String.Equals(value,"gamer",StringComparison.OrdinalIgnoreCase)) {profile=CleanupProfile.GamerMedia;return true;}
            if(String.Equals(value,"dev",StringComparison.OrdinalIgnoreCase)) {profile=CleanupProfile.Developer;return true;}
            if(String.Equals(value,"all",StringComparison.OrdinalIgnoreCase)) {profile=CleanupProfile.All;return true;}
            return false;
        }

        internal static string ProfileKey(CleanupProfile profile) {
            if(profile==CleanupProfile.GamerMedia)return "gamer";
            if(profile==CleanupProfile.Developer)return "dev";
            if(profile==CleanupProfile.All)return "all";
            return "basic";
        }

        internal static string ProfileTitle(CleanupProfile profile) {
            if(profile==CleanupProfile.GamerMedia)return "Геймер и медиа";
            if(profile==CleanupProfile.Developer)return "Разработчик";
            if(profile==CleanupProfile.All)return "Все безопасные";
            return "Базовая";
        }

        internal static bool MatchesWildcard(string name,string pattern) {
            if(String.IsNullOrEmpty(name) || String.IsNullOrEmpty(pattern))return false;
            if(pattern.EndsWith('*')) {
                string prefix=pattern.Substring(0,pattern.Length-1);
                return prefix.Length>0 && name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);
            }
            return String.Equals(name,pattern,StringComparison.OrdinalIgnoreCase);
        }

        internal static ResolvedCategory Resolve(CleanupCategoryRule rule,string localPath,string roamingPath,
            Func<string,IEnumerable<string>> enumerateDirectories,CancellationToken token) {
            return Resolve(rule,localPath,roamingPath,null,enumerateDirectories,token);
        }

        internal static ResolvedCategory Resolve(CleanupCategoryRule rule,string localPath,string roamingPath,string userProfilePath,
            Func<string,IEnumerable<string>> enumerateDirectories,CancellationToken token) {
            token.ThrowIfCancellationRequested();
            var resolved=new ResolvedCategory{Rule=rule};
            var roots=new List<string>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var target in rule.Targets) {
                token.ThrowIfCancellationRequested();
                string baseDir=target.Base==CleanupRootBase.RoamingAppData?roamingPath:
                    target.Base==CleanupRootBase.UserProfile?userProfilePath:localPath;
                if(String.IsNullOrEmpty(baseDir))continue;
                string fullPath=Path.Combine(baseDir,target.RelativePath);
                if(!CleanupCore.Inside(fullPath,baseDir)) {
                    resolved.SkippedRoots.Add(fullPath);
                    continue;
                }
                if(target.Kind==CleanupTargetKind.StaticSubdir) {
                    if(rule.DefaultChecked) {
                        if(seen.Add(fullPath))roots.Add(fullPath);
                    } else if(AcceptDirectory(fullPath,resolved.SkippedRoots,allowMissing:true)) {
                        if(seen.Add(fullPath))roots.Add(fullPath);
                    }
                    continue;
                }
                if(!AcceptDirectory(fullPath,resolved.SkippedRoots,allowMissing:true))continue;
                int beforeCount=roots.Count;
                string problem=null;
                try {
                    foreach(string child in enumerateDirectories(fullPath)) {
                        token.ThrowIfCancellationRequested();
                        if(!AcceptDirectory(child,resolved.SkippedRoots,allowMissing:false))continue;
                        if(!CleanupCore.Inside(child,fullPath)) {
                            resolved.SkippedRoots.Add(child);
                            continue;
                        }
                        string name=Path.GetFileName(child);
                        if(target.Kind==CleanupTargetKind.WildcardChild) {
                            if(MatchesWildcard(name,target.Wildcard) && seen.Add(child))roots.Add(child);
                        } else if(target.Kind==CleanupTargetKind.ChildSubdirs) {
                            foreach(string sub in target.Subdirs) {
                                string candidate=Path.Combine(child,sub);
                                if(CleanupCore.Inside(candidate,child) &&
                                    AcceptDirectory(candidate,resolved.SkippedRoots,allowMissing:true) &&
                                    seen.Add(candidate))roots.Add(candidate);
                            }
                        } else if(target.Kind==CleanupTargetKind.FirefoxProfiles) {
                            foreach(string sub in target.Subdirs) {
                                string candidate=Path.Combine(child,sub);
                                if(CleanupCore.Inside(candidate,child) &&
                                    AcceptDirectory(candidate,resolved.SkippedRoots,allowMissing:true) &&
                                    seen.Add(candidate))roots.Add(candidate);
                            }
                        } else if(target.Kind==CleanupTargetKind.ChromiumProfiles) {
                            if(name=="Default" || ChromiumProfileName.IsMatch(name)) {
                                foreach(string sub in target.Subdirs) {
                                    string candidate=Path.Combine(child,sub);
                                    if(CleanupCore.Inside(candidate,child) &&
                                        AcceptDirectory(candidate,resolved.SkippedRoots,allowMissing:true) &&
                                        seen.Add(candidate))roots.Add(candidate);
                                }
                            }
                        }
                    }
                } catch(IOException e) {problem=e.Message;}
                catch(UnauthorizedAccessException e) {problem=e.Message;}
                if(problem!=null) {
                    if(roots.Count==beforeCount)resolved.SkippedRoots.Add(fullPath);
                    if(resolved.DiscoveryError==null)resolved.DiscoveryError=fullPath+": "+problem;
                }
            }
            resolved.Roots=roots.ToArray();
            return resolved;
        }

        internal static bool AcceptDirectory(string path,List<string> skipped,bool allowMissing) {
            try {using(FileGuard.HoldDirectory(path))return true;}
            catch(Win32Exception error) {
                if(allowMissing && (error.NativeErrorCode==2 || error.NativeErrorCode==3))return false;
            } catch(ArgumentException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            catch(IOException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            catch(UnauthorizedAccessException ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            if(skipped!=null)skipped.Add(path);
            return false;
        }
    }
}
