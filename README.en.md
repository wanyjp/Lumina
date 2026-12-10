# 拾光 Lumina

<p align="center">
  <img src="Lumina.App/Assets/lumina-logo.png" alt="拾光 Lumina" width="96" />
</p>

<p align="center">
  A local-first productivity suite for Windows: clock, calendar, todos, clipboard, screenshots, focus, notes, and a password vault.
</p>

<p align="center">
  <a href="https://github.com/wanyjp/Lumina/actions/workflows/ci.yml"><img src="https://github.com/wanyjp/Lumina/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/wanyjp/Lumina/releases"><img src="https://img.shields.io/github/v/release/wanyjp/Lumina" alt="Release" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="License: MIT" /></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10" />
  <img src="https://img.shields.io/badge/Windows-10%202004%2B%20%7C%2011-0078D4" alt="Windows 10 2004+ / 11" />
</p>

<p align="center">
  Current version: <strong>v1.1.0</strong> · <a href="README.md">简体中文</a> · English
</p>

**Overview:** Lumina (拾光) is a local-first productivity suite for Windows, built with WPF and .NET 10. It combines a clock, calendar, todos, clipboard history, screenshot/OCR, countdowns, focus statistics, notes, and a locally encrypted password vault. No account, no cloud upload, and no telemetry.

---

## 1. Introduction

Lumina brings frequently used desktop utilities into one application. The main panel provides full controls, desktop widgets stay visible, and the tray handles background residency and quick access. Regular data is stored in a local SQLite database, screenshots and images are stored in local folders, and password data is encrypted with a key derived from the master password.

Design principles:

- **Local-first**: no cloud account and no automatic upload of user data.
- **Real capabilities**: system features are implemented with Windows APIs; unsupported cases degrade explicitly instead of pretending to succeed.
- **Layered architecture**: business layers do not depend directly on WPF, SQLite, or Win32; system capabilities are isolated in the adapter layer.
- **User-controlled data**: the database can be exported, restored, and reconciled; uninstalling keeps user data by default.

## 2. Features

| Module | Highlights |
| --- | --- |
| Clock | Digital clock, world clock (about 160 cities + fixed offsets), timer, stopwatch, Pomodoro, ambient sound mixer |
| Calendar | Horizontal/vertical month views, lunar terms and holidays, schedule CRUD, multi-day schedules, recurrence rules, reminders |
| Todos | Quick entry, four completion styles, priority, filtering/sorting, overdue markers, note-to-todo conversion |
| Clipboard | Text/image/file history, deduplication counts, multi-source merge and source details, tags, pinning, soft delete, privacy exclusions, floating window |
| Screenshot & color | Region/full-screen/window/delayed capture, annotations, pinned images, OCR, color picking and history palette |
| Countdown | Periodic anchors, urgency tiers, desktop widget, zoomed view |
| Focus statistics | Session records, daily goals, heatmap, period statistics and export |
| Notes | Markdown/checklists, autosave, zoom, desktop widget, conversion to todos |
| Password vault | Local encryption, master password creation/change/recovery, auto-lock, password generator, secure copy |
| Settings hub | Five themes, shortcuts, widgets, reminders, backup/restore, first-run onboarding |

Additional capabilities: system tray, run at startup, nine global/module hotkeys, desktop widgets, single-instance startup, EULA, data-directory fallback.

### 2.1 What's new in v1.1.0

- **Desktop widget glass upgrade**: the glass backdrop now uses a GPU optical baking pipeline with native-resolution rendering, SDF rounded corners, edge refraction, edge highlights, and chromatic dispersion, with theme-driven parameters and capture fallbacks;
- **Performance**: bitmap caching for card content, frame skipping, zero-copy readback, and a hybrid GDI/GPU path reduce active cost from about 188 ms/s per widget to about 62–78 ms/s per widget;
- **Recording-friendly modes**: new "Smart / Quality / Compatible" options; remote desktop or screen-recording scenarios can automatically fall back to sampling;
- **Stability fixes**: self-capture, solid-black cards, black edge frames, overall darkening, graininess, drag flicker, and static pixelation are fixed;
- **Vault enhancements**: entry categories expanded to 23, category field definitions, common/more category pickers, field validation, password strength bar, and a new creation flow;
- **Data migration**: database schema upgraded to v12 with `enc_fields` for category-specific vault fields; existing entries remain compatible;
- **UI details**: settings dropdowns close while scrolling, world clock horizontal layout, and glass refresh after theme/skin changes.

## 3. Screenshots

<p align="center">
  <img src="Lumina.App/Assets/lumina-logo.png" alt="Lumina logo" width="160" />
</p>

The public repository does not include development-stage screenshots to avoid exposing personal schedules, notes, or clipboard content. A set of sanitized screenshots will be added under `docs/images/`.

## 4. System requirements

- Windows 11 (recommended) or Windows 10 2004 (build 19041) and later, 64-bit;
- The installer is self-contained and does not require a separate .NET runtime;
- Building from source requires the .NET 10 SDK (`global.json` allows rolling forward to a newer major version).

## 5. Download and install

