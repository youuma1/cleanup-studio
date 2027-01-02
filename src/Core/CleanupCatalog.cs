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
            Rule("user-temp-files", "Временные файлы пользователя (.tmp, .temp)", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                defaultChecked: true,
                extensions: new[]{".tmp",".temp"}),
            Rule("user-temp-folders", "Старые подпапки Temp", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                mode: "OldFolders"),
            Rule("windows-thumbnails", "Миниатюры Windows", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\Explorer")},
                mode: "Thumbnails"),
            Rule("app-crash-dumps", "Старые дампы сбоев приложений (.dmp, 30 дней)", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"CrashDumps")},
                extensions: new[]{".dmp"},
                days: 30),
            Rule("windows-wer-reports", "Отчёты об ошибках Windows (WER)", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\WER\ReportArchive"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\WER\ReportQueue")
                }),
            Rule("user-temp-logs", "Старые журналы Temp (.log, .etl, 14 дней)", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"Temp")},
                extensions: new[]{".log",".etl"},
                days: 14),
            Rule("windows-inet-cache", "Кэш Windows INetCache", CleanupGroups.System, CleanupProfile.Basic,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\INetCache\IE"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\Windows\INetCache\Low\IE")
                }),

            // Браузеры (Basic)
            BrowserRule("browser-chrome","Chrome","chrome",CleanupTargetSpec.Chromium(@"Google\Chrome\User Data")),
            BrowserRule("browser-edge","Edge","msedge",CleanupTargetSpec.Chromium(@"Microsoft\Edge\User Data")),
            BrowserRule("browser-brave","Brave","brave",CleanupTargetSpec.Chromium(@"BraveSoftware\Brave-Browser\User Data")),
            BrowserRule("browser-vivaldi","Vivaldi","vivaldi",CleanupTargetSpec.Chromium(@"Vivaldi\User Data")),
            BrowserRule("browser-yandex","Яндекс Браузер","browser",CleanupTargetSpec.Chromium(@"Yandex\YandexBrowser\User Data")),
            BrowserRule("browser-firefox","Firefox","firefox",CleanupTargetSpec.Firefox(@"Mozilla\Firefox\Profiles")),
            Rule("browser-opera", "Opera / Opera GX", CleanupGroups.Browsers, CleanupProfile.Basic,
                targets: new[]{
                    CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,"Opera Software","Cache","Code Cache","GPUCache"),
                    CleanupTargetSpec.Chromium(@"Opera Software\Opera Stable"),
                    CleanupTargetSpec.Chromium(@"Opera Software\Opera GX Stable")
                },
                blockingProcesses: new[]{"opera"}),
            Rule("browser-arc", "Arc", CleanupGroups.Browsers, CleanupProfile.Basic,
                targets: new[]{
                    CleanupTargetSpec.Chromium(@"Packages\TheBrowserCompany.Arc_ttt1ap7aakyb4\LocalCache\Local\Arc\User Data"),
                    CleanupTargetSpec.Chromium(@"Arc\User Data")
                },
                blockingProcesses: new[]{"Arc"}),
            BrowserRule("browser-zen","Zen Browser","zen",CleanupTargetSpec.Firefox(@"zen\Profiles")),
            BrowserRule("browser-librewolf","LibreWolf","librewolf",CleanupTargetSpec.Firefox(@"LibreWolf\Profiles")),

            // Графика и игры (GamerMedia)
            Rule("gpu-directx-shaders", "Кэш шейдеров DirectX", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"D3DSCache")}),
            Rule("gpu-nvidia-shaders", "Кэш шейдеров NVIDIA", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\DXCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\GLCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA\OptixCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NVIDIA Corporation\NV_Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@"AppData\LocalLow\NVIDIA\PerDriverVersion\DXCache")
                }),
            Rule("gpu-amd-shaders", "Кэш шейдеров AMD", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\DxCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\GLCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\DxcCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"AMD\VkCache")
                }),
            Rule("game-steam-cache", "Кэш Steam", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Steam\htmlcache")},
                blockingProcesses: new[]{"steam","steamwebhelper"}),
            Rule("game-epic-webcache", "Кэш Epic Games Launcher", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.WildcardChild(CleanupRootBase.LocalAppData,@"EpicGamesLauncher\Saved","webcache*"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"EpicGamesLauncher\Saved\Logs")
                },
                blockingProcesses: new[]{"EpicGamesLauncher"}),
            Rule("gpu-intel-shaders", "Кэш шейдеров Intel", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Intel\ShaderCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Intel\D3DSCache")
                }),
            Rule("game-battlenet-cache", "Кэш Battle.net", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Battle.net\BrowserCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Battle.net\Cache")
                },
                blockingProcesses: new[]{"Battle.net"}),
            Rule("game-ea-cache", "Кэш EA App", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\CEF\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Electronic Arts\EA Desktop\Logs")
                },
                blockingProcesses: new[]{"EADesktop"}),
            Rule("game-ubisoft-cache", "Кэш Ubisoft Connect", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Ubisoft Game Launcher\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Ubisoft Game Launcher\logs")
                },
                blockingProcesses: new[]{"upc"}),
            Rule("game-gog-cache", "Кэш GOG Galaxy", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"GOG.com\Galaxy\webcache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"GOG.com\Galaxy\Cache")
                },
                blockingProcesses: new[]{"GalaxyClient"}),
            Rule("media-obs-logs", "Старые логи OBS Studio (> 14 дней)", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obs-studio\logs")},
                blockingProcesses: new[]{"obs64","obs32"},
                extensions: new[]{".txt",".log"},
                days: 14),
            Rule("media-adobe-cache", "Adobe Media Cache", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Adobe\Common\Media Cache Files")
                }),
            Rule("media-blender-cache", "Blender Cache", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Blender Foundation\Blender\Cache")},
                blockingProcesses: new[]{"blender"}),
            Rule("media-capcut-cache", "CapCut Cache", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"CapCut\User Data\Cache")},
                blockingProcesses: new[]{"CapCut"}),
            Rule("game-roblox-cache", "Roblox Cache", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Roblox\Downloads"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Roblox\logs")
                },
                blockingProcesses: new[]{"RobloxPlayerBeta"}),
            Rule("game-riot-cache", "Riot Client Cache", CleanupGroups.GraphicsAndGames, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Riot Games\Riot Client\Logs"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Riot Games\Riot Client\Data\Cache")
                },
                blockingProcesses: new[]{"RiotClientServices"}),

            // Мессенджеры и медиа (GamerMedia)
            Rule("app-discord-cache", "Discord", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discord\GPUCache")
                },
                blockingProcesses: new[]{"Discord"}),
            Rule("app-discord-ptb-cache", "Discord PTB", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordptb\GPUCache")
                },
                blockingProcesses: new[]{"DiscordPTB"}),
            Rule("app-telegram-cache", "Кэш Telegram Desktop", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Telegram Desktop\tdata\user_data\cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Telegram Desktop\tdata\user_data\media_cache")
                },
                blockingProcesses: new[]{"Telegram"}),
            Rule("app-spotify-cache", "Кэш Spotify", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Spotify\Data"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Spotify\Storage")
                },
                blockingProcesses: new[]{"Spotify"}),
            Rule("app-webview2-cache", "Кэш Microsoft Edge WebView2", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Microsoft\EdgeWebView\User Data\Default\GPUCache")
                }),
            Rule("app-slack-cache", "Slack", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Slack\GPUCache")
                },
                blockingProcesses: new[]{"slack"}),
            Rule("app-msteams-cache", "Microsoft Teams (MSIX)", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\GPUCache")
                },
                blockingProcesses: new[]{"ms-teams"}),
            Rule("app-notion-cache", "Notion", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Notion\GPUCache")
                },
                blockingProcesses: new[]{"Notion"}),
            Rule("app-figma-cache", "Figma", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Figma\GPUCache")
                },
                blockingProcesses: new[]{"Figma"}),
            Rule("app-obsidian-cache", "Obsidian", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"obsidian\GPUCache")
                },
                blockingProcesses: new[]{"obsidian"}),
            Rule("app-claude-cache", "Claude Desktop", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Claude\GPUCache")
                },
                blockingProcesses: new[]{"Claude"}),
            Rule("app-discord-canary-cache", "Discord Canary", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"discordcanary\GPUCache")
                },
                blockingProcesses: new[]{"DiscordCanary"}),
            Rule("app-zoom-cache", "Zoom", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Zoom\logs"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Zoom\data\WebviewCache")
                },
                blockingProcesses: new[]{"Zoom"}),
            Rule("app-viber-cache", "Viber", CleanupGroups.MessengersAndMedia, CleanupProfile.GamerMedia,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"ViberPC\cache")},
                blockingProcesses: new[]{"Viber"}),

            // Разработка (Developer)
            Rule("dev-vscode-cache", "Visual Studio Code", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\GPUCache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code\Code Cache")
                },
                blockingProcesses: new[]{"Code"}),
            Rule("dev-vscode-insiders-cache", "VS Code Insiders", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Code - Insiders\GPUCache")
                },
                blockingProcesses: new[]{"Code - Insiders"}),
            Rule("dev-npm-cache", "Кэш npm", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"npm-cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,"npm-cache")
                }),
            Rule("dev-pip-cache", "Кэш pip", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"pip\Cache")}),
            Rule("dev-nuget-cache", "Кэш NuGet (HTTP/v3)", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NuGet\v3-cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"NuGet\plugins-cache")
                }),
            Rule("dev-jetbrains-cache", "Кэш и логи JetBrains", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,"JetBrains","caches","log")}),
            Rule("dev-uv-cache", "Кэш uv", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"uv\cache")}),
            Rule("dev-pnpm-cache", "Кэш pnpm", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"pnpm-cache")}),
            Rule("dev-yarn-cache", "Кэш Yarn", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Yarn\Cache")}),
            Rule("dev-bun-cache", "Кэш Bun", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".bun\install\cache")}),
            Rule("dev-go-build-cache", "Кэш сборок Go", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"go-build")}),
            Rule("dev-cargo-cache", "Кэш реестра Cargo", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".cargo\registry\cache")}),
            Rule("dev-gradle-cache", "Кэш Gradle", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".gradle\caches")}),
            Rule("dev-cursor-cache", "Cursor", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Cursor\GPUCache")
                },
                blockingProcesses: new[]{"Cursor"}),
            Rule("dev-windsurf-cache", "Windsurf", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\CachedData"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\Code Cache"),
                    CleanupTargetSpec.Static(CleanupRootBase.RoamingAppData,@"Windsurf\GPUCache")
                },
                blockingProcesses: new[]{"Windsurf"}),
            Rule("dev-ruff-cache", "Кэш Ruff", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"ruff\cache")}),
            Rule("dev-poetry-cache", "Кэш Poetry", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"pypoetry\Cache")}),
            Rule("dev-vs-component-cache", "Visual Studio ComponentModelCache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.ChildSubdirs(CleanupRootBase.LocalAppData,@"Microsoft\VisualStudio","ComponentModelCache")},
                blockingProcesses: new[]{"devenv"}),
            Rule("dev-maven-cache", "Maven Repository Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".m2\repository")}),
            Rule("dev-playwright-cache", "Playwright Browsers Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"ms-playwright")}),
            Rule("dev-deno-cache", "Deno Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,"deno")}),
            Rule("dev-flutter-pub-cache", "Flutter / Dart Pub Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Pub\Cache")}),
            Rule("dev-conda-pkgs-cache", "Conda Packages Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.UserProfile,@".conda\pkgs")}),
            Rule("dev-sccache-cache", "sccache Compiler Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Mozilla\sccache\cache")}),
            Rule("dev-composer-cache", "PHP Composer Cache", CleanupGroups.Development, CleanupProfile.Developer,
                targets: new[]{CleanupTargetSpec.Static(CleanupRootBase.LocalAppData,@"Composer\files")})
        };

        static CleanupCategoryRule Rule(string id,string name,string group,CleanupProfile profile,
            CleanupTargetSpec[] targets,bool defaultChecked=false,string[] blockingProcesses=null,
            string[] extensions=null,string mode="",int days=7)=>new() {
            Id=id,Name=name,Group=group,Profile=profile,DefaultChecked=defaultChecked,
            BlockingProcesses=blockingProcesses??EmptyStrings,Targets=targets,Extensions=extensions??EmptyStrings,Mode=mode,Days=days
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
