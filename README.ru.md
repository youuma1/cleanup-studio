# Cleanup Studio

[![Windows CI](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml/badge.svg)](https://github.com/youuma1/cleanup-studio/actions/workflows/ci.yml)
[![Последний релиз](https://img.shields.io/github/v/release/youuma1/cleanup-studio?color=13815e)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Лицензия: MIT](https://img.shields.io/badge/license-MIT-444)](LICENSE)
[![Windows 10/11 x64 & ARM64](https://img.shields.io/badge/Windows%2010%2F11-x64%20%7C%20ARM64-1765ce)](https://github.com/youuma1/cleanup-studio/releases/latest)
[![Zero Telemetry](https://img.shields.io/badge/telemetry-zero-007865)](SECURITY.md)

[English](README.md) · [Сайт и демо](https://youuma1.github.io/cleanup-studio/) · [Безопасность](SECURITY.md) · [Аудит релиза](AUDIT.md) · [История версий](CHANGELOG.md) · [Сборка и участие](CONTRIBUTING.md)

**Быстрая студия анализа диска и безопасной очистки Windows 10/11 без телеметрии** (`.NET 10`, Win32/DWM + `WebView2`, `Svelte 5`). Узнайте, куда ушло место на диске, до удаления первого байта: интерактивный HiDPI Treemap, **AI & ML Storage Radar** (Ollama, HuggingFace, LM Studio, GGUF/ComfyUI, кэши CUDA и ИИ-IDE), очистка артефактов сборки, «Умные загрузки», Единый центр отката, 5 тем (`Light`, `Dark`, `Midnight`, `Graphite`, `AMOLED`), `EN`/`RU` и `Privacy Mode`.

[![Демо Cleanup Studio](docs/screenshots/demo.gif)](https://youuma1.github.io/cleanup-studio/)

## Скачать

Скачайте нужный архив и `SHA256SUMS.txt` со страницы **[GitHub Releases](https://github.com/youuma1/cleanup-studio/releases/latest)**:

| Сборка | Архитектура | Размер | Примечание |
| --- | --- | --- | --- |
| **[Standalone-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-x64.zip)** | Windows x64 | ~45 МБ | **Рекомендуется — запуск в 1 клик, .NET 10 уже внутри** |
| **[Standalone-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Standalone-arm64.zip)** | Windows ARM64 | ~43 МБ | Автономная сборка для Windows на ARM64 |
| **[Lite-x64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-x64.zip)** | Windows x64 | ~1 МБ | Требует установленную .NET 10 Desktop Runtime (x64) |
| **[Lite-arm64.zip](https://github.com/youuma1/cleanup-studio/releases/latest/download/Lite-arm64.zip)** | Windows ARM64 | ~1 МБ | Требует установленную .NET 10 Desktop Runtime (ARM64) |
| **[SHA256SUMS.txt](https://github.com/youuma1/cleanup-studio/releases/latest/download/SHA256SUMS.txt)** | Все | — | Контрольные суммы SHA-256 всех релизных архивов и `Source.zip` |

> Обе версии используют встроенную среду Microsoft Edge WebView2 Runtime. Запускайте **Cleanup Studio.exe** от обычного пользователя (без прав администратора).

```powershell
Get-FileHash .\Standalone-x64.zip -Algorithm SHA256
```

Для портативного хранения настроек используйте флаг `--portable` в доверенной папке с правом записи (при отказе проверки `FileGuard` настройки безопасно вернутся в `LocalAppData`).

## Скриншоты

| Карта диска · HiDPI Treemap и прогноз | AI & ML Storage Radar (Privacy Mode) |
| --- | --- |
| ![Карта диска Treemap](docs/screenshots/disk-treemap.png) | ![AI & ML Storage Radar](docs/screenshots/ai-radar.png) |

| Безопасные твики Windows и обратимые переключатели |
| --- |
| ![Твики Windows](docs/screenshots/tweaks-undo.png) |

## Возможности

| Раздел | Что доступно |
| --- | --- |
| **Карта диска и прогноз** | HiDPI Canvas Treemap, категории файлов, сравнение со снимками и линейный прогноз заполнения диска (при ≥ 3 ежедневных замерах). |
| **AI & ML Storage Radar** | Безопасный скан локальных моделей **Ollama** (с живой защитой общих слоёв между манифестами), **HuggingFace Hub** (модели и `.incomplete`, без `datasets--*`), **LM Studio**, весов **GGUF / ComfyUI / SD** и ML-кэшей (**PyTorch / Triton / CUDA / ИИ-IDE**). Поиск дубликатов по размеру + SHA-256, перенос строго в обратимый **Карантин**. |
| **Очистка, Умные загрузки и Проекты** | Профильное сканирование кэшей (`Базовая`, `Геймер и медиа`, `Разработчик`, `Все безопасные`), поиск забытых тяжёлых установщиков/образов/архивов в «Загрузках» (документы и фото никогда не затрагиваются) и очистка артефактов сборки по манифестам. |
| **Дубликаты, остатки и Центр отката** | Выбор сохраняемой копии, карантин и единая лента отката записей карантина, автозагрузки и твиков реестра. |
| **Игры** | Инвентаризация библиотек Steam, Workshop, кэша шейдеров и Epic Games в режиме «только чтение» (сохранения и игры не удаляются). |
| **Инструменты Windows** | Автозагрузка с Fluent-тумблерами, WinGet (обновления, закрепления, история), безопасные пакеты AppX и 10 обратимых HKCU-твиков. |
| **Безопасность и отчёты** | Живой статус инвариантов (`FileGuard ACL 0x500D0156`, WebView2 Zero-Network и Non-Admin, Zero Telemetry), локальный аудит-лог под защитой `FileGuard`, отчёты HTML/JSON с `Privacy Mode`, C# PNG Share Card и ручная проверка релизов GitHub по клику. |

## Командная строка

```powershell
& '.\Cleanup Studio.exe' --version | Out-Host
& '.\Cleanup Studio.exe' --dry-run --json --profile Basic | Out-Host
& '.\Cleanup Studio.exe' --diagnostics-json | Out-Host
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
