[English](README.md) · **[Скачать для Windows](#скачать-и-выбрать-сборку)** · **[Попробовать в браузере](https://youuma1.github.io/cleanup-studio/demo/)** · [Сайт на русском](https://youuma1.github.io/cleanup-studio/?lang=ru) · [История изменений](CHANGELOG.md) · [Безопасность](SECURITY.md)

# Cleanup Studio — анализатор диска, обновлений и AI-моделей для Windows

**Один портативный open-source инструмент для Windows 10/11: покажет, что занимает диск, обновит программы из 20 источников, безопасно почистит кэши через обратимый карантин, проверит локальные AI-модели и применит обратимые твики Windows — без прав администратора, без телеметрии и по лицензии MIT.**

[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?label=release)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Лицензия MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11%20(x64%20%7C%20ARM64)-0078D4)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Lite x64 ~1,08 МБ](https://img.shields.io/badge/Lite%20x64-~1.08%20MB-14b8a6)](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)
[![Интерактивное демо](https://img.shields.io/badge/demo-live%20in%20browser-6366f1)](https://youuma1.github.io/cleanup-studio/demo/)

> **Статус ветки:** это ветка разработки `local/next-gen` поверх публичного релиза **v2.1.0**. Ссылки ниже устанавливают опубликованные сборки v2.1.0. Интерактивное демо и раздел «Next-gen preview» описывают то, что готовится в этой ветке — релизные архивы для неё ещё не опубликованы.

**За 30 секунд:** распакуйте ZIP, откройте **Cleanup Studio.exe** и выберите задачу. Ничего не перемещается и не меняется без вашего просмотра и подтверждения. Хотите сначала посмотреть? [Откройте офлайн-демо](https://youuma1.github.io/cleanup-studio/demo/) на синтетических данных.

[Проверить план очистки](https://youuma1.github.io/cleanup-studio/demo/#smart-scan) · [Исследовать диск](https://youuma1.github.io/cleanup-studio/demo/#disk-x-ray) · [Найти копии ИИ-моделей](https://youuma1.github.io/cleanup-studio/demo/#ai-radar) · [Посмотреть настройки Windows](https://youuma1.github.io/cleanup-studio/demo/#windows-tweaks)

![Главная панель Disk X-Ray на демонстрационных данных](docs/screenshots/dashboard.png)

[Светлая тема](docs/screenshots/light-theme.png) · [Карточка результата без имён и путей](docs/screenshots/share-card.png) · [Открыть браузерное демо](https://youuma1.github.io/cleanup-studio/demo/)

---

## Скачать и выбрать сборку

**Какой файл мне нужен?**

| Ваш компьютер с Windows | Скачать | Почему |
| --- | --- | --- |
| Windows 10/11 на обычном ПК Intel/AMD (**рекомендуется**) | **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Автономная сборка; дополнительно нужен только WebView2 Runtime, который уже есть в Windows 11 и большинстве сборок Windows 10. |
| Windows на ARM (Snapdragon, Surface Pro X и т. п.) | **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Автономная сборка для ARM64. Собрана и проверена в CI; на физическом ARM64-устройстве пока не тестировалась. |
| ПК x64 с уже установленным **.NET 10 Desktop Runtime (x64)** | **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Та же программа всего на **~1,08 МБ**; использует установленный runtime. |
| ПК ARM64 с уже установленным **.NET 10 Desktop Runtime (ARM64)** | **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Та же программа на **~1,05 МБ**; использует установленный runtime. |
| Пользователь Scoop | `scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket`, затем `scoop install cleanup-studio` | Устанавливает Standalone-сборку. |
| Пользователь WinGet | [`microsoft/winget-pkgs#508663`](https://github.com/microsoft/winget-pkgs/pull/508663) | Провалидированные манифесты лежат в [`packaging/winget/`](packaging/winget/); заявка всё ещё на рассмотрении. |

Архитектура указана в разделе **Параметры → Система → О системе → Тип системы**. Распакуйте ZIP и откройте **Cleanup Studio.exe** — установщик и обязательные записи в реестр не нужны. Всем сборкам нужен **WebView2 Runtime** от Microsoft Edge (он уже установлен в Windows 11 и актуальной Windows 10; если отсутствует — установите отдельно).

| Сборка | Архитектура | Размер опубликованной v2.1.0 | Особенности |
| --- | --- | ---: | --- |
| **Standalone-x64.zip** | x64 | 47 020 145 Б (~47,02 МБ) | Автономная сборка (.NET 10 внутри). [VirusTotal](https://www.virustotal.com/gui/file/7bf2906547b450e91605e4371d095ff7fccb98262145a1c071b0924439b4c7b5) |
| **Standalone-arm64.zip** | ARM64 | 45 104 009 Б (~45,10 МБ) | Автономная сборка для Windows ARM64. [VirusTotal](https://www.virustotal.com/gui/file/6ac73e1b08fc8fa7fd26dc2314eee08c3cd904cd19332a191056eee311f58633) |
| **Lite-x64.zip** | x64 | 1 080 467 Б (~1,08 МБ) | Нужен .NET 10 Desktop Runtime (x64) + WebView2. [VirusTotal](https://www.virustotal.com/gui/file/f46f70d262ccf0fef2e3e26089153df67f5319ef632ec7086635a359561afeb3) |
| **Lite-arm64.zip** | ARM64 | 1 051 842 Б (~1,05 МБ) | Нужен .NET 10 Desktop Runtime (ARM64) + WebView2. [VirusTotal](https://www.virustotal.com/gui/file/3653eab0fe99e56153cb4cda1bccf97df6c63daf5c8e81e7f3351ab8ecefd7a8) |

> **VirusTotal** · 29.12.2026 Bkav Pro отметил Lite-x64.zip как W32.Malware.22154A28 (1/68). Причина срабатывания не подтверждена; указываем факт без предположений.
>
> **Подпись и SmartScreen:** бинарники `v2.1.0` **не подписаны Authenticode**, поэтому SmartScreen может предупредить при первом запуске. Точный архив можно проверить по SHA-256 и GitHub Artifact Attestations ниже. Подробнее — в [политике подписи кода](docs/CODE_SIGNING_POLICY.md).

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
| Обновление пакетов из многих менеджеров | Да — **20 источников** + самообновление | Да — специализированный GUI для пакетных менеджеров | — | — | — |
| Карта диска и сравнение снимков | Да | — | Да — быстрее за счёт прямого чтения NTFS MFT | Да | — |
| Локальный AI Radar + граф общих блобов | Да | — | — | — | — |
| Обратимый карантин и точный откат твиков HKCU | Да | — | — | — | Удаление / шредер |
| 53 обратимых твика Windows + обнаружение дрейфа | Да | — | — | — | — |
| Portable ~1 МБ Lite + SBOM + attestations + онлайн-демо | Да | Установщик Windows | Portable | Portable | Portable |

> **Честные пометки:** **WizTree** всё ещё быстрее при прямом чтении NTFS MFT, потому что для этого нужны права администратора. **UniGetUI** — специализированный GUI для пакетных менеджеров с более широкими сценариями установки и удаления; Cleanup Studio делает упор на обновления с предпросмотром (безопасный массовый выбор, закрепления, поиск дублей, понятные подсказки при ошибках) вместе с диском, AI, очисткой и твиками в одном портативном приложении. **BleachBit** покрывает больше приложений-чистильщиков; Cleanup Studio выбирает обратимый карантин и явный предпросмотр. Бинарники Cleanup Studio пока не подписаны Authenticode, а ARM64 не проверялся на физическом железе. См. [Ограничения и честные оговорки](#ограничения-и-честные-оговорки).

---

## Next-gen preview (неопубликованная ветка)

Эти улучшения находятся в `local/next-gen` поверх v2.1.0. Браузерное демо пересобрано из этой ветки; релизные архивы ещё не опубликованы.

- **Центр обновлений — 20 источников + самообновление:** WinGet и 19 CLI-менеджеров (npm, pnpm, Bun, pip, pipx, uv, Cargo, Composer, Chocolatey, Scoop, .NET tools, модули PowerShell, модули PowerShell 7, расширения GitHub CLI, Skills, VS Code, **VS Code Insiders**, Cursor, VSCodium). До шести менеджеров опрашиваются параллельно, выбор «Проверить все источники» запоминается.
- **Более безопасные решения об обновлении:** дедупликация требует совпадения установленных версий и однозначных идентификаторов; повторно предложенная та же версия помечается и исключается из повторных массовых действий; запущенные приложения, закрепления и неизвестные версии защищены; фильтры **Patch + minor** и **Требуют проверки**; повтор источника без потери успешных результатов.
- **Понятные объяснения ошибок:** у каждой причины есть локализованный заголовок и конкретный следующий шаг (права администратора, запущенное приложение, контрольная сумма, сеть/DNS, лимит запросов, конфликт зависимостей, перезагрузка, таймаут, неизменившаяся версия), а исходный код выхода спрятан в «Подробности». Все **935** ключей синхронизированы для 9 языков.
- **53 обратимых твика Windows + 3 read-only диагностики AI:** новые настройки Проводника и ввода (цвета NTFS, все папки в навигации, прокрутка только активного окна), пометки осторожности, фильтр **Осторожно**, предпросмотр перед применением с точными снимками реестра, обнаружение дрейфа и профили без агрессивных настроек завершения работы.
- **Более удобный повседневный UX:** компактные раскладки 910×512 для «Обновлений», «Очистки» и Disk X-Ray; профиль, поиск и выбор в одной строке; поиск и просмотр только выбранных категорий очистки, сортировка по размеру и более ясные обозначения карантина; фильтр расширений в Disk X-Ray с сортировкой по объёму; массовый выбор в AI Radar и помощники «оставить одну копию».
- **AI Radar и остальные разделы:** граф общих слоёв строится только при раскрытии, сначала самые крупные слои, по 20 строк на страницу (примерно на 89% меньше DOM-узлов на графе из 2 000 слоёв); фильтр критических записей и раскрываемые команды в «Автозагрузке»; фильтр риска в «Приложениях Store»; локализованные доступные элементы и поддержка `prefers-reduced-motion`.
- **Проверено в этой ветке:** Release-сборка без предупреждений, Svelte/TypeScript/Vite, 1 397 C#-проверок, 1 400 нативных проверок WebView2 (`-Live`), JS-тесты, Playwright на 910×512 и 1280×800 для всех 9 языков.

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
| **Центр обновлений** | WinGet и 19 CLI-менеджеров (20 источников) + самообновление; параллельный опрос, точная дедупликация между менеджерами, повтор отдельного источника, закрепление и пропуск версий, безопасный массовый выбор, предупреждения о запущенных приложениях и UAC, понятные подсказки при ошибках, экспорт/импорт переносимого списка пакетов (до 500 ID). |
| **Disk X-Ray и прогноз** | HiDPI Canvas Treemap, Sunburst, логический и физический размер (`PhysicalBytes`) для разреженных/сжатых файлов NTFS, защита облачных заглушек OneDrive от случайной загрузки, фильтры крупных файлов по типу/размеру/расширению, **«Куда делось место?»** — сравнение снимков (с прошлого запуска / 7 / 30 дней) и линейный прогноз места (от 3 ежедневных снимков). |
| **AI Radar 3.1** | Единый радар для **Ollama**, **LM Studio 0.4+**, **`llama.cpp`**, **Foundry Local**, **ModelScope**, **HuggingFace Hub & Xet**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`output` строго исключён), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp** и кэшей **vLLM / PyTorch / Triton / CUDA / AI IDE** с графом общих блобов (`AiBlobGraph`) и групповыми мультифайловыми бандлами. |
| **Developer Storage Inspector 2.0** | Инспектор по запросу в `Dev Space`: виртуальные диски Docker Desktop и WSL2 `.vhdx` — **строго read-only** с копируемыми командами обслуживания. Безопасный предпросмотр и карантин для Gradle, Android SDK, Unity, Unreal DDC, Conda/Mamba, Poetry, Ruff, Triton, pre-commit, Composer, sccache, JetBrains Toolbox, Playwright, vcpkg, Deno, Zig, Godot, Electron, Cypress, Puppeteer, `CachedData` Cursor/Windsurf/VS Code и кэшей DirectX/NVIDIA/Optix/AMD/Intel (`PyTorch Hub` остаётся read-only `ai-radar-ref`). |
| **Очистка, «Умные загрузки» и Dev Space** | Профильные сканирования кэшей (`Basic`, `GamerMedia`, `Developer`, `All` — 56 правил), поиск и просмотр только выбранных категорий, разбор тяжёлых установщиков (`Умные загрузки`: `.exe`, `.msi`, `.msix`, `.appx`, `.iso`, `.img`, `.zip`, `.7z`, `.rar`, `.tar`/`.gz`/`.tgz`/`.xz`/`.bz2`/`.zst`) и очистка артефактов сборки по манифестам (`.sln`/`.slnx`, `Cargo.toml`, `package.json`, `pyproject.toml`, `build.zig`). |
| **Дубликаты, карантин и «Отмена»** | Поиск дубликатов по SHA-256 с адаптацией к SSD/HDD, явным выбором оригинала, журналируемый карантин (`Prepared → Moved → Committed`), проверка целостности SHA-256 на месте и единая лента отмены для карантина, автозагрузки и твиков HKCU. |
| **Игры, автозагрузка, Store и твики** | Read-only инвентаризация Steam/Epic, менеджер автозагрузки с фильтром критических записей и локальными метаданными `CompanyName`, безопасные пакеты AppX с фильтром риска, **53 обратимых твика HKCU + 3 read-only диагностики AI** с обнаружением дрейфа и пометками осторожности, `Ctrl+B` для боковой панели, палитра команд `Ctrl+K` и окно горячих клавиш `?`. |
| **Центр доверия, отчёты и 9 языков** | Проверки ACL FileGuard, привилегий процесса и фильтра запросов WebView2; отчёты HTML/JSON schema v2 с `Privacy Mode`; 9 встроенных Brotli-словарей (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS`, см. [docs/TRANSLATING.md](docs/TRANSLATING.md)); проверка релизов GitHub только по запросу. |

---

## Ограничения и честные оговорки

- Суммы Disk X-Ray логические и включают облачные заглушки; разреженные и сжатые файлы могут занимать меньше места на диске. Перемещение в карантин само по себе не доказывает, сколько места освободилось.
- Если восстановление карантина не завершено, закройте программы, использующие эти файлы, и обновите карантин. CLI-проверка целостности не трогает незавершённые журналы.
- «Куда делось место?» сравнивает ограниченный набор папок из снимков; путь, встречающийся только в одном снимке, показывает лишь место записи. В играх — до 100 элементов на страницу.
- Dev Space учитывает пользовательские корни кэшей из переменных окружения; пересекающиеся пути и ссылки на AI Radar остаются read-only и вне суммы.
- В карантине 100 групп на страницу; смена поиска или типа сбрасывает выбор. За одну пакетную очистку можно удалить до 10 000 групп после подтверждения.
- AI Radar принимает до 1 000 элементов за операцию. **Удалить навсегда** открывает проверку каждого выбранного элемента до системного подтверждения Windows; общие слои учитываются в оценке. Неудачная операция может оставить модель удалённой частично — пересканируйте перед повтором.
- Реальные установки, удаление программ, очистка пользовательских файлов и твики реестра проверяются только на изолированных фикстурах; на живых данных разработчика они не выполнялись. Физическое железо ARM64, тома ReFS и DISM с повышением прав пока не проверялись.

## CLI

Read-only сканирования, снимки, проверка целостности карантина и экспорт отчётов schema v2 без запуска WebView2 (полный справочник — в **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --snapshot ai-report --format markdown --redact | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Профили: `Basic`, `Developer`, `GamerMedia`, `All`. Используйте `--clean-caches` только после предпросмотра того же профиля через `--dry-run`. После закрытия программ, удерживающих файлы карантина, `--quarantine-retry` повторит прерванные перемещения или восстановление. Код 4 означает, что восстановление всё ещё не завершено.

## Безопасность · FileGuard и Zero-Trust WebView2

Подробности — в [docs/architecture.md](docs/architecture.md) и [SECURITY.md](SECURITY.md):

- **Zero-Network WebView2:** встроенные ресурсы UI отдаются только для точного origin `https://app.cleanupstudio.localhost/` со строгим CSP (`connect-src 'none'`, 0 CDN), без `innerHTML` / `{@html}` / `eval` и без прав администратора (`asInvoker`).
- **Одноразовые планы, `System32` P/Invoke и ACL FileGuard:** операции разрешают непрозрачные ID по нативному состоянию; P/Invoke DLL привязан к `DllImportSearchPath.System32`; `FileGuard` удерживает дескрипторы каталогов и отклоняет reparse points, junction и облачные заглушки OneDrive.
- **Безопасный запуск процессов:** внешние инструменты запускаются с `UseShellExecute = false`, проверенными списками аргументов (никаких строк команд от рендерера) и без принудительного завершения уже запущенного установщика.
- **Ноль фоновой телеметрии:** при запуске сетевых запросов нет. Проверка обновлений выполняется только по команде или после явного включения (не чаще раза в 24 часа) и сверяет архив с `SHA256SUMS.txt` того же релиза.

## Сборка из исходников

См. [CONTRIBUTING.md](CONTRIBUTING.md). `.\Build.ps1 -Runtime all` запускает `svelte-check`, сборку Vite, `CoreAndBridge.Tests`, публикует `Standalone` и `Lite` для `x64` и `ARM64`, собирает `Source.zip`, обновляет `inputs.cdx.json` и пишет `artifacts/local/all/SHA256SUMS.txt`. Исходный код — [лицензия MIT](LICENSE); [сторонние уведомления](THIRD-PARTY-NOTICES.md) применяются отдельно.

## Структура репозитория

| Каталог | Назначение |
| --- | --- |
| [src/App](src/App/) | Оболочка Windows, CLI, обновление и мост WebView2 |
| [src/Core](src/Core/) | Анализ диска без зависимостей, источники обновлений, AI Radar, FileGuard и защита очистки |
| [ui](ui/) | Интерфейс Svelte 5 и синтетическое браузерное демо |
| [locales](locales/) | 9 словарей переводов (935 синхронизированных ключей) |
| [tests](tests/) | Регрессионный набор .NET (1 397 консольных и 1 400 нативных проверок), проверки вёрстки и браузерного демо |
| [packaging](packaging/) | Манифесты WinGet и Scoop, лицензии сторонних компонентов |
| [docs](docs/) | Сайт, офлайн-демо, архитектура и руководства CLI |
