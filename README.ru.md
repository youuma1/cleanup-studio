[English](README.md) · **[Скачать для Windows](#скачать-и-выбрать-сборку)** · **[Попробовать в браузере](https://youuma1.github.io/cleanup-studio/demo/)** · [Сайт на русском](https://youuma1.github.io/cleanup-studio/?lang=ru) · [История изменений](CHANGELOG.md) · [Безопасность](SECURITY.md)

# Cleanup Studio — анализатор диска и AI-моделей для Windows

Утилита с открытым исходным кодом для Windows 10/11 (`.NET 10`, `Svelte 5`, `WebView2`, portable, без прав администратора, MIT, без телеметрии) — **v2.0.0**.

[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Лицензия MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64 ~1,04 МБ](https://img.shields.io/badge/Lite%20x64-~1.04%20MB-14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Интерактивное демо](https://img.shields.io/badge/demo-live%20in%20browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

Узнайте, что занимает место на диске. Найдите самые большие папки, сравните снимки диска и проверьте копии локальных ИИ-моделей. Перед очисткой просмотрите файлы и переместите нужные в **карантин**, откуда их можно восстановить.

Попробуйте на демонстрационных данных. [Проверить план очистки](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Исследовать диск](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Найти копии ИИ-моделей](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Посмотреть настройки Windows](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

![Главная панель Disk X-Ray на демонстрационных данных](docs/screenshots/dashboard.png)

[Светлая тема](docs/screenshots/light-theme.png) · [Карточка результата без имён и путей](docs/screenshots/share-card.png) · [Открыть браузерное демо](https://youuma1.github.io/cleanup-studio/demo/)

---

## Скачать и выбрать сборку

Выберите **Standalone** для вашей архитектуры Windows, распакуйте ZIP и откройте **Cleanup Studio.exe**. Всем сборкам нужен WebView2. Выберите **Lite**, если у вас уже установлен .NET 10 Desktop Runtime нужной архитектуры.
Архитектура указана в разделе **Параметры → Система → О системе → Тип системы**.

| Сборка / канал | Архитектура | Размер (`v2.0.0`) | Требования и особенности |
| --- | --- | ---: | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** *(Рекомендуется)* | x64 | ~44,8 МиБ (`46 976 691` Б) | Автономная сборка (.NET 10 внутри). Нужен WebView2 Runtime. |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | ARM64 | ~43,0 МиБ (`45 060 564` Б) | Автономная сборка для Windows ARM64 (собрана и проверена в CI; на физическом железе ARM64 пока не тестировалась). |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | x64 | **~1,04 МБ** (`1 035 151` Б) | Требует установленный .NET 10 Desktop Runtime (x64) + WebView2. |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | ARM64 | **~1,01 МБ** (`1 010 012` Б) | Требует установленный .NET 10 Desktop Runtime (ARM64) + WebView2. |
| **[Scoop](https://scoop.sh)** (`youuma1/scoop-bucket`) | x64 / ARM64 | Standalone | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket` → `scoop install cleanup-studio` |
| **WinGet** *(на рассмотрении)* | x64 / ARM64 | Standalone | Провалидированные манифесты лежат в [`packaging/winget/`](packaging/winget/); заявка на рассмотрении в [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663). |

> **Подпись и SmartScreen:** Бинарники `v2.0.0` **не подписаны Authenticode**, поэтому Windows SmartScreen может показать предупреждение при первом запуске. Приложение не собирает телеметрию и не делает фоновых сетевых запросов по умолчанию. Подробнее — в [политике подписи кода](docs/CODE_SIGNING_POLICY.md).

### Проверка контрольных сумм и происхождения сборки

К каждому релизу приложены [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt), CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/latest/download/inputs.cdx.json), 73 зафиксированных компонента) и [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance):

```powershell
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

**VirusTotal (v2.0.0, 2026-12-28):** [Standalone-x64.zip (0/63)](https://www.virustotal.com/gui/file/b7c4b68bdd406806342417fe33d488dd52eafa88c7b13bc401158b524a68ce5f) · [Standalone-arm64.zip (0/49)](https://www.virustotal.com/gui/file/a7f93b05deb4b272ef8f9b695449c9abf09715752d0b0c1ebbf5d36686ab4f37) · [Lite-x64.zip (1/49)](https://www.virustotal.com/gui/file/43980ab73772f97f4a89a2b9edcd22d48a2e9272b23796a969488803aaa5dc70) · [Lite-arm64.zip (0/50)](https://www.virustotal.com/gui/file/3d93c99ea969e0f2d7814bd4d5dff18452934c541337b216b64d2441a2d31afd). Bkav Pro отметил Lite-x64.zip как `W32.Malware.3CD34C28`. Возможно ложное срабатывание.

---

## Почему Cleanup Studio?

| Возможность | Cleanup Studio | WizTree | WinDirStat | BleachBit | CCleaner |
| --- | :---: | :---: | :---: | :---: | :---: |
| Открытый код (MIT) и 0 телеметрии | Да | Закрытый | GPL v3 | GPL v3 | Закрытый / телеметрия |
| Работа без прав администратора (`asInvoker`) | Да | MFT требует UAC | Частично | Частично | Установщик / UAC |
| Локальный AI Radar (`Ollama`, `LM Studio`, `ComfyUI`, `HF`) + граф общих блобов | Да | — | — | — | — |
| Устойчивая «Корзина» и Exact HKCU Snapshot Undo | Да | — | — | Удаление / шредер | Ограниченно |
| Защита Docker / WSL2 `.vhdx` (read-only) + кэши разработчика 2026 | Да | — | — | Частично | — |
| Portable ~1,04 МБ Lite + CycloneDX SBOM + GitHub Attestations + онлайн-демо | Да | Portable | Portable | Portable | — |

> **Честное сравнение:** **WizTree** всё ещё быстрее при прямом чтении NTFS MFT, но для этого требуются права администратора (UAC). Cleanup Studio осознанно работает с правами `asInvoker` и объединяет визуальный анализ диска (`PhysicalBytes`, Treemap 2.0, сравнение снимков) с AI Radar, безопасными кэшами разработчика/шейдеров и обратимым откатом.

---

## Новое в 2.0.0

В [PR #38](https://github.com/youuma1/cleanup-studio/pull/38) навигацию объединили в семь разделов и добавили проверку обновлений из нескольких пакетных менеджеров по запросу. Disk X-Ray использует индекс путей для сравнения снимков. В карантине появились поиск по всем страницам и пакетное удаление с возможностью остановки.

## Новое в 1.9.0

- **Design System 2.0 и упрощение UI (PR #34):** 6 тем с точным совпадением цветов заголовков Windows DWM, режим высокой контрастности (`forced-colors: active`), карточка `ImpactCard` и AI Radar на первом месте на Dashboard, интерактивный **Sunburst** в Disk X-Ray (единый знаменатель, хвост `Other`, клавиатурный `Explore`), 16 векторных предпросмотров «До → После» в твиках, 6 мини-карточек тем, 4 пресета Share Card, общий переключатель `Карантин ↔ Центр отката`, обновлённый лендинг без `innerHTML` с прямыми ссылками на сценарии демо.
- **Массовое удаление в карантине и центр обновлений WinGet (PR #34):** разделение `Выбрать страницу` и `Выбрать все N` по фильтру, `Снять выбор`, живой счётчик, `PurgeSelected` с прогрессом, отменой и честным частичным итогом; новый центр обновлений с поиском, фильтром `Все / Закреплённые / Незакреплённые`, кнопкой `Обновить` на строке, `Обновить выбранные`, повтором ошибок и защитой `Pinned` в `Обновить все`.
- **Прямое удаление и карантин в AI Radar (PR #34):** удаление и карантин прямо из приложения для локальных моделей с безопасным режимом модала общих слоёв (по умолчанию соседние модели сохраняются), снятием `ReadOnly` по проверенному handle, безопасным удалением внутренних симлинков HF, конкретным путём занятого файла + `Повторить` и `deferScan` при перетаскивании модели.
- **Аудит, анализаторы и CI (PR #33, #34):** реальный UTC `LastWriteUtc` в поиске дубликатов (блокировка `Самые новые`/`Самые старые` при отсутствии даты), fail-closed обнаружение корней WSL/Docker, 0 пустых `catch {}` (`AuditLogStore.LastWriteFailed`), таймаут 5 с на восстановление WebView2, типизированные планы `ToolPlan`/`HubPlan` (`0 CA*`, `0 CS8602` в `Core`/`App`), 15-цикловый soak-тест рендерера, `EdgeCaseFuzzTests`, проверки Playwright в Windows CI, **862** ключа в 9 локалях и **`1 186 passed`** в CI.

## Новое в 1.8.1

- **Целостность «Корзины», восстановления и очистки (PR #26, #28):** сохранение `pending.log`/`restore.log`/`purge.log` до полного разрешения, перенос/восстановление через `.partial` с проверкой SHA-256, явное сохранение `:Zone.Identifier:` ADS (`BackupRead`/`BackupWrite` по эксклюзивному дескриптору; неожиданные потоки отклоняются с кодом `-32003`), сохранение `FILE_BASIC_INFO`, строгие правила `OldFolders`, пагинация обзора «Корзины» (100/стр., лимит 10 000 групп) и повтор в `--quarantine-check`.
- **Усиление WinGet, DISM, «Автозагрузки», Undo и обновлений (PR #27, #28):** отделение изменяющих операций `winget upgrade`/`DISM` от `KILL_ON_JOB_CLOSE`, реальный `GetOEMCP()` + `/English` для DISM, коды перезагрузки WinGet (`0x8A150109`–`0x8A15010B`, `3010`), строгий allowlist `IsCriticalSystemEntry`, запись `startup-history.json` только после подтверждения, таймаут `--startup-approved`, уведомление после отката обновления (`--update-rolled-back <id>`) и маркер `recovery-required.marker`.
- **AI Radar, снимки, игры и UI (PR #28):** ускорение графа блобов и сравнения снимков, пагинация библиотеки игр с сортировкой по реальному времени игры, ограничение массовых действий видимым выбором, защита от регистронезависимых дублей ключей (объединён `Move to Quarantine` во всех 9 локалях), восстановление после сбоя рендерера, атомарная запись архивов/SBOM/checksum и `977 passed` в консольном наборе тестов.

## Новое в 1.8.0

- **AI Radar 3.1 (экосистема локального ИИ 2026 и многофайловые модели):** поддержка **LM Studio 0.4+** (`.lmstudio-home-pointer`, `LMSTUDIO_HOME`, `settings.json`, защита по процессу `llmster`), **`llama.cpp`** (GGUF без расширения по сигнатуре), `HF_HUB_CACHE`, **ModelScope**, **Microsoft Foundry Local**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **Jan**, **Atomic Chat**, **AnythingLLM**, **Open WebUI Desktop**, **GPT4All**, **Msty**, **LocalAI**, **Stability Matrix**, **InvokeAI**, **SwarmUI** и **Whisper / TTS**. Атомарный групповой перенос и откат шардов GGUF + `mmproj`, Safetensors + `.index.json`, ONNX + `.onnx.data` и `.litertlm`/`.task`. Поиск прерванных `ollama-partial`, `*.gguf.part`/`*.safetensors.download` и кэша Hugging Face Xet с 15-минутной защитой свежести и повторной проверкой перед переносом.
- **Developer Storage Inspector 2.0 и GPU-шейдеры:** добавлены `Playwright`, `vcpkg`, `Deno`, `Zig`, `Flutter / Dart Pub` (read-only), `Electron`, `Cypress`, `Puppeteer`, `Intel ShaderCache`, поддержка `.slnx` / `.svelte-kit` / `.astro` в `DevSpace`, а также расширены правила кэшей шейдеров NVIDIA (`PerDriverVersion\DXCache`, `OptixCache`) и AMD (`DxcCache`, `VkCache`).
- **Zero-dependency `Core`, `System32` hardening и `Lite-x64.zip` ~922 КБ:** убраны зависимости `System.Management` и `ServiceController` (выровненные нативные вызовы `NtQuerySystemInformation` и `advapi32` SCM), P/Invoke закреплён на `DllImportSearchPath.System32`, встроенные JS/CSS сжаты Brotli (`Lite-x64.zip` = `921 617` Б, SBOM — 74 компонента), в `FastScanner`/`DiskAnalyzer`/`Disk Space` добавлен учёт физического размера на диске (`PhysicalBytes`) для разрежённых и сжатых файлов NTFS без лишних syscalls.
- **«Корзина», «Центр отката», дубликаты, «Программы», «Автозагрузка», `WinGet` и доступность:** проверка выбранных объектов по SHA-256 на месте, валидация всей группы при откате, дайджесты содержимого каталогов, CLI `--quarantine-check`, SSD/HDD-адаптивный 3-точечный `DuplicateFinder`, оптимизация `ProcessOwner`, блокировка скриптовых деинсталляторов (`cmd`/`powershell`/`wscript`/`cscript`/`mshta`) с переходом в **«Параметры → Приложения»**, вывод поля издателя (`FileVersionInfo.CompanyName` из метаданных версии локального `.exe`) в «Автозагрузке», мультиязычный парсинг `WinGet` (включая `0x8A150063` `PIN_DOES_NOT_EXIST` и полноширинное CJK `：`), очистка устаревших артефактов обновления в `UpdateSwap` + fallback при лимитах GitHub API, возврат фокуса в модалках (`confirmation.ts` / `ShortcutsDialog`) и +133 новых теста (`793 passed`).

Полную историю изменений прошлых версий (`v1.7.0`, `v1.6.0`, `v1.5.x`) см. в [CHANGELOG.md](CHANGELOG.md).

---

## Скриншоты

| Карта диска · HiDPI Treemap и изменения | AI Radar 3.1 · Локальные модели и дубликаты |
| --- | --- |
| ![Карта диска Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 3.1](docs/screenshots/ai-radar.png) |

| Инспектор Docker / WSL2 / кэшей разработчика и шейдеров | Безопасные твики Windows и Exact Snapshot Undo |
| --- | --- |
| ![Инспектор хранилища разработчика и шейдеров](docs/screenshots/dev-inspector.png) | ![Твики Windows](docs/screenshots/tweaks-undo.png) |

| Игровые библиотеки | Системные резервы и готовность к играм |
| --- | --- |
| [![Workshop, шейдеры и папки без манифеста](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) | [![Разбор занятого места и проверка настроек Windows](docs/screenshots/system-readiness.png)](docs/screenshots/system-readiness.png) |

---

## Возможности

| Раздел | Что доступно |
| --- | --- |
| **Карта диска, `PhysicalBytes` и прогноз** | HiDPI Canvas Treemap, учёт реального физического размера на диске для разрежённых и сжатых файлов NTFS без лишних syscalls, защита от случайной докачки облачных плейсхолдеров OneDrive, сравнение снимков **«Куда исчезло место?»** (с прошлого запуска / 7 / 30 дней) и линейный прогноз (≥ 3 ежедневных снимка). |
| **AI Radar 3.1** | Единый радар для **Ollama**, **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub и Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`output` защищён, `temp` отдельно), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp** и кэшей **vLLM / PyTorch / Triton / CUDA / ИИ-IDE** с графом общих блобов (`AiBlobGraph`) и атомарными группами многофайловых моделей. |
| **Developer Storage Inspector 2.0** | Диагностика по запросу в `Dev Space`: виртуальные диски Docker Desktop и WSL2 `.vhdx` открываются **строго только для чтения** с готовыми командами обслуживания. Безопасный предпросмотр и «Корзина» для Gradle, Android SDK, Unity, Unreal DDC, Conda/Mamba, Poetry, Ruff, Triton, pre-commit, Composer, sccache, JetBrains Toolbox, Playwright, vcpkg, Deno, Zig, Godot, Electron, Cypress, Puppeteer, `CachedData` у Cursor/Windsurf/VS Code и шейдерных кэшей DirectX/NVIDIA/Optix/AMD/Intel (`PyTorch Hub` отражается read-only как `ai-radar-ref`). |
| **Очистка, «Умные загрузки» и Проекты** | Профильное сканирование кэшей (`Basic`, `GamerMedia`, `Developer`, `All` — 56 правил, включая LibreWolf, Notion, Figma, Obsidian, Claude Desktop, Discord Canary, Windsurf, VS Code Insiders, Ruff, Poetry), «Умные загрузки» (`.exe`, `.msi`, `.msix`/`.msixbundle`, `.appx`/`.appxbundle`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`/`.gz`/`.tgz`/`.xz`/`.bz2`/`.zst`) и очистка артефактов сборки по манифестам (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml` + `.nox`/`.tox`, `build.zig`). |
| **Дубликаты, «Корзина» и «Центр отката»** | SSD/HDD-адаптивный 3-точечный + полный SHA-256 поиск дубликатов с выбором оставляемой копии, журналируемая «Корзина» (`Prepared → Moved → Committed`), проверка целостности выбранных объектов и единая лента отката для «Корзины», автозагрузки и твиков реестра. |
| **Игры и Инструменты Windows** | Инвентаризация Steam/Epic только для чтения, «Автозагрузка» с Fluent-тумблерами и полем `CompanyName` из метаданных файла без проверки подписи, WinGet (обновления, закрепления, история), безопасные AppX-пакеты, 50 обратимых HKCU-твиков с Drift Detection, `Ctrl+B` (сайдбар), палитра `Ctrl+K` (мгновенные X-Ray, анализ папки, обновления, сайдбар) и справка по шорткатам (`?`). |
| **Центр доверия, отчёты и 9 языков** | Проверка ACL FileGuard, прав процесса и фильтра запросов WebView2; отчёты HTML/JSON schema v2 с `Privacy Mode`; 9 встроенных Brotli-локалей (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`, см. [docs/TRANSLATING.md](docs/TRANSLATING.md)); ручная или опциональная проверка релизов GitHub. |

---

## Локальные сборки

В локальной сборке к версии 2.1.0 архив **Lite x64 занимает 1 080 447 Б**. Центр обновлений поддерживает **19 внешних источников** и отдельно проверяет обновления Cleanup Studio. Часть инструментов работает только по запросу.

Можно повторить проверку одного источника без повторного опроса остальных. **Patch + minor** выбирает только повышение числовых версий и пропускает крупные обновления, понижения и предварительные версии. Перед установкой проверьте план.

В переносимый список попадает до 500 пакетов из результатов проверки. Файл содержит только идентификаторы пакетов, менеджеров и источников. Импорт ничего не устанавливает. В режиме приватности импорт и экспорт списка недоступны.

Размеры архивов и число зависимостей выше относятся к опубликованному выпуску. Локальная сборка с той же версией может отличаться. Проверяйте её по собственным файлам SHA256SUMS.txt и inputs.cdx.json. Для менеджеров пакетов сохраняйте хеши опубликованных архивов.

В Disk X-Ray дерево и категории показывают логический размер, включая облачные файлы. Сжатые и разрежённые файлы могут занимать меньше места на диске. Размер перемещённых в карантин файлов не показывает, сколько места освободилось. Если восстановление не завершено, закройте программы, использующие эти файлы, и обновите список карантина. Проверка целостности через CLI сохраняет журналы без изменений.

## Командная строка

Read-only сканирование, снимки, проверка целостности «Корзины» и экспорт отчётов schema v2 без запуска WebView2 (подробная справка — в **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --snapshot ai-report --format markdown --redact | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Профили: `Basic`, `Developer`, `GamerMedia`, `All`. Ключ `--clean-caches` используйте только после предварительного просмотра того же профиля с `--dry-run`.

Закройте приложения, удерживающие файлы, и запустите `--quarantine-retry` для повторного восстановления после прерванного переноса. Код 4 означает, что конфликт остался.

## Архитектура безопасности · FileGuard + Zero-Trust WebView2

Подробности в [docs/architecture.md](docs/architecture.md) и [SECURITY.md](SECURITY.md):

- **Zero-Network WebView2:** встроенные ресурсы обслуживаются строго на `https://app.cleanupstudio.localhost/` со строгим CSP (`connect-src 'none'`, 0 CDN), без `innerHTML` / `{@html}` / `eval` и без прав администратора (`asInvoker`).
- **Одноразовые планы, `System32` P/Invoke и ACL FileGuard:** операции сверяют непрозрачные ID на стороне C#; загрузка нативных DLL закреплена на `DllImportSearchPath.System32`; `FileGuard` удерживает дескрипторы каталогов и отклоняет reparse points, junctions и облачные плейсхолдеры OneDrive.
- **Ноль фоновой телеметрии:** при запуске по умолчанию не делается ни одного сетевого запроса. Проверка релизов GitHub выполняется только по клику или при явном включении опции (не чаще раза в сутки) со сверкой архива по `SHA256SUMS.txt` из того же релиза.

## Сборка из исходников

См. [CONTRIBUTING.md](CONTRIBUTING.md). Команда `.\Build.ps1 -Runtime all` выполняет `svelte-check`, сборку Vite, `CoreAndBridge.Tests`, публикует `Standalone` и `Lite` под `x64` и `ARM64`, собирает `Source.zip`, обновляет `inputs.cdx.json` и записывает `artifacts/local/all/SHA256SUMS.txt`. Исходный код распространяется по [лицензии MIT](LICENSE); сторонние компоненты указаны в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Структура репозитория

| Каталог | Назначение |
| --- | --- |
| [src/App](src/App/) | Оболочка Windows, CLI, обновлятор и мост WebView2 |
| [src/Core](src/Core/) | Zero-dependency анализ диска, AI Radar, FileGuard и защитные механизмы |
| [ui](ui/) | Интерфейс Svelte 5 и синтетическое браузерное демо |
| [locales](locales/) | 9 словарей локализации (862 синхронизированных ключа) |
| [tests](tests/) | Набор тестов .NET (1 186 консольных проверок в CI), проверки упаковки и демо |
| [packaging](packaging/) | Манифесты WinGet и Scoop, лицензии сторонних компонентов |
| [docs](docs/) | Сайт, офлайн-демо, архитектура и справочник CLI |
