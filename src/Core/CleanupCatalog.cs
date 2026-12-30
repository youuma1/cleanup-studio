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
        internal static readonly string[] ChromiumCacheSubdirs=BrowserProfileInspector.ChromiumCacheDirs;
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
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"CrashDumps")},
                Extensions=new[]{".dmp"},
                Mode="",
                Days=30
            },
            new CleanupCategoryRule {
                Id="windows-wer-reports",
                Name="Отчёты об ошибках Windows (WER)",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\WER\ReportArchive"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\WER\ReportQueue")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="user-temp-logs",
                Name="Старые журналы Temp (.log, .etl, 14 дней)",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                Extensions=new[]{".log",".etl"},
                Mode="",
                Days=14
            },
            new CleanupCategoryRule {
                Id="windows-inet-cache",
                Name="Кэш Windows INetCache",
                Group=CleanupGroups.System,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\INetCache\IE"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\INetCache\Low\IE")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },

            // Браузеры (Basic)
            BrowserRule("browser-chrome","Chrome","chrome",CleanupTargetSpec.Chromium(@"Google\Chrome\User Data")),
            BrowserRule("browser-edge","Edge","msedge",CleanupTargetSpec.Chromium(@"Microsoft\Edge\User Data")),
            BrowserRule("browser-brave","Brave","brave",CleanupTargetSpec.Chromium(@"BraveSoftware\Brave-Browser\User Data")),
            BrowserRule("browser-vivaldi","Vivaldi","vivaldi",CleanupTargetSpec.Chromium(@"Vivaldi\User Data")),
            BrowserRule("browser-yandex","Яндекс Браузер","browser",CleanupTargetSpec.Chromium(@"Yandex\YandexBrowser\User Data")),
            BrowserRule("browser-firefox","Firefox","firefox",CleanupTargetSpec.Firefox(@"Mozilla\Firefox\Profiles")),
            new CleanupCategoryRule {
                Id="browser-opera",
                Name="Opera / Opera GX",
                Group=CleanupGroups.Browsers,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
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
                BlockingProcesses=new[]{"Arc"},
                Targets=new[]{
                    CleanupTargetSpec.Chromium(@"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4\LocalCache\Local\Arc\User Data"),
                    CleanupTargetSpec.Chromium(@"Arc\User Data")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            BrowserRule("browser-zen","Zen Browser","zen",CleanupTargetSpec.Firefox(@"zen\Profiles")),
            BrowserRule("browser-librewolf","LibreWolf","librewolf",CleanupTargetSpec.Firefox(@"LibreWolf\Profiles")),

            // Графика и игры (GamerMedia)
            new CleanupCategoryRule {
                Id="gpu-directx-shaders",
                Name="Кэш шейдеров DirectX",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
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
                BlockingProcesses=EmptyStrings,
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache Files")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="media-blender-cache",
                Name="Blender Cache",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"blender"},
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Blender Foundation\Blender\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="media-capcut-cache",
                Name="CapCut Cache",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"CapCut"},
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"CapCut\User Data\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-roblox-cache",
                Name="Roblox Cache",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"RobloxPlayerBeta"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Roblox\Downloads"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Roblox\logs")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="game-riot-cache",
                Name="Riot Client Cache",
                Group=CleanupGroups.GraphicsAndGames,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"RiotClientServices"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Riot Games\Riot Client\Logs"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Riot Games\Riot Client\Data\Cache")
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
            new CleanupCategoryRule {
                Id="app-zoom-cache",
                Name="Zoom",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"Zoom"},
                Targets=new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Zoom\logs"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Zoom\data\WebviewCache")
                },
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="app-viber-cache",
                Name="Viber",
                Group=CleanupGroups.MessengersAndMedia,
                Profile=CleanupProfile.GamerMedia,
                DefaultChecked=false,
                BlockingProcesses=new[]{"Viber"},
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"ViberPC\cache")},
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
                BlockingProcesses=new[]{"devenv"},
                Targets=new[]{CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,@"Microsoft\VisualStudio","ComponentModelCache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-maven-cache",
                Name="Maven Repository Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".m2\repository")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-playwright-cache",
                Name="Playwright Browsers Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"ms-playwright")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-deno-cache",
                Name="Deno Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"deno")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-flutter-pub-cache",
                Name="Flutter / Dart Pub Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Pub\Cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-conda-pkgs-cache",
                Name="Conda Packages Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".conda\pkgs")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-sccache-cache",
                Name="sccache Compiler Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Mozilla\sccache\cache")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            },
            new CleanupCategoryRule {
                Id="dev-composer-cache",
                Name="PHP Composer Cache",
                Group=CleanupGroups.Development,
                Profile=CleanupProfile.Developer,
                DefaultChecked=false,
                BlockingProcesses=EmptyStrings,
                Targets=new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Composer\files")},
                Extensions=EmptyStrings,
                Mode="",
                Days=7
            }
        };

        static CleanupCategoryRule BrowserRule(string id,string name,string process,CleanupTargetSpec target) {
            return new CleanupCategoryRule {
                Id=id,
                Name=name,
                Group=CleanupGroups.Browsers,
                Profile=CleanupProfile.Basic,
                DefaultChecked=false,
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
