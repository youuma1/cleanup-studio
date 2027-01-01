<div align="center">

<img src="assets/icon.svg" alt="Иконка Cleanup Studio" width="84" height="84" />

# Cleanup Studio

**Анализатор диска, Универсальный центр обновлений, AI Radar и обратимые твики для Windows**

*Одно компактное open-source приложение для Windows 10/11 — без прав администратора (`asInvoker`), ноль телеметрии, обратимый карантин, лицензия MIT.*

[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release&color=14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Лицензия MIT](https://img.shields.io/badge/license-MIT-3b82f6)](LICENSE)
[![Windows 10/11 x64 | ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64](https://img.shields.io/badge/Lite%20x64-~1.2%20MB-0ea5e9)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Демо в браузере](https://img.shields.io/badge/Interactive%20Demo-Открыть%20в%20браузере-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

[English](README.md) · **[Скачать для Windows](#скачать-и-выбрать-сборку)** · **[Интерактивное демо](https://youuma1.github.io/cleanup-studio/demo/)** · [Сайт на русском](https://youuma1.github.io/cleanup-studio/?lang=ru) · [История изменений](CHANGELOG.md) · [Безопасность](SECURITY.md)

<br />

<img src="docs/media/social-preview.png" alt="Баннер Cleanup Studio" width="900" />

</div>

---

## Скачать и выбрать сборку

| Ваш компьютер с Windows | Скачать | Когда выбирать эту сборку |
| --- | --- | --- |
| **Windows 10/11 (Intel / AMD x64)** — **Рекомендуется** | **[CleanupStudio-2.4.0-Setup-x64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/CleanupStudio-2.4.0-Setup-x64.exe)** | Современный установщик Inno Setup (для текущего пользователя без UAC по умолчанию, опционально для всех, ярлыки в меню «Пуск», сохраняет данные при удалении). Нужен WebView2. |
| **Windows на ARM (Snapdragon / ARM64)** | **[CleanupStudio-2.4.0-Setup-arm64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/CleanupStudio-2.4.0-Setup-arm64.exe)** | Установщик для ARM64 (собран и подтверждён в CI; проверка на физическом ARM64 ещё предстоит). |
| **Портативная x64** (автономная) | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Standalone-x64.zip)** | Распакуйте и запустите `Cleanup Studio.exe`. Включает .NET 10; нужен WebView2. |
| **Портативная ARM64** (автономная) | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Standalone-arm64.zip)** | Автономный портативный архив для ARM64. |
| **Lite x64** (~1,2 МБ) | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Lite-x64.zip)** | Полная версия приложения; использует уже установленный **.NET 10 Desktop Runtime (x64)** + WebView2. |
| **Lite ARM64** (~1,1 МБ) | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/Lite-arm64.zip)** | Полная версия для ARM64; нужен **.NET 10 Desktop Runtime (ARM64)** + WebView2. |
| **Scoop** | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket` <br /> `scoop install cleanup-studio` | Ставит Standalone-архив с закреплёнными SHA-256. |
| **WinGet** | [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663) | Провалидированные манифесты лежат в [`packaging/winget/`](packaging/winget/), заявка на проверке. |

> **Актуальный релиз · v2.4.0.** Пользователи **v2.3.0** могут обновиться через встроенное самообновление или скачать v2.4.0 напрямую. Переход с **v2.2.0** требует **однократного ручного обновления** (в v2.2.0 были ошибки в `ApplyInstaller`, `ApplyPortable` и WUA COM). Подробности — в [`CHANGELOG.md`](CHANGELOG.md).
>
> **SmartScreen и проверка подлинности:** релизные файлы **пока не подписаны Authenticode**, поэтому SmartScreen может предупредить при первом запуске. Сверьте контрольные суммы по [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/SHA256SUMS.txt), CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/download/v2.4.0/inputs.cdx.json), 73 зафиксированных компонента) и GitHub Artifact Attestations:
>
> ```powershell
> Get-FileHash -Algorithm SHA256 .\CleanupStudio-2.4.0-Setup-x64.exe
> gh attestation verify .\CleanupStudio-2.4.0-Setup-x64.exe -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
> ```
>
> *(Пометка VirusTotal: 29.12.2026 Bkav Pro отметил v2.1.0 `Lite-x64.zip` 1/68 как W32.Malware.22154A28; файлы v2.4.0 в VirusTotal не загружались. См. [политику подписи кода](docs/CODE_SIGNING_POLICY.md).)*

---

## Попробуйте за 30 секунд — прямо в браузере

Хотите сначала посмотреть интерфейс? **[Откройте офлайн-демо в браузере](https://youuma1.github.io/cleanup-studio/demo/)** (100% синтетические данные, ноль сетевых запросов):

[Умная очистка](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Disk X-Ray](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Центр обновлений](https://youuma1.github.io/cleanup-studio/demo/#updates) · [AI Radar](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Твики Windows](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

### Скриншоты (тёмная и светлая темы)

| Главная панель (тёмная тема) | Главная панель (светлая тема) |
| --- | --- |
| ![Главная панель Cleanup Studio, тёмная тема](docs/screenshots/dashboard.png) | ![Главная панель Cleanup Studio, светлая тема](docs/screenshots/light-theme.png) |

| Disk X-Ray · карта, спектр и счётчики | Универсальный Центр обновлений · 25 групп |
| --- | --- |
| ![Карта диска Disk X-Ray](docs/screenshots/disk-treemap.png) | ![Универсальный Центр обновлений](docs/screenshots/updates.png) |

| AI Radar · метаданные GGUF, VRAM и дубликаты | Обратимые твики Windows и точный откат |
| --- | --- |
| ![AI Radar](docs/screenshots/ai-radar.png) | ![Твики Windows](docs/screenshots/tweaks-undo.png) |

| Инспектор кэшей разработчика и шейдеров | Детектив игровой библиотеки |
| --- | --- |
| [![Инспектор кэшей разработчика](docs/screenshots/dev-inspector.png)](docs/screenshots/dev-inspector.png) | [![Детектив игровой библиотеки](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) |

[Резервы системы и готовность](docs/screenshots/system-readiness.png) · [Карточка результата без имён и путей](docs/screenshots/share-card.png)

Лента операций открывает выбранную группу в центре отмены, показывает заполненность журнала с баннерами предупреждения (`>= 80%`) и паузы (`100%`, без влияния на центр отмены) и позволяет вручную подрезать старые завершённые записи. Лента поддерживает фильтры по разделу, статусу и периоду, а также экспорт без полей со свободным текстом. Центр обновлений показывает порядок выполнения очереди и планируемые снимки. В Disk X-Ray доступны пресеты и навигация стрелками.

В локальной сборке **«Состояние Cleanup Studio»** и [команда `--self-check`](docs/CLI.md) сверяют резервные копии реестра и задач с журналами, проверяют ссылки перенесённых моделей и индекс карантина. Сброс устаревших кэшей сохраняет все данные отката.

В автозагрузке видны сведения об офлайн-подписях SendTo и ShellNew. Отключение отдельных пользовательских шаблонов `NullFile`, `FileName`, двоичных `Data` и ограниченного набора `Command` требует подтверждения и проверенной копии UTF-16. Восстановление доступно в центре отмены. В обновлениях нажмите на число напоминаний, чтобы сбросить напоминание, продлить его на 14, 30 или 90 дней либо снять локальное ограничение. Автоматического снятия нет.

Также доступны экспорт скрипта аудита, история снимков автозагрузки со сравнением без личных путей и сверка версий WinGet с профилем переноса.

В локальной сборке [«Состояние Cleanup Studio»](docs/screenshots/self-diagnostics.png) проверяет данные приложения и показывает устаревшие кэши. [Дашборд](docs/screenshots/dashboard.png) показывает расхождения с закреплённым «Чистым стартом», а [треемап](docs/screenshots/disk-treemap.png) отмечает жёсткие ссылки, облачные и разреженные файлы. Диагностика различает доступные настройки MSIX и обычной установки WinGet без запуска менеджера.

В локальной сборке [Dev Space](docs/screenshots/dev-git.png) переносит выбранные Python-окружения без привязки к проекту в корзину приложения. При частичном переносе всю группу можно восстановить из карточки результата. В «Резервах системы» есть предпросмотр битых ассоциаций и удаление значения команды после проверенного .reg-бэкапа. [Диагностика источников](docs/screenshots/update-sources.png) показывает локальные настройки WinGet, Chocolatey и Scoop. В [Центре доверия](docs/screenshots/trust-diff.png) можно сравнить два обезличенных диагностических архива.

---

### В локальной сборке

[Сценарии обслуживания](docs/screenshots/dashboard.png) сначала выполняют только предпросмотр по кэшам, правилам, Dev Space, AI Radar, автозагрузке и обновлениям, а затем предлагают пошаговое подтверждение без фоновых служб.

Disk X-Ray получил виртуализированную прокрутку списков, составные умные фильтры (`*.vhdx >10gb >90d`), цветные бейджи изменений на дереве, закладки папок и постоянный SHA-256 кэш для быстрого повторного поиска дубликатов.

AI Radar добавляет определение мультимодальных связок (`mmproj`), read-only аудит хранилища Ollama (исправные и повреждённые манифесты, осиротевшие слои), планировщик переноса `OLLAMA_MODELS` / `HF_HOME`, проверенный перенос каталогов через NTFS/ReFS junction с журналом отката и пресеты контекста `4K`/`8K`/`32K`/`128K`.

Центр автозагрузки поддерживает локализацию имён расширений `__MSG__` с понятными тегами прав доступа, read-only аудит расширений контекстного меню Проводника (с проверкой подписей), группировку по издателю и честную эвристическую оценку влияния. Программы и обновления получили измерение места приложения по клику, политики обновлений, проверку свободного места до запуска, расшифровку ошибок MSI/WinGet и экспорт инвентаря в JSON/CSV/HTML. Автономный HTML-отчёт оформлен под печать A4 со встроенными SVG-графиками и строгой CSP без внешних ресурсов.

[Dev Space](docs/screenshots/dev-git.png) проверяет доверенные Git-проекты, показывает Docker `system df`, диски WSL2 `.vhdx` и кэши пакетных менеджеров. [Проверьте правило очистки](docs/screenshots/cleanup-rules.png) по маске и возрасту файлов (глубина 0–8), изучите [Центр отмены](docs/screenshots/recovery.png), [сравните снимки автозагрузки](docs/screenshots/startup-diff.png) и [проверьте профиль окружения](docs/screenshots/environment-preview.png) без применения изменений.

После сканирования [сохраните выбранные категории](docs/screenshots/cleanup-selection.png) для каждого из четырёх профилей очистки. При следующем сканировании восстановите выбор и проверьте доступные категории и текущий объём. Безвозвратное удаление и Корзина Windows в набор не входят.

На Обзоре можно [сравнить свободное место за две даты](docs/screenshots/space-history.png). В [ИИ-радаре](docs/screenshots/ai-radar.png) меняйте длину контекста и точность KV-кэша, чтобы сравнить примерный расход памяти у разных вариантов модели. Совпадение имён само по себе не подтверждает дубликат.

**В разработке · Центр обновлений, здоровье системы и диагностика** — [Диагностика источников](docs/screenshots/update-sources.png) показывает окружения Python и раздельные глобальные префиксы Node, доступна проверка зависимостей `pip check`, в Истории есть команды отката (`WinGet`, `pip`, `npm`, `pnpm`, `uv`, `pipx`, `Bun`, `Deno`, `Chocolatey`), для opt-in релизов GitHub работает загрузка ассета с проверкой `SHA256SUMS` (без автозапуска), в разделе [Здоровье системы и профили браузеров](docs/screenshots/system-readiness.png) показаны флаги перезагрузки, статус Defender, состояние дисков, подсказки по `WinSxS`/точкам восстановления и защищённые данные профилей браузеров, в Центре доверия и CLI появился обезличенный `Support Bundle` (`--support-bundle`), в Disk X-Ray добавлены дедупликация жёстких ссылок NTFS, история `Alt+←`/`Alt+→` и экспорт среза (CSV/JSON), а в AI Radar — папки компонентов ComfyUI / Stable Diffusion WebUI и хранилища GPT4All / Jan / KoboldCpp / InvokeAI. [Примеры CLI](docs/CLI.md) помогут выгрузить отчёт.

## Возможности Cleanup Studio

**В локальной сборке, ещё не опубликовано.** После сканирования откройте [план освобождения места](docs/screenshots/space-plan.png). Он считает файл один раз и исключает из оценки жёсткие ссылки и облачные файлы. [Сравнение версий установщиков](docs/screenshots/installers.png) ничего не выбирает автоматически. [Проверка платформы](docs/screenshots/system-readiness.png) запускается по кнопке.

| Раздел | Что умеет |
| --- | --- |
| **Disk X-Ray и прогноз** | Параллельный обход для SSD/NVMe (последовательный на HDD/USB), HiDPI Treemap и Sunburst, логический и физический (`PhysicalBytes`) размер разреженных/сжатых файлов, защита облачных заглушек OneDrive, реальное число файлов и папок в `StorageSpectrum`, чипы топ-12 расширений внутри «Прочее», фильтры крупных файлов (тип/размер/расширение/возраст), переход **«Найти дубликаты здесь»**, **«Куда делось место?»** (отдельно показывает и выросшие, и уменьшившиеся папки), а также устойчивый к выбросам прогноз **Тейла–Сена**. |
| **Универсальный Центр обновлений** | **25 групп источников** в одной очереди: WinGet + 19 CLI-менеджеров, а также Windows Update и драйверы (WUA COM), базы Defender, WSL 2 и read-only системные компоненты; живой этап/% и сворачиваемый очищенный лог во время обновления, показ `было → стало`, точечное пересканирование только обновлённых источников, приоритет безопасных обновлений (`patch`/`minor` раньше `major`), исключение драйверов из массовых действий, закрепления, примечания к релизам и История. |
| **AI Radar** | Единый сканер для **Ollama** (граф общих блобов и fail-closed поиск осиротевших блобов), **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub и Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only), **ComfyUI** (`output` строго защищён), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp** и кэшей **vLLM / PyTorch / Triton / CUDA / AI IDE**; парсер заголовков GGUF v2/v3 без зависимостей, расчёт размещения в VRAM/RAM через DXGI, потоковое отображение найденных моделей и быстрый отменяемый SHA-256 поиск дублей с буфером 1 МиБ. |
| **Очистка, «Умные загрузки» и Dev Space** | **72 безопасные категории очистки** в 4 профилях (`Basic`, `GamerMedia`, `Developer`, `All`) с прогрессом по шагам и байтам, карточкой **«Что сбрасывается»**, экспортом HTML/JSON, разбором тяжёлых загрузок, очисткой артефактов сборки по манифестам (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml`, `build.zig`) и строго read-only обзором Docker/WSL2 `.vhdx`. |
| **Дубликаты, карантин и «Отмена»** | Адаптивный для SSD/HDD поиск дубликатов (3-точечный + полный SHA-256) с явным выбором оригинала; устойчивый к сбоям журналируемый **карантин** (`Prepared → Moved → Committed`) с проверкой SHA-256 и единой лентой отмены для карантина, автозагрузки и твиков HKCU. |
| **Игры, автозагрузка, Store и твики** | Разбор библиотек Steam (`appmanifest_*.acf` + резервное чтение `LastPlayed` из `localconfig.vdf`), Epic, GOG, Ubisoft, EA и Xbox (Игра / Workshop / Шейдеры); автозагрузка с офлайн-проверкой подписей Authenticode + каталог Windows (`CatRoot`), планировщиком и `RunOnce`; безопасный просмотр AppX; **53 обратимых твика HKCU + 3 read-only диагностики AI** с компактными быстрыми профилями, детектором дрейфа и побайтовым откатом реестра. |
| **Центр доверия, CLI и 9 языков** | Проверки ACL FileGuard, прав процесса и фильтра WebView2, самообновление по запросу с проверкой SHA-256, отчёты HTML/JSON schema v2 с `Privacy Mode`, read-only CLI (`docs/CLI.md`) и **9 встроенных Brotli-языков** (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`). |

---

## Сравнение с другими инструментами

| Возможность | Cleanup Studio | UniGetUI | WizTree | WinDirStat | BleachBit |
| --- | :---: | :---: | :---: | :---: | :---: |
| Открытый исходный код | MIT | GPL v3 | Закрытый | GPL v3 | GPL v3 |
| Без прав администратора (`asInvoker`) | Да | Частично | MFT требует UAC | Частично | Частично |
| 20 менеджеров пакетов + Windows Update, драйверы, Defender, WSL, компоненты | Да (**25 групп**) | Только менеджеры | — | — | — |
| Карта диска + сравнение снимков + прогноз | Да | — | Быстрее через NTFS MFT | Только карта | — |
| Локальный AI Radar + граф общих блобов | Да | — | — | — | — |
| Обратимый карантин + побайтовый откат твиков HKCU | Да | — | — | — | Удаление / шредер |
| 53 обратимых твика Windows + детектор дрейфа | Да | — | — | — | — |
| Portable ~1,2 МБ Lite + SBOM + attestations + демо | Да | Установщик | Portable | Portable | Portable |

> **Честно о компромиссах:** **WizTree** быстрее на чистом чтении NTFS MFT за счёт запуска с правами администратора. **UniGetUI** предлагает более широкие сценарии установки и удаления пакетов. **BleachBit** содержит больше чистильщиков под отдельные программы. Cleanup Studio остаётся `asInvoker`, ставит во главу угла обратимый карантин и явный предпросмотр, объединяя диск, обновления, AI-модели, очистку и твики в одном компактном приложении.

---

## Безопасность, приватность и ноль телеметрии

Подробности — в [`docs/architecture.md`](docs/architecture.md) и [`SECURITY.md`](SECURITY.md):

- **Без прав администратора по умолчанию (`asInvoker`):** приложение работает с обычным токеном пользователя. Точечный UAC запрашивается только для одиночных подтверждённых действий (Windows Update, драйверы, Defender, WSL, автозагрузка для всех пользователей, обновление machine-scope Setup).
- **Ноль фоновой телеметрии:** никакой аналитики, аккаунтов, отправки дампов и фоновых запросов при запуске. Проверки пакетов запускаются вручную; проверка новых релизов включается по желанию (не чаще раза в 24 часа) и сверяется с `SHA256SUMS.txt`.
- **Zero-Network WebView2 и `FileGuard`:** встроенный UI отдаётся строго с `https://app.cleanupstudio.localhost/` при жёстком CSP (`connect-src 'none'`), без `innerHTML`/`{@html}`/`eval`, с привязкой P/Invoke к `System32`, удержанием дескрипторов каталогов против junction/reparse/облачной подгрузки и запуском внешних утилит строго через `UseShellExecute = false` + `ArgumentList`.

---

## CLI

Read-only сканирования, снимки, проверка целостности карантина и отчёты без запуска WebView2 (полный справочник — в **[`docs/CLI.md`](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --snapshot ai-report --format markdown --redact | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
& '.\Cleanup Studio.exe' --apps-json --privacy --output .\apps.json
& '.\Cleanup Studio.exe' --startup-json --privacy --output .\startup.json
```

---

## Ограничения и честные оговорки

- Суммы Disk X-Ray логические и включают облачные заглушки; разреженные и сжатые файлы могут занимать меньше места на диске. Перенос в карантин освобождает место только после окончательного удаления.
- Портативное самообновление отклоняет пути длиной ≥ `MAX_PATH` (260 символов) ещё до загрузки; перенесите портативную папку в более короткий путь или обновитесь вручную.
- Реальные установки, удаление программ, очистка пользовательских файлов и твики реестра проверяются на изолированных синтетических фикстурах, а не на живых личных данных. Установщики собираются и аттестуются в CI через Inno Setup 6.7.1; физическое железо ARM64, тома ReFS и живой прогон Setup/WUA в Windows Sandbox остаются вне локальной автоматизации.

## Сборка из исходников

См. [`CONTRIBUTING.md`](CONTRIBUTING.md). Запустите `.\Build.ps1 -Runtime all` в Windows PowerShell 5.1 для проверки `svelte-check`, сборки Vite, `CoreAndBridge.Tests`, публикации `Standalone` и `Lite` (`x64` / `ARM64`), упаковки `Source.zip`, обновления `inputs.cdx.json` и генерации `SHA256SUMS.txt`. Исходный код — [лицензия MIT](LICENSE); [сторонние уведомления](THIRD-PARTY-NOTICES.md) действуют отдельно.

| Каталог | Назначение |
| --- | --- |
| [`src/App`](src/App/) | Оболочка Windows, CLI, самообновление, иконки/трей и мост WebView2 |
| [`src/Core`](src/Core/) | Ядро без зависимостей: анализ диска, источники обновлений, AI Radar, FileGuard и очистка |
| [`ui`](ui/) | Интерфейс Svelte 5 + TypeScript и синтетическое офлайн-демо |
| [`locales`](locales/) | 9 встроенных Brotli-словарей (1 023 синхронизированных ключа) |
| [`tests`](tests/) | Набор .NET-тестов, нативная матрица WebView2 и Playwright-наборы демо |
| [`installer`](installer/) | Локализованный установщик Inno Setup 6.7.1 (`modern dynamic`) и светлая/тёмная графика |
| [`packaging`](packaging/) | Манифесты WinGet и Scoop, уведомления о сторонних лицензиях |
| [`docs`](docs/) | Лендинг, офлайн-демо, скриншоты, архитектура и справочник CLI |
