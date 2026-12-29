[English](README.md) · **[Скачать для Windows](#скачать-и-выбрать-сборку)** · **[Попробовать в браузере](https://youuma1.github.io/cleanup-studio/demo/)** · [Сайт на русском](https://youuma1.github.io/cleanup-studio/?lang=ru) · [История изменений](CHANGELOG.md) · [Безопасность](SECURITY.md)

# Cleanup Studio — анализатор диска, обновлений и AI-моделей для Windows

**Один портативный open-source инструмент для Windows 10/11: покажет, что занимает диск, обновит программы из 20 источников, безопасно почистит кэши через обратимый карантин, проверит локальные AI-модели и применит обратимые твики Windows — без прав администратора, без телеметрии и по лицензии MIT.**

[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Лицензия MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64 ~1,12 МБ](https://img.shields.io/badge/Lite%20x64-~1.14%20MB-14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Интерактивное демо](https://img.shields.io/badge/demo-live%20in%20browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

> **Сейчас доступна v2.3.0.** Переход с **v2.2.0** на **v2.3.0** требует **однократного ручного обновления** (в v2.2.0 были ошибки в `ApplyInstaller`, `ApplyPortable` и WUA COM). Встроенное самообновление исправлено для перехода **v2.3.0 → следующие версии**. Перед запуском сверьте SHA-256 и GitHub Artifact Attestations. Подписи Authenticode нет. [История изменений](CHANGELOG.md).

**За 30 секунд:** распакуйте ZIP, откройте **Cleanup Studio.exe** и выберите задачу. Ничего не перемещается и не меняется без вашего просмотра и подтверждения. Хотите сначала посмотреть? [Откройте офлайн-демо](https://youuma1.github.io/cleanup-studio/demo/) на синтетических данных.

[Проверить план очистки](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Исследовать диск](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Найти копии ИИ-моделей](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Посмотреть настройки Windows](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

![Главная панель Disk X-Ray на демонстрационных данных](docs/screenshots/dashboard.png)

[Светлая тема](docs/screenshots/light-theme.png) · [Карточка результата без имён и путей](docs/screenshots/share-card.png) · [Открыть браузерное демо](https://youuma1.github.io/cleanup-studio/demo/)

---

## Скачать и выбрать сборку

**Какой файл мне нужен?**

| Ваш компьютер с Windows | Скачать | Почему |
| --- | --- | --- |
| Windows 10/11 на обычном ПК Intel/AMD (**рекомендуется**) | **[CleanupStudio-2.3.0-Setup-x64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/CleanupStudio-2.3.0-Setup-x64.exe)** | Установщик Inno Setup. По умолчанию для текущего пользователя без UAC; опционально для всех пользователей с одним UAC. Ярлыки меню «Пуск»; деинсталлятор сохраняет данные, если не выбрать их удаление. Нужен WebView2. |
| Windows на ARM (Snapdragon, Surface Pro X и т. п.) | **[CleanupStudio-2.3.0-Setup-arm64.exe](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/CleanupStudio-2.3.0-Setup-arm64.exe)** | Установщик для ARM64 (собран и подтверждён в CI; проверка на физическом ARM64 ещё предстоит). |
| Портативная x64, автономная | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/Standalone-x64.zip)** | Распакуйте и запустите Cleanup Studio.exe. .NET 10 внутри; нужен WebView2. |
| Портативная ARM64, автономная | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/Standalone-arm64.zip)** | Автономная портативная сборка для ARM64. |
| ПК x64 с **.NET 10 Desktop Runtime (x64)** | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/Lite-x64.zip)** | Та же программа на **~1,14 МБ**; использует установленный runtime. |
| ПК ARM64 с **.NET 10 Desktop Runtime (ARM64)** | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/Lite-arm64.zip)** | Та же программа для ARM64 на **~1,10 МБ**; использует установленный runtime. |
| Пользователь Scoop | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket`, затем `scoop install cleanup-studio` | Устанавливает Standalone-сборку; манифесты закрепляют SHA-256 Standalone-архивов v2.3.0. |
| Пользователь WinGet | [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663) | Провалидированные манифесты лежат в [`packaging/winget/`](packaging/winget/); заявка всё ещё на рассмотрении. |

Архитектура указана в разделе **Параметры → Система → О системе → Тип системы**. Распакуйте ZIP и откройте **Cleanup Studio.exe** — установщик и обязательные записи в реестр не нужны. Всем сборкам нужен **WebView2 Runtime** от Microsoft Edge (он уже установлен в Windows 11 и актуальной Windows 10; если отсутствует — установите отдельно).

| Сборка | Архитектура | Особенности |
| --- | --- | --- |
| **CleanupStudio-2.3.0-Setup-x64.exe** | x64 | Установщик Inno Setup (по умолчанию для пользователя, опционально для всех); нужен WebView2. |
| **CleanupStudio-2.3.0-Setup-arm64.exe** | ARM64 | Установщик для ARM64; нужен WebView2. |
| **Standalone-x64.zip** | x64 | Портативная, .NET 10 внутри. |
| **Standalone-arm64.zip** | ARM64 | Портативная ARM64, .NET 10 внутри. |
| **Lite-x64.zip** | x64 | Портативная (~1,14 МБ); нужен .NET 10 Desktop Runtime (x64) + WebView2. |
| **Lite-arm64.zip** | ARM64 | Портативная ARM64; нужен .NET 10 Desktop Runtime (ARM64) + WebView2. |

Точные размеры ассетов указаны на [странице релиза v2.3.0](https://github.com/youuma1/cleanup-studio/releases/tag/v2.3.0).

Точные SHA-256 всех архивов, Setup-файлов и SBOM — в [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/download/v2.3.0/SHA256SUMS.txt).

> **VirusTotal** · 29.12.2026 Bkav Pro отметил `Lite-x64.zip` версии v2.1.0 как W32.Malware.22154A28 (1/68). Причина срабатывания не подтверждена; файлы v2.3.0 не загружались в VirusTotal в рамках этого релиза.
>
> **Подпись и SmartScreen:** бинарники `v2.3.0` **не подписаны Authenticode**, поэтому SmartScreen может предупредить при первом запуске. Точный архив или Setup-файл можно проверить по SHA-256 и GitHub Artifact Attestations ниже. Подробнее — в [политике подписи кода](docs/CODE_SIGNING_POLICY.md).

### Что означают `asInvoker` и «ноль телеметрии»

- **Без прав администратора по умолчанию (`asInvoker`):** программа работает с вашим обычным токеном пользователя и не может незаметно трогать системные каталоги или ставить службы. При обновлении общесистемных пакетов менеджер может сам запросить UAC — до этого появится предупреждение.
- **Ноль телеметрии:** нет аналитики, аккаунтов, загрузки отчётов о сбоях и фоновых сетевых запросов. При запуске программа никуда не обращается. Менеджеры пакетов запускаются только по вашей команде, а отдельная проверка новых версий Cleanup Studio включается только вручную (не чаще раза в 24 часа).
- **Обратимость прежде всего:** очистка перемещает файлы в журналируемый **карантин**, твики сохраняют точные значения реестра до изменения, а каждое необратимое действие требует явного подтверждения.

### Проверка контрольных сумм и происхождения сборки

К каждому релизу приложены [`SHA256SUMS.txt`](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt), CycloneDX SBOM ([`inputs.cdx.json`](https://github.com/youuma1/cleanup-studio/releases/latest/download/inputs.cdx.json), 73 зафиксированных компонента) и [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance):

```powershell
Get-FileHash -Algorithm SHA256 .\Standalone-x64.zip
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

---

## Почему Cleanup Studio?

| Возможность | Cleanup Studio | UniGetUI | WizTree | WinDirStat | BleachBit |
| --- | :---: | :---: | :---: | :---: | :---: |
| Открытый исходный код | MIT | GPL v3 | Закрытый | GPL v3 | GPL v3 |
| Работа без прав администратора (`asInvoker`) | Да | Частично — установщики могут запросить UAC | MFT требует UAC | Частично | Частично |
| Обновления: 20 пакетных менеджеров + Windows Update, драйверы, Defender, WSL, компоненты | Да — **25 групп источников** с проверкой версии приложения | Да — только пакетные менеджеры | — | — | — |
| Карта диска и сравнение снимков | Да | — | Да — быстрее за счёт прямого чтения NTFS MFT | Да | — |
| Локальный AI Radar + граф общих блобов | Да | — | — | — | — |
| Обратимый карантин и точный откат твиков HKCU | Да | — | — | — | Удаление / шредер |
| 53 обратимых твика Windows + обнаружение дрейфа | Да | — | — | — | — |
| Portable ~1 МБ Lite + SBOM + attestations + онлайн-демо | Да | Установщик Windows | Portable | Portable | Portable |

> **Честные пометки:** **WizTree** всё ещё быстрее при прямом чтении NTFS MFT, потому что для этого нужны права администратора. **UniGetUI** — специализированный GUI для пакетных менеджеров с более широкими сценариями установки и удаления; Cleanup Studio делает упор на обновления с предпросмотром (безопасный массовый выбор, закрепления, поиск дублей, понятные подсказки при ошибках) вместе с диском, AI, очисткой и твиками в одном портативном приложении. **BleachBit** покрывает больше приложений-чистильщиков; Cleanup Studio выбирает обратимый карантин и явный предпросмотр. Бинарники Cleanup Studio пока не подписаны Authenticode, а ARM64 не проверялся на физическом железе. См. [Ограничения и честные оговорки](#ограничения-и-честные-оговорки).

---

## Новое в 2.3.0

Cleanup Studio **v2.3.0** заменяет проблемный релиз v2.2.0: включены оба аудита, расширенные возможности модулей, 1004 ключа локализации и уборка репозитория. Setup- и портативные сборки собираются и подтверждаются в CI; скачивайте ассеты v2.3.0 по ссылкам выше.

- **Однократное ручное обновление с v2.2.0:** v2.2.0 не мог безопасно завершить самообновление (`ApplyInstaller`, `ApplyPortable`) и имел ошибки WUA COM. Запустите соответствующий Setup v2.3.0 в исходном режиме установки или закройте портативную копию, распакуйте ZIP той же архитектуры отдельно и замените программные файлы, сохранив `Data`. Для Scoop/WinGet обновляйтесь через менеджер пакетов. Встроенное самообновление рассчитано на переход **v2.3.0 → следующие версии**. Путь к портативному EXE должен быть короче 260 символов.
- **Усиление после аудитов:** исправлены установка/портативная замена, диагностика отката, раздельная проверка места во временной папке и на целевом томе, отмена и отказ `1223`; исправлены индексация коллекций WUA, ID обновлений, флаги перезагрузки и ограниченный офлайн-фолбэк; улучшены WinGet/декодирование вывода, маскирование путей, карантин жёстких ссылок/read-only, конфликты отката твиков, проверка всех дайджестов релиза и гарантии `asInvoker`/нулевой телеметрии.
- **Новое в ветке:** AI Radar Pro (метаданные GGUF, оценка VRAM/RAM через DXGI, fail-closed поиск осиротевших Ollama-блобов); офлайн-проверка Authenticode/каталога автозагрузки с планировщиком и RunOnce; 72 безопасных категории очистки + карточка «Что сбрасывается» + экспорт HTML/JSON; живые фильтры, возраст файлов, переход к дубликатам и drag-and-drop в Disk X-Ray; фильтры приложений, предпросмотр остатков, экспорт, примечания WinGet и безопасные обновления; быстрые профили твиков, расширенная палитра команд и CLI `--apps-json`/`--startup-json`; уборка репозитория и лимит CI 1 250 000 Б для Lite (архив сейчас 1 144 512 Б).
- **Проверки v2.3.0:** Release-сборка без ошибок и предупреждений, Svelte/TypeScript/Vite и офлайн-демо, **1535 C#-проверок**, **1538 нативных проверок WebView2 (`-Live`)**, JS- и Playwright-тесты на 910×512/1280×800 для 9 языков, проверки Lite layout/swap-smoke/SBOM и сборка через Windows PowerShell 5.1.
## Новое в 2.1.0 (опубликовано)

Центр обновлений поддерживает **19 внешних источников** и отдельно проверяет обновления Cleanup Studio. Часть инструментов работает только по запросу. Можно повторить проверку одного источника без повторного опроса остальных. **Patch + minor** выбирает только повышение числовых версий и пропускает крупные обновления, понижения и предварительные версии. Перед установкой проверьте план. В переносимый список попадает до 500 пакетов из результатов проверки с идентификаторами пакетов, менеджеров и источников; импорт ничего не устанавливает, а в режиме приватности импорт и экспорт недоступны. История версий 2.1.0 и более ранних (`v2.0.0`, `v1.9.0`, `v1.8.x`) — в [CHANGELOG.md](CHANGELOG.md).

---

## Скриншоты

| Диск · HiDPI Treemap и изменения | AI Radar 3.1 · модели и дубликаты |
| --- | --- |
| ![Диск Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 3.1](docs/screenshots/ai-radar.png) |

| Docker / WSL2 / кэши разработчика и шейдеров | Твики Windows и точный откат |
| --- | --- |
| ![Инспектор кэшей разработчика и шейдеров](docs/screenshots/dev-inspector.png) | ![Твики Windows](docs/screenshots/tweaks-undo.png) |

| Детектив игровой библиотеки | Хранилище Windows и готовность к играм |
| --- | --- |
| [![Workshop, шейдеры и неопознанные папки](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) | [![Read-only хранилище Windows и проверки готовности](docs/screenshots/system-readiness.png)](docs/screenshots/system-readiness.png) |

---

## Что можно проверить и почистить

| Раздел | Возможности |
| --- | --- |
| **Универсальный Центр обновлений** | 20 источников ПО (WinGet + 19 CLI-менеджеров) плюс поиск обновлений Windows и драйверов через WUA COM, базы Defender, WSL 2 и системные компоненты (25 групп источников) + самообновление; параллельный опрос, точная дедупликация, очередь с паузой/продолжением/отменой и приоритетом безопасных обновлений, повтор отдельного источника, закрепление и пропуск версий, точечные системные установки с явным UAC, предупреждения о запущенных приложениях и перезагрузке, понятные подсказки при ошибках, История пакетных и системных результатов, экспорт/импорт переносимого списка пакетов (до 500 ID); фильтры области и размера в «Приложениях», read-only предпросмотр остатков перед удалением, экспорт списка приложений в JSON, многострочные примечания к релизам WinGet, безопасные обновления (Patch + Minor) одним действием и таймер очереди. |
| **Disk X-Ray и прогноз** | HiDPI Canvas Treemap, Sunburst, логический и физический размер (`PhysicalBytes`) для разреженных/сжатых файлов NTFS, защита облачных заглушек OneDrive от случайной загрузки, фильтры крупных файлов по типу/размеру/расширению и возрасту (`> 90 дней` / `> 180 дней` / `> 1 года`), живой фильтр дерева папок, переход **«Найти дубликаты здесь»** к SHA-256-поиску, полноэкранная подсказка drag-and-drop, **«Куда делось место?»** — сравнение снимков (с прошлого запуска / 7 / 30 дней) и линейный прогноз места (от 3 ежедневных снимков). |
| **AI Radar 3.1** | Единый радар для **Ollama**, **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub & Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`output` строго исключён), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp** и кэшей **vLLM / PyTorch / Triton / CUDA / AI IDE** с графом общих блобов (`AiBlobGraph`) и групповыми мультифайловыми бандлами; ограниченный zero-dependency парсер заголовков GGUF v2/v3 (архитектура, квантование, число параметров, слои, оценка KV-кэша), оценка размещения в VRAM/RAM через DXGI с выбором контекста и квантования KV, а также fail-closed поиск осиротевших Ollama-блобов. |
| **Developer Storage Inspector 2.0** | Инспектор по запросу в `Dev Space`: виртуальные диски Docker Desktop и WSL2 `.vhdx` — **строго read-only** с копируемыми командами обслуживания. Безопасный предпросмотр и карантин для Gradle, Android SDK, Unity, Unreal DDC, Conda/Mamba, Poetry, Ruff, Triton, pre-commit, Composer, sccache, JetBrains Toolbox, Playwright, vcpkg, Deno, Zig, Godot, Electron, Cypress, Puppeteer, `CachedData` Cursor/Windsurf/VS Code и кэшей DirectX/NVIDIA/Optix/AMD/Intel (`PyTorch Hub` остаётся read-only `ai-radar-ref`). |
| **Очистка, «Умные загрузки» и Dev Space** | Профильные сканирования кэшей (`Basic`, `GamerMedia`, `Developer`, `All` — 72 безопасных правила), поиск и просмотр только выбранных категорий, карточка «Что сбрасывается», экспорт результатов в HTML/JSON, разбор тяжёлых установщиков (`Умные загрузки`: `.exe`, `.msi`, `.msix`, `.appx`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`/`.gz`/`.tgz`/`.xz`/`.bz2`/`.zst`) и очистка артефактов сборки по манифестам (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml`, `build.zig`). |
| **Дубликаты, карантин и «Отмена»** | Поиск дубликатов по SHA-256 с адаптацией к SSD/HDD, явным выбором оригинала, журналируемый карантин (`Prepared → Moved → Committed`), проверка целостности SHA-256 на месте и единая лента отмены для карантина, автозагрузки и твиков HKCU. |
| **Игры, автозагрузка, Store и твики** | Read-only инвентаризация Steam/Epic, менеджер автозагрузки с фильтрами критических записей и `Unsigned`, офлайн-проверка Authenticode и каталога Windows, read-only просмотр планировщика задач и `RunOnce`, переключатель `Hide Microsoft` и локальные метаданные `CompanyName`, безопасные пакеты AppX с фильтром риска, **53 обратимых твика HKCU + 3 read-only диагностики AI** с обнаружением дрейфа, пометками осторожности и быстрыми профилями (`Minimalism`, `Laptop & Battery`), расширенная палитра команд `Ctrl+K`, `Ctrl+B` для боковой панели и окно горячих клавиш `?`. |
| **Центр доверия, отчёты и 9 языков** | Проверки ACL FileGuard, привилегий процесса и фильтра запросов WebView2; проверка релизов GitHub только по запросу с бейджем режима (установленная/портативная/управляемая), проверяемое по SHA-256 самообновление установленной и портативной копий, этапы прогресса и локализованные ошибки; отчёты HTML/JSON schema v2 с `Privacy Mode`; 9 встроенных Brotli-словарей (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`, см. [docs/TRANSLATING.md](docs/TRANSLATING.md)). |

---

## Ограничения и честные оговорки

- Суммы Disk X-Ray логические и включают облачные заглушки; разреженные и сжатые файлы могут занимать меньше места на диске. Перемещение в карантин само по себе не доказывает, сколько места освободилось.
- Если восстановление карантина не завершено, закройте программы, использующие эти файлы, и обновите карантин. CLI-проверка целостности не трогает незавершённые журналы.
- «Куда делось место?» сравнивает ограниченный набор папок из снимков; путь, встречающийся только в одном снимке, показывает лишь место записи. В играх — до 100 элементов на страницу.
- Dev Space учитывает пользовательские корни кэшей из переменных окружения; пересекающиеся пути и ссылки на AI Radar остаются read-only и вне суммы.
- В карантине 100 групп на страницу; смена поиска или типа сбрасывает выбор. За одну пакетную очистку можно удалить до 10 000 групп после подтверждения.
- AI Radar принимает до 1 000 элементов за операцию. **Удалить навсегда** открывает проверку каждого выбранного элемента до системного подтверждения Windows; общие слои учитываются в оценке. Неудачная операция может оставить модель удалённой частично — пересканируйте перед повтором.
- Реальные установки, удаление программ, очистка пользовательских файлов и твики реестра проверяются только на изолированных фикстурах; на живых данных разработчика они не выполнялись. Сканирование системных обновлений выполняется только на чтение (Windows Update Agent, реестр, `wsl --version`); установка в тестах замокана и на машине разработчика не запускалась. Обновления приложений Store/AppX по-прежнему идут через источник WinGet `msstore`, если он доступен. Setup-файлы собраны и подтверждены в CI через Inno Setup 6.7.1; живая проверка установки/самообновления Setup на изолированной ВМ Windows ещё предстоит. Портативное самообновление отклоняет папки, где путь к exe достигает `MAX_PATH` (260 символов), ещё до скачивания; перенесите папку в более короткий путь или обновите вручную. Физическое железо ARM64, тома ReFS и DISM с повышением прав пока не проверялись.

## CLI

Read-only сканирования, снимки, проверка целостности карантина и экспорт отчётов schema v2 без запуска WebView2 (полный справочник — в **[docs/CLI.md](docs/CLI.md)**):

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

Профили: `Basic`, `Developer`, `GamerMedia`, `All`. Используйте `--clean-caches` только после предпросмотра того же профиля через `--dry-run`. После закрытия программ, удерживающих файлы карантина, `--quarantine-retry` повторит прерванные перемещения или восстановление. Код 4 означает, что восстановление всё ещё не завершено.

## Безопасность · FileGuard и Zero-Trust WebView2

Подробности — в [docs/architecture.md](docs/architecture.md) и [SECURITY.md](SECURITY.md):

- **Zero-Network WebView2:** встроенные ресурсы UI отдаются только для точного origin `https://app.cleanupstudio.localhost/` со строгим CSP (`connect-src 'none'`, 0 CDN), без `innerHTML` / `{@html}` / `eval` и без прав администратора (`asInvoker`).
- **Одноразовые планы, `System32` P/Invoke и ACL FileGuard:** операции разрешают непрозрачные ID по нативному состоянию; P/Invoke DLL привязан к `DllImportSearchPath.System32`; `FileGuard` удерживает дескрипторы каталогов и отклоняет reparse points, junction и облачные заглушки OneDrive.
- **Безопасный запуск процессов:** внешние инструменты запускаются с `UseShellExecute = false` и проверенными списками аргументов (никаких строк команд от рендерера), без принудительного завершения уже запущенного установщика. Единственные запуски `runas` — валидированные одиночные действия (Windows Update, драйверы, Defender, WSL, одобрение автозагрузки для всех пользователей или самообновление через Setup для machine-scope) после явного подтверждения в приложении и запроса UAC Windows. Портативный помощник обновления — обычный ASCII-скрипт PowerShell 5.1 с фиксированными аргументами, без сетевых загрузок и без encoded-команды.
- **Ноль фоновой телеметрии:** при запуске сетевых запросов нет. Проверка обновлений выполняется только по команде или после явного включения (не чаще раза в 24 часа) и сверяет архив с `SHA256SUMS.txt` того же релиза.

## Сборка из исходников

См. [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` запускает `svelte-check`, сборку Vite, `CoreAndBridge.Tests`, публикует `Standalone` и `Lite` для `x64` и `ARM64`, собирает `Source.zip`, обновляет `inputs.cdx.json` и пишет `artifacts/local/all/SHA256SUMS.txt`. Исходный код — [лицензия MIT](LICENSE); [сторонние уведомления](THIRD-PARTY-NOTICES.md) применяются отдельно.

## Структура репозитория

| Каталог | Назначение |
| --- | --- |
| [src/App](src/App/) | Оболочка Windows, CLI, обновление и мост WebView2 |
| [src/Core](src/Core/) | Анализ диска без зависимостей, источники обновлений, AI Radar, FileGuard и защита очистки |
| [ui](ui/) | Интерфейс Svelte 5 и синтетическое браузерное демо |
| [locales](locales/) | 9 словарей переводов (1004 синхронизированных ключа) |
| [tests](tests/) | Регрессионный набор .NET, проверки вёрстки и браузерного демо |
| [packaging](packaging/) | Манифесты WinGet и Scoop, лицензии сторонних компонентов |
| [docs](docs/) | Сайт, офлайн-демо, архитектура и руководства CLI |