Download the latest installer from [GitHub Releases](https://github.com/wanyjp/Lumina/releases):

```text
Lumina-1.1.0-win-x64-setup.exe
```

Installation steps:

1. Run the installer and accept the end-user license agreement;
2. Choose "Install for me only" (default, no administrator) or "Install for all users" (UAC);
3. Optionally create a desktop shortcut or enable run-at-startup;
4. The first launch shows onboarding for theme, startup, clipboard privacy, and the master password.

The installer is not code-signed, so Windows SmartScreen or antivirus software may warn. Verify the SHA-256 published on the Release page before running it.

## 6. First launch and data location

User data is stored at:

```text
%APPDATA%\Lumina\
```

The program directory and data directory are separate: upgrades, uninstallation, or moving the program folder do not affect data. Uninstalling removes program files and shortcuts by default while keeping `%APPDATA%\Lumina`; to remove everything, export a backup first and delete the folder manually.

The data directory contains the database, screenshot/clipboard images, note attachments, backups, logs, and configuration. If `%APPDATA%` is not writable, the application falls back to `%LOCALAPPDATA%` and then `%TEMP%`.

## 7. Build from source

### 7.1 Requirements

- Windows 10 2004+ / Windows 11;
- .NET 10 SDK;
- Inno Setup 7 (`ISCC.exe`) to build the installer;
- PowerShell 5.1 or PowerShell 7.

### 7.2 Build and test

```powershell
dotnet restore Lumina.sln
dotnet build Lumina.sln -c Release
dotnet test Lumina.Tests\Lumina.Tests.csproj -c Release

# Full gate: layer check + build + tests + formatting
pwsh .\scripts\verify.ps1
```

### 7.3 Build the installer

```powershell
# Without ambient audio, useful for local installer verification
pwsh .\scripts\build-release.ps1 -SkipAudio

# With audio: point AudioSource at the audio folder
pwsh .\scripts\build-release.ps1 -AudioSource .\path\to\app_audio
```

The ambient audio pack is about 1.16 GB and is not stored in Git. The public repository keeps `THIRD-PARTY-AUDIO.md` as the source and license record. When audio is missing, the ambient module degrades to empty categories and shows a missing-resource message; other features are unaffected.

## 8. Project structure

```text
Lumina.sln
├─ Lumina.Domain          Domain models, enums, store interfaces (pure .NET)
├─ Lumina.Data            SQLite, migrations, repositories, backup and restore
├─ Lumina.Services        Business services, settings, themes, hotkeys, notifications, vault
├─ Lumina.SystemAdapters  Win32/WinRT adapters: clipboard, capture, audio, OCR, startup, crypto
├─ Lumina.UI.Wpf          WPF views, view models, controls, themes, onboarding
├─ Lumina.Widgets         Desktop widget host, glass material, layout persistence
├─ Lumina.App             Composition root, tray, startup watchdog, installer entry
├─ Lumina.Tests           xUnit v3 automated tests
├─ installer              Inno Setup script and EULA
└─ scripts                Build, verification, and layer-check scripts
```

## 9. Architecture and layering

- `Lumina.Domain`, `Lumina.Data`, and `Lumina.Services` are pure .NET libraries without WPF dependencies;
- The presentation layer depends only on service interfaces, writes no SQL directly, and calls no Win32/WinRT directly;
- System capabilities are isolated in `Lumina.SystemAdapters` for replaceability and testing;
- Single process, multiple windows: the main panel, desktop widgets, and tray share one service singleton and one database connection;
- Migrations use "add columns + backfill + compatible reads", with an automatic backup before migration and rollback on failure.

## 10. Data, privacy, and security

- Regular data is stored in local SQLite (WAL mode); screenshots and images are stored in local folders;
- The password vault derives keys with PBKDF2-SHA256 (600,000 iterations) and encrypts fields with AES-GCM; only a verification hash of the master password is stored;
- Clipboard supports exclusion rules, ignored applications, sensitive-content detection, and timed clearing after secure copy;
- Logs never contain passwords, master passwords, or clipboard bodies;
- The application makes no network requests and works fully offline;
- Backups are full database snapshots and do not include images/attachments under `files\`; copy the whole data directory when needed.

## 11. Testing and quality

- Automated tests: **681 passing** (0 failed, 0 skipped);
- CI: GitHub Actions runs `scripts/verify.ps1` on a Windows runner;
- Gates: Release build with 0 warnings and 0 errors, formatting, layer dependency check, and the full test suite;
- Database schema: v12; migrations, backup/restore, orphan-file reconciliation, vault categories, and interface freezes are covered by tests.

## 12. Known limitations

- The installer is not code-signed, so SmartScreen or antivirus software may warn;
- Windows 10 22H2 is supported on a best-effort basis; Windows 11 is the primary validation environment;
- The ambient audio pack is not distributed through Git; use the official installer or provide audio yourself;
- OCR depends on Windows language capabilities; some language packs must be installed manually;
- No cloud sync, multi-device sync, or online backup;
- The public source tree uses original synthesized notification sounds and does not contain third-party sound effects;
- The glass material requires Direct3D 11; when unavailable, it falls back to sampling or a solid background.

## 13. Contributing

Issues and pull requests are welcome. Before contributing, please read:

- [CONTRIBUTING.md](CONTRIBUTING.md): branching, commits, tests, and PR requirements;
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md): community code of conduct;
- [SECURITY.md](SECURITY.md): private vulnerability reporting;
- [README.md](README.md): Chinese project documentation.

## 14. License

- Source code: [MIT License](LICENSE);
- The "拾光 Lumina" name, logos, icons, and other brand assets are not covered by the MIT License and may not be used to distribute modified versions as official releases without written permission;
- Third-party components, audio, fonts, and icons follow their respective licenses. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and [THIRD-PARTY-AUDIO.md](THIRD-PARTY-AUDIO.md).

## 15. Third-party resources and acknowledgements

Thanks to the authors of all open-source components and audio assets. The complete list, versions, licenses, and source links are available in:

- [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
- [THIRD-PARTY-AUDIO.md](THIRD-PARTY-AUDIO.md)

## 16. Security disclosure

Please do not disclose unpatched security vulnerabilities in public issues. Use GitHub Private vulnerability reporting or the contact method described in `SECURITY.md`.
