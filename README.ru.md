[English](README.md) · **[Открыть интерактивное демо](https://youuma1.github.io/cleanup-studio/demo/)** · [Сайт](https://youuma1.github.io/cleanup-studio/) · MIT · 9 языков · Без телеметрии

# Cleanup Studio — анализатор диска и AI-моделей для Windows

Утилита с открытым исходным кодом для Windows 10/11 (`.NET 10`, `Svelte 5`, `WebView2`, portable, без прав администратора, MIT, без телеметрии) — **v1.8.0**.

[![CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![License MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
[![Latest Release](https://img.shields.io/github/v/release/youuma1/cleanup-studio)](https://github.com/youuma1/cleanup-studio/releases/latest)

## Проверьте настройки Windows перед изменением

Tweaks 2.0 показывает текущие и будущие значения 14 настроек пользователя. Изменения не требуют UAC. Exact Snapshot Undo восстанавливает прежние значения с учётом их типа и отсутствия записи.

## Куда делось место на диске?

Запустите X-Ray одним нажатием. Найдите крупные файлы, изменённые за сутки, неделю или месяц. Сравните снимки, чтобы отличить недавнее изменение от реального прироста. В AI Radar выберите, какую копию модели сохранить.

**[Скачать для Windows x64 — Standalone](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)**

[Lite x64 · ~922 КБ](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip) · [ARM64](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip) · [SHA-256](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)

Windows 10/11. Всем сборкам нужен WebView2 Runtime. В Standalone уже есть .NET, для Lite нужен .NET 10 Desktop Runtime. У приложения нет цифровой подписи Authenticode, возможен запрос SmartScreen.

Или установите через [Scoop](https://scoop.sh) из личного бакета:

```powershell
scoop bucket add youuma1 https://github.com/youuma1/scoop-bucket
scoop install cleanup-studio
```

Перед запуском проверьте происхождение сборки через [GitHub Artifact Attestations](SECURITY.md#verify-release-provenance) и сверьте SHA-256 архива с `SHA256SUMS.txt`:

```powershell
gh attestation verify .\Standalone-x64.zip -R youuma1/cleanup-studio --signer-workflow youuma1/cleanup-studio/.github/workflows/release.yml
```

Подробнее о текущем статусе подписи (релизы не подписаны; предыдущая заявка в SignPath Foundation не была одобрена), ролях и условиях — в [политике подписи кода](docs/CODE_SIGNING_POLICY.md).

## Новое в 1.8.0

- **AI Radar 3.1 (экосистема локального ИИ 2026 и многофайловые модели):** поддержка LM Studio 0.4+ (`.lmstudio-home-pointer`, `LMSTUDIO_HOME`, `settings.json`, защита по процессу `llmster`), `llama.cpp` (GGUF без расширения по сигнатуре), `HF_HUB_CACHE`, ModelScope, Microsoft Foundry Local, Lemonade, Unsloth, Docker Model Runner (read-only OCI), Jan, Atomic Chat, AnythingLLM, Open WebUI Desktop, GPT4All, Msty, LocalAI, Stability Matrix, InvokeAI, SwarmUI и Whisper/TTS; атомарный групповой перенос и откат шардов GGUF + `mmproj`, Safetensors + `.index.json`, ONNX + `.onnx.data`, `.litertlm`/`.task`; поиск прерванных `ollama-partial`, `*.gguf.part`/`*.safetensors.download` и кэша Hugging Face Xet с 15-минутной защитой свежести и повторной проверкой перед переносом.
- **Developer Storage Inspector 2.0 и GPU-шейдеры:** добавлены кэши `Playwright`, `vcpkg`, `Deno`, `Zig`, `Flutter / Dart Pub`, `Electron`, `Cypress`, `Puppeteer`, `Intel ShaderCache`, поддержка `.slnx` / `.svelte-kit` / `.astro` в `DevSpace`, а также расширены правила кэшей шейдеров NVIDIA (`PerDriverVersion\DXCache`, `OptixCache`) и AMD (`DxcCache`, `VkCache`).
- **Zero-dependency `Core`, `System32` hardening и `Lite-x64.zip` ~922 КБ:** убраны зависимости `System.Management` и `ServiceController` (выровненные нативные вызовы `NtQuerySystemInformation` и `advapi32` SCM), P/Invoke закреплён на `DllImportSearchPath.System32`, встроенные JS/CSS сжаты Brotli (архив `Lite-x64.zip` ~922 КБ, SBOM — 74 компонента), в `FastScanner`/`DiskAnalyzer`/`Disk Space` добавлен учёт физического размера на диске (`PhysicalBytes`) для разрежённых и сжатых файлов NTFS без лишних syscalls.
- **«Корзина», «Центр отката», дубликаты, «Программы», `WinGet` и доступность:** проверка выбранных объектов по SHA-256 на месте, валидация всей группы при откате, дайджесты содержимого каталогов, CLI `--quarantine-check`, SSD/HDD-адаптивный 3-точечный `DuplicateFinder`, оптимизация `ProcessOwner`, блокировка скриптовых деинсталляторов (`cmd`/`powershell`/`wscript`/`cscript`/`mshta`) с переходом в «Параметры → Приложения», отображение поля издателя (`CompanyName` из метаданных версии локального `.exe`) в «Автозагрузке», мультиязычный парсинг `WinGet` (включая `0x8A150063` `PIN_DOES_NOT_EXIST` и полноширинное CJK `：`), очистка устаревших артефактов обновления в `UpdateSwap` + fallback при лимитах GitHub API, возврат фокуса в модалках (`confirmation.ts` / `ShortcutsDialog`) и +133 новых теста (`793 passed`).

## Новое в 1.7.0

Раздел «Карантин» теперь называется «Корзина». Системная корзина обозначена как «Корзина Windows». Хранилище и восстановление файлов работают по прежним путям. Добавлены предпросмотр папок и обновление из настроек. Проверка при запуске отключена по умолчанию и выполняется не чаще раза в сутки. Установка требует отдельного подтверждения. Приложение сверяет SHA-256 архива со списком из того же релиза. [Ограничения проверки](SECURITY.md).

![Главная панель Disk X-Ray на демонстрационных данных](docs/screenshots/dashboard.png)

[Светлая тема](docs/screenshots/light-theme.png) · [Карточка результата без имён и путей](docs/screenshots/share-card.png)

## Новое в 1.6.0

- **Граф общих AI-блобов (`AiBlobGraph`) и `EstimateReclaimable`:** учёт физической идентичности файлов (`vol:hi:lo`), кросс-экосистемных hardlink-ов и внешних ссылок; точная оценка реально освобождаемых байт при переносе группы в карантин с сохранением fail-closed `VerifyPlan` / `QuarantineSelected`.
- **Скриптуемый read-only CLI:** `--snapshot scan | diff | ai-report` (`--format json|markdown`, `--redact`/`--privacy`, JSON-поле `"mode"`, экспорт `--output` в UTF-8 без BOM, сохранение `exit code 5`, ASCII `-` в Markdown-заголовках).
- **Multi-Drive Overview, X-Ray и Dev Inspector:** дата последнего снимка и счётчик на карточках дисков, кнопка `Clear` в `Snapshot Diff`, сортировка `Largest Files` (числовая по размеру, пустые даты в конце), env-aware read-only dev-кэши (`HF_HOME` исключён из `TotalCacheBytes` как `ai-radar-ref`), 9 синхронизированных локалей (`690` ключей) и Lite-сборки ~0,99 МиБ x64 (`1 036 647` байт) / ~0,96 МиБ ARM64 (`1 009 558` байт).

[Интерактивная демоверсия](https://youuma1.github.io/cleanup-studio/demo/) работает на вымышленных данных. Изменения сбрасываются при перезагрузке страницы. [Политика безопасности](SECURITY.md) · [Политика подписи кода](docs/CODE_SIGNING_POLICY.md).

## Игры и системные инструменты

| Игровые библиотеки | Системные резервы и готовность к играм |
| --- | --- |
| [![Workshop, шейдеры и папки без манифеста](docs/screenshots/game-detective.png)](docs/screenshots/game-detective.png) | [![Разбор занятого места и проверка настроек Windows](docs/screenshots/system-readiness.png)](docs/screenshots/system-readiness.png) |

Найдите повторные установки игр на разных дисках и оставшиеся материалы Workshop. Папки без манифеста можно только открыть в Проводнике, поскольку в них могут быть моды и сохранения. Раздел системных резервов объясняет, чем занято место, и показывает игровой режим, планирование GPU, схему питания и параметры безопасности без их изменения.

- **Space Watch** сохраняет один замер свободного места в сутки. Запустите `--snapshot` или включите ежедневную задачу в настройках.
- **Предпросмотр дубликатов** загружает миниатюры JPEG и PNG по запросу. В режиме приватности он заблокирован.
- **Пресеты** переносят исключения по расширениям, язык, тему и настройки предпросмотра в JSON без локальных путей. При импорте приложение проверяет файл.

## Скриншоты

| Карта диска · HiDPI Treemap и изменения | AI Radar · Safe Reclaim Plan |
| --- | --- |
| ![Карта диска Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 2.0](docs/screenshots/ai-radar.png) |

| Инспектор Docker / WSL2 / кэшей разработчика и шейдеров | Безопасные твики Windows и обратимые переключатели |
| --- | --- |
| ![Инспектор хранилища разработчика и шейдеров](docs/screenshots/dev-inspector.png) | ![Твики Windows](docs/screenshots/tweaks-undo.png) |

## Возможности

| Раздел | Что доступно |
| --- | --- |
| **Карта диска, «Куда исчезло место?» и прогноз** | HiDPI Canvas Treemap, сравнение снимков за прошлый запуск / 7 / 30 дней без двойного подсчёта вложенных папок с переходом в ветку Treemap и честный линейный прогноз заполнения диска (нужно ≥ 3 ежедневных снимка). |
| **AI Radar 3.1** | Единый радар локальных моделей 2026: **Ollama** (fail-closed защита общих слоёв + групповой Undo + `*-partial`), **HuggingFace Hub** (модели, `.incomplete` и кэш Xet с защитой свежести, без `datasets--*`), **LM Studio 0.4+**, **llama.cpp**, **Foundry Local**, **ModelScope**, **Lemonade**, **Unsloth**, **Docker Model Runner** (read-only OCI), **ComfyUI** (`models` + `extra_model_paths.yaml`, `output` защищён, `temp` отдельно), **Stability Matrix / InvokeAI / SwarmUI**, **Jan**, **KoboldCpp** и кэши **vLLM / PyTorch / Triton / CUDA / ИИ-IDE**. Атомарная группировка шардов GGUF + `mmproj`, Safetensors + `index.json` и ONNX + `.onnx.data`. |
| **Инспектор Docker / WSL2 и шейдеров** | Диагностика по запросу в `Dev Space`: виртуальные диски Docker Desktop и WSL2 `.vhdx` открываются **строго только для чтения** с командами обслуживания (`docker system prune`, `wsl --shutdown`). Безопасный предпросмотр и Карантин для кэшей Gradle, Android SDK, Unity, Unreal DDC и DirectX/NVIDIA/AMD Shader Cache (исключая сохранения, проекты и моды). |
| **Очистка, Умные загрузки и Проекты** | Профильное сканирование кэшей (`Basic`, `GamerMedia`, `Developer`, `All`), «Умные загрузки» для забытых тяжёлых установщиков/образов/архивов и очистка артефактов сборки по манифестам. |
| **Дубликаты, остатки и Центр отката** | Выбор сохраняемой копии, отказоустойчивый журнал «Корзины» (`Prepared → Moved → Committed`) и единая лента отката действий с «Корзиной», автозагрузки и твиков реестра. |
| **Игры и Инструменты Windows** | Инвентаризация Steam/Epic в режиме чтения, автозагрузка с Fluent-тумблерами, WinGet (обновления, pins, история), безопасные пакеты AppX, 14 обратимых HKCU-твиков и справка по шорткатам (`?`). |
| **Безопасность, отчёты и 9 языков** | При запуске центра проверяются ACL FileGuard, права процесса и регистрация фильтра запросов WebView2. Отсутствие встроенной телеметрии и автоматических фоновых запросов указано отдельно как архитектурный инвариант. Доступны отчёты HTML/JSON schema v2 со встроенным SVG и `Privacy Mode`, 9 встроенных языков (`docs/TRANSLATING.md`) и ручная проверка релизов GitHub. |

### Отчёты и приватность экспорта

В настройках приложения скрытие данных в отчёте включено по умолчанию. Если его отключить, в отчёт могут попасть названия приложений и исходные пути файлов из «Корзины». Общий приватный режим принудительно скрывает эти данные. Даты, размеры и количество записей остаются видимыми. Для экспорта выберите новое имя файла на локальном несъёмном диске. В браузерном демо файлы не сохраняются.

## Командная строка

Read-only сканирование и экспорт отчётов schema v2 без запуска WebView2 (подробная справка — в **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --quarantine-check --privacy | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Профили: `Basic`, `Developer`, `GamerMedia`, `All`. Ключ `--clean-caches` используйте только после предварительного просмотра того же профиля с `--dry-run`.

## Архитектура безопасности · FileGuard + Zero-Trust WebView2

[Архитектура и восстановление данных](docs/architecture.md)

- **Zero-Network WebView2:** встроенные ресурсы обслуживаются строго на `https://app.cleanupstudio.localhost/` со строгим CSP (`connect-src 'none'`, 0 CDN), без `innerHTML` / `{@html}` / `eval` и без прав администратора.
- **Одноразовые планы и ACL FileGuard** — Для операций с планом приложение сверяет идентификаторы с данными на стороне C#. FileGuard проверяет пути и дескрипторы при защищённых файловых операциях. Tweaks 2.0 показывает изменения реестра и требует явного подтверждения.
- **Ноль фоновой телеметрии:** 0 сетевых запросов при запуске. Ручная проверка релизов GitHub выполняется только по клику на стороне C# с жёсткой валидацией ссылки на `https://github.com/youuma1/cleanup-studio/`. Подробности — в [SECURITY.md](SECURITY.md).

## Сборка из исходников

См. [CONTRIBUTING.md](CONTRIBUTING.md). Команда `.\Build.ps1 -Runtime all` выполняет `svelte-check`, сборку Vite, `CoreAndBridge.Tests`, публикует `Standalone` и `Lite` под `x64` и `ARM64`, собирает `Source.zip` и обновляет `artifacts/local/all/SHA256SUMS.txt`. Исходный код распространяется по [лицензии MIT](LICENSE); сторонние компоненты указаны в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Структура репозитория

| Каталог | Назначение |
| --- | --- |
| [src/App](src/App/) | Оболочка Windows и мост WebView2 |
| [src/Core](src/Core/) | Анализ диска и безопасная очистка |
| [ui](ui/) | Интерфейс Svelte и браузерное демо |
| [locales](locales/) | Словари перевода |
| [tests](tests/) | Тесты .NET и проверки прогресса |
| [packaging](packaging/) | Манифесты WinGet и Scoop, лицензии |
| [docs](docs/) | Сайт, демо и документация |

## Windows SmartScreen

Windows SmartScreen может предупреждать о неподписанном открытом EXE, пока у файла не накопится репутация. Перед запуском сверьте `Get-FileHash -Algorithm SHA256 ".\Standalone-x64.zip"` со строкой в `SHA256SUMS.txt` из официального релиза или [соберите приложение из исходников](CONTRIBUTING.md).
