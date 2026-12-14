# Cleanup Studio

[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?color=13815e)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Лицензия: MIT](https://img.shields.io/badge/license-MIT-444)](LICENSE)
[![Windows 10/11 x64 & ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-1765ce)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Zero Telemetry](https://img.shields.io/badge/telemetry-zero-007865)](SECURITY.md)

[English](README.md) · [Сайт и демо](https://youuma1.github.io/cleanup-studio/) · [Справка CLI](docs/CLI.md) · [Перевод](docs/TRANSLATING.md) · [Безопасность](SECURITY.md) · [Аудит релиза](AUDIT.md) · [История версий](CHANGELOG.md) · [Сборка и участие](CONTRIBUTING.md)

**Быстрая студия анализа диска и безопасной очистки Windows 10/11 без телеметрии** (`.NET 10`, Win32/DWM + `WebView2`, `Svelte 5`, старт `~460 мс`, `Lite-x64` `~1,17 МиБ`, **325+ автотестов**). Узнайте, куда ушло место на диске, до удаления первого байта: **«Куда исчезло место?»** (сравнение снимков за прошлый запуск / 7 / 30 дней), **Инспектор Docker / WSL2 / кэшей разработчика и шейдеров** (`.vhdx` строго только чтение), **AI Radar 2.0** (Ollama, HuggingFace, LM Studio, ComfyUI, Jan, KoboldCpp, vLLM + кросс-экосистемный поиск дубликатов с защитой hard links), HiDPI Treemap, Единый центр отката, **9 языков** (`EN`, `RU`, `DE`, `ES`, `FR`, `ZH-CN`, `JA`, `PT-BR`, `CS` + «Как в Windows»), 5 тем и `Privacy Mode`.

[![Демо Cleanup Studio](docs/screenshots/demo.gif)](https://youuma1.github.io/cleanup-studio/)

## Скачать

Скачайте нужный архив и `SHA256SUMS.txt` со страницы **[GitHub Releases](https://github.com/youuma1/cleanup-studio/releases/latest)**:

| Сборка | Архитектура | Размер | Примечание |
| --- | --- | --- | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Windows x64 | ~45,1 МиБ | **Рекомендуется — запуск в 1 клик, .NET 10 уже внутри** |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Windows ARM64 | ~43,3 МиБ | Автономная сборка для Windows на ARM64 |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Windows x64 | ~1,17 МиБ | Требует установленную .NET 10 Desktop Runtime (x64) |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Windows ARM64 | ~1,14 МиБ | Требует установленную .NET 10 Desktop Runtime (ARM64) |
| **[SHA256SUMS.txt](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)** | Все | — | Контрольные суммы SHA-256 всех релизных архивов и `Source.zip` |

> Обе версии используют встроенную среду Microsoft Edge WebView2 Runtime. Запускайте **Cleanup Studio.exe** от обычного пользователя (без прав администратора).

```powershell
Get-FileHash .\Standalone-x64.zip -Algorithm SHA256
```

Для портативного хранения настроек используйте флаг `--portable` в доверенной папке с правом записи (при отказе проверки `FileGuard` настройки безопасно вернутся в `LocalAppData`).

## Скриншоты

| Карта диска · HiDPI Treemap и изменения | AI Radar 2.0 (Privacy Mode) |
| --- | --- |
| ![Карта диска Treemap](docs/screenshots/disk-treemap.png) | ![AI Radar 2.0](docs/screenshots/ai-radar.png) |

| Инспектор Docker / WSL2 / кэшей разработчика и шейдеров | Безопасные твики Windows и обратимые переключатели |
| --- | --- |
| ![Инспектор хранилища разработчика и шейдеров](docs/screenshots/dev-inspector.png) | ![Твики Windows](docs/screenshots/tweaks-undo.png) |

## Возможности

| Раздел | Что доступно |
| --- | --- |
| **Карта диска, «Куда исчезло место?» и прогноз** | HiDPI Canvas Treemap, сравнение снимков за прошлый запуск / 7 / 30 дней без двойного подсчёта вложенных папок с переходом в ветку Treemap и честный линейный прогноз заполнения диска (нужно ≥ 3 ежедневных снимка). |
| **AI Radar 2.0** | Единый радар локальных моделей: **Ollama** (fail-closed защита общих слоёв + групповой Undo), **HuggingFace Hub** (модели и `.incomplete`, без `datasets--*`), **LM Studio**, **ComfyUI** (`models` + `extra_model_paths.yaml`, `output` защищён, `temp` отдельно), **Jan**, **KoboldCpp** и кэши **vLLM / PyTorch / Triton / CUDA / ИИ-IDE**. Кросс-экосистемный поиск дубликатов (размер → SHA-256, без ложных срабатываний на hard links) с кнопкой «Оставить эту копию». |
| **Инспектор Docker / WSL2 и шейдеров** | Диагностика по запросу в `Dev Space`: виртуальные диски Docker Desktop и WSL2 `.vhdx` открываются **строго только для чтения** с командами обслуживания (`docker system prune`, `wsl --shutdown`). Безопасный предпросмотр и Карантин для кэшей Gradle, Android SDK, Unity, Unreal DDC и DirectX/NVIDIA/AMD Shader Cache (исключая сохранения, проекты и моды). |
| **Очистка, Умные загрузки и Проекты** | Профильное сканирование кэшей (`Basic`, `GamerMedia`, `Developer`, `All`), «Умные загрузки» для забытых тяжёлых установщиков/образов/архивов и очистка артефактов сборки по манифестам. |
| **Дубликаты, остатки и Центр отката** | Выбор сохраняемой копии, отказоустойчивый журнал Карантина (`Prepared → Moved → Committed`) и единая лента отката карантина, автозагрузки и твиков реестра. |
| **Игры и Инструменты Windows** | Инвентаризация Steam/Epic в режиме чтения, автозагрузка с Fluent-тумблерами, WinGet (обновления, pins, история), безопасные пакеты AppX, 10 обратимых HKCU-твиков и справка по шорткатам (`?`). |
| **Безопасность, отчёты и 9 языков** | Живой статус инвариантов (`FileGuard ACL 0x500D0156`, WebView2 Zero-Network и Non-Admin, Zero Telemetry), отчёты HTML/JSON schema v2 со встроенным SVG и `Privacy Mode`, 9 встроенных языков (`docs/TRANSLATING.md`) и ручная проверка релизов GitHub. |

## Командная строка

Read-only сканирование и экспорт отчётов schema v2 без запуска WebView2 (подробная справка — в **[docs/CLI.md](docs/CLI.md)**):

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --scan-json --profile Basic --privacy | Out-Host
& '.\Cleanup Studio.exe' --report --format html --privacy --output .\report.html
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
```

Профили: `Basic`, `Developer`, `GamerMedia`, `All`. Ключ `--clean-caches` используйте только после предварительного просмотра того же профиля с `--dry-run`.

## Архитектура безопасности · FileGuard + Zero-Trust WebView2

- **Zero-Network WebView2:** встроенные ресурсы обслуживаются строго на `https://app.cleanupstudio.localhost/` со строгим CSP (`connect-src 'none'`, 0 CDN), без `innerHTML` / `{@html}` / `eval` и без прав администратора.
- **Одноразовый `planId` + `FileGuard` ACL (`0x500D0156`):** интерфейс оперирует только непрозрачными ID; любая мутация требует краткоживущего `planId`, нативного подтверждения Windows и проверки reparse/junction и исключений.
- **Ноль фоновой телеметрии:** 0 сетевых запросов при запуске. Ручная проверка релизов GitHub выполняется только по клику на стороне C# с жёсткой валидацией ссылки на `https://github.com/youuma1/cleanup-studio/`. Подробности — в [SECURITY.md](SECURITY.md).

## Сборка из исходников

См. [CONTRIBUTING.md](CONTRIBUTING.md). Команда `.\Build.ps1 -Runtime all` выполняет `svelte-check`, сборку Vite, `CoreAndBridge.Tests`, публикует `Standalone` и `Lite` под `x64` и `ARM64`, собирает `Source.zip` и обновляет `release/SHA256SUMS.txt`. Исходный код распространяется по [лицензии MIT](LICENSE); сторонние компоненты указаны в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Windows SmartScreen

Windows SmartScreen может предупреждать о неподписанном открытом EXE, пока у файла не накопится репутация. Перед запуском сверьте `Get-FileHash -Algorithm SHA256 ".\Standalone-x64.zip"` со строкой в `SHA256SUMS.txt` из официального релиза или [соберите приложение из исходников](CONTRIBUTING.md).
