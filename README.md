<h1 align="center">
  <a href="https://github.com/get1024/Spotright"><img src="docs/images/icon.png" alt="Spotright app icon" width="128" height="128"></a><br>
  Spotright
</h1>

<p align="center">
  A native Windows launcher with Liquid Glass craft. Fast, lightweight, and open source.
</p>

<p align="center">
  <a href="#features"><strong>Features</strong></a> ·
  <a href="#install"><strong>Install</strong></a> ·
  <a href="#keyboard"><strong>Keyboard</strong></a> ·
  <a href="docs/architecture.md"><strong>Architecture</strong></a> ·
  <a href="README.zh-CN.md"><strong>简体中文</strong></a>
</p>

<p align="center">
  <a href="https://github.com/get1024/Spotright/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/release/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=RELEASE&amp;logo=lu:Tag&amp;valueColor=60A5FA" /><img alt="Latest release" src="https://shieldcn.dev/github/release/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=RELEASE&amp;logo=lu:Tag&amp;valueColor=2563EB" /></picture></a>
  <a href="https://github.com/get1024/Spotright/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/downloads/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=A78BFA" /><img alt="Total downloads" src="https://shieldcn.dev/github/downloads/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=7C3AED" /></picture></a>
  <a href="https://github.com/get1024/Spotright/actions/workflows/release.yml"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/ci/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;workflow=release.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=4ADE80" /><img alt="Release build status" src="https://shieldcn.dev/github/ci/get1024/Spotright.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;workflow=release.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=16A34A" /></picture></a>
  <br>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/WINDOWS-10%2B.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Monitor&amp;valueColor=38BDF8" /><img alt="Windows 10 or 11" src="https://shieldcn.dev/badge/WINDOWS-10%2B.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Monitor&amp;valueColor=0284C7" /></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/AVALONIA-12%20%2B%20.NET%2010.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=dotnet&amp;valueColor=A78BFA" /><img alt="Avalonia 12 &amp; .NET 10" src="https://shieldcn.dev/badge/AVALONIA-12%20%2B%20.NET%2010.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=dotnet&amp;valueColor=7C3AED" /></picture>
  <a href="LICENSE"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Scale" /><img alt="License: AGPL-3.0" src="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Scale" /></picture></a>
</p>

<p align="center">
  <img src="docs/screenshot.png" alt="Spotright command palette">
</p>

Built with Avalonia 12, SkiaSharp SkSL shaders, and .NET 10. Real optical Liquid Glass, native Windows integration, zero Electron, zero telemetry.

> Originated as a Windows port of [Tinycast](https://github.com/abue-ammar/tinycast) and evolved into an independent native Windows launcher. On macOS? Go use the original **Tinycast**!

## Features

- **Real SkSL Liquid Glass Palette**: summon anywhere with <kbd>Alt</kbd>+<kbd>Space</kbd>. Features an exact 26px G² continuous squircle silhouette, Snell's Law rim refraction with subtle RGB dispersion, live glass-over-glass floating capsules, and automatic Dark / Light adaptation.
- **Instant App & Windows Settings Launcher**: indexes desktop and Store/MSIX apps from `shell:AppsFolder` plus 55 curated bilingual Windows Settings (`ms-settings:*` and Control Panel tools) with fuzzy alignment, custom aliases, per-entry hotkeys, and built-in ICU romanization / Chinese Pinyin (`wx` finds 微信) — rendered with premultiplied Lanczos-3 crisp app icons.
- **Inline Calculator, Units, Currency, Date & Color**: type math expressions, unit conversions (`180 cm in ft`), currency (`100 USD to CNY`), date math (`3 weeks from today`), or colors (`#3B82F6`) directly in search for an instant Liquid Glass result banner and searchable history.
- **Clipboard History, OCR & Sequential Paste**: SQLite + FTS5 clipboard history capturing text, links, colors, images (with optional Windows OCR indexing), and files — with split-pane previews, pinning, editing, excluded-app privacy rules, and a FIFO/LIFO sequential paste queue.
- **Snippets & Text Expansion**: Markdown-backed snippets with YAML frontmatter, dynamic placeholders (`{clipboard}`, `{date}`, `{time}`, `{uuid}`, `{cursor}`, `{argument}`), and optional global keyword auto-expansion.
- **Quicklinks & 2D Emoji Grid**: parametric web/path/app quicklinks with inline `{argument}` prompts and keyword prefixes (`g query`), plus a 650+ bilingual EN/ZH/Pinyin Emoji & Symbols picker with 2D arrow navigation and Fitzpatrick skin-tone tones.
- **Everything-Powered File Search**: integrates with [voidtools Everything](https://www.voidtools.com/) for instant NTFS search, inline hits from three characters, and a split-pane **Search Files** (<kbd>Tab</kbd>) view with type filters, thumbnails, and monospaced source previews.
- **Window Management, Layouts, Rooms & Switcher**: 39 DWM-border-compensated window commands (halves, thirds, quarters, multi-monitor throw, center, undo), presets (FancyZones / Rectangle / Magnet / Spectacle), saved multi-monitor Layouts, virtual Rooms with parking/restore, and an MRU Window Switcher.
- **System Actions, Liquid Glass HUD & Menu Search**: 32 native Windows actions (volume, brightness, Dark/Light mode, Bluetooth, Wi-Fi, Sleep/Lock/Trash with destructive confirmation) with a click-through Liquid Glass HUD, plus live UI Automation Menu Search for the active application.
- **Floating Markdown Notes, Offline Dictionary & Custom Commands**: always-on-top Markdown Quick Notes with interactive checkboxes, an offline bilingual dictionary with IPA & morphological stemming, streaming Job-Object Custom Commands, safe Recycle-Bin-only App Uninstaller, and Windows Automations.
- **BYOK AI Chat, Quick AI, MCP & Quick Actions**: streaming multi-provider AI (OpenAI, Anthropic, Gemini, OpenRouter, Ollama, CLI) with `<think>` folding, citations, token/cost telemetry, `@handle` MCP tool integration (with PKCE OAuth & 3-way trust), and selection-aware Quick Actions with an inline word-level diff window — API keys stored strictly in Windows DPAPI (`secrets.dpapi`).
- **Calendar, Mirrored Camera, 12-Column Widgets, Local Dictation & Extensions**: ICS/meeting detection (Zoom, Teams, Meet, Feishu, DingTalk, Tencent Meeting) with optional auto-join and instant-shutoff WinRT Camera preview, 12-column live Liquid Glass dashboard widgets (CPU/RAM/Net sparklines, World Clocks, Weather, Now Playing, Agenda), local speech Dictation with a 21-band audio HUD, and out-of-process JSON-RPC Extensions.
- **Native 24-Tab Settings, E2EE Cloud Sync, Backup & Deep Links**: 24 live Fluent + Liquid Glass Settings tabs with live fuzzy search, interactive shortcut recorder, per-command / Hyper Key hotkeys, encrypted `.rayconfig` import/export, `spotright://` deep links, zero-knowledge AES-256-GCM Cloud Sync (Folder / OneDrive / WebDAV), and GitHub Releases updater.

> [!NOTE]
> File search requires **Everything 1.4 or later** to be running. Spotright communicates with it via the MIT-licensed Everything SDK; if Everything is not running, Search Files offers one-click launch or download.

## Install

On Windows 10 (1903+) or Windows 11 (`x64` and `ARM64`):

- **Windows Installer (Recommended)**: Download `Spotright-*-win-x64-Setup.exe` (or `win-arm64-Setup.exe`) from [Releases](https://github.com/get1024/Spotright/releases) and run the installer. Supports per-user installation without admin privileges or optional system-wide installation.
- **Portable**: Download the self-contained `.zip` archive from [Releases](https://github.com/get1024/Spotright/releases), extract it anywhere, and run `Spotright.exe`.

No separate .NET runtime installation is required.

## Keyboard

| Keys | Action |
| --- | --- |
| <kbd>Alt</kbd>+<kbd>Space</kbd> | Show or hide the palette (configurable) |
| <kbd>↑</kbd> <kbd>↓</kbd> | Move selection; <kbd>↓</kbd> on the compact bar expands it |
| <kbd>Enter</kbd> | Run primary action |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | Open the Actions menu for the selected row |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Open file location / Show in Explorer |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | Run as administrator |
| <kbd>Alt</kbd>+<kbd>Enter</kbd> | File properties |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> | Copy path (apps) / copy file (files) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | Add to or remove from Favorites |
| <kbd>Ctrl</kbd>+<kbd>1</kbd>…<kbd>9</kbd> | Launch a favorite directly |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | File type filter (Search Files) |
| <kbd>Ctrl</kbd>+<kbd>Delete</kbd> | Move file to Recycle Bin |
| <kbd>Tab</kbd> | Hop between root search and Search Files, carrying the query |
| <kbd>Esc</kbd> | Clear query → go back → collapse → hide |

## Settings

Preferences live in `%LOCALAPPDATA%\Spotright\settings.json` (Debug builds use `Spotright Dev`) and reload automatically on summon. Open it from the palette menu, tray icon, or the **Spotright Settings** command.

```json
{
  "hotkey": "Alt+Space",
  "windowMode": "compact",
  "searchSensitivity": "medium",
  "fileResultsInLauncher": true,
  "showSuggestions": true,
  "followCursor": true,
  "popToRootSeconds": 90,
  "launchAtLogin": false
}
```

Learned ranking (`launcher-ranking.json`) and favorites (`favorites.json`) stay strictly local in the same folder.

## Build from Source

Requires Windows 10 1903+ (Windows 11 recommended) and the [.NET 10 SDK](https://dotnet.microsoft.com/download). Visual Studio is not required.

```powershell
dotnet test --project tests/Spotright.Core.Tests
dotnet build src/Spotright/Spotright.csproj -p:Platform=x64
.\src\Spotright\bin\x64\Debug\net10.0-windows10.0.22621.0\Spotright.exe
```

Publish a self-contained portable release:

```powershell
dotnet publish src/Spotright/Spotright.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

See [docs/architecture.md](docs/architecture.md) for an overview of the architecture and design.

## Code Signing Policy

Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

### What Is Signed
- **Spotright binaries**: `Spotright.exe`, `Spotright.dll`, and `Spotright.Core.dll` (for `win-x64` and `win-arm64`), included in both the portable `.zip` archive and the Windows installer.
- **Windows installers**: `Spotright-*-win-x64-Setup.exe` and `Spotright-*-win-arm64-Setup.exe`.
- **Build provenance**: All signed releases are built exclusively from tagged commits in this public repository via GitHub Actions on GitHub-hosted runners. Local developer builds are never signed.
- **Excluded third-party binaries**: Third-party components retain their original vendor signatures and are never re-signed with Spotright's certificate — including voidtools' MIT-licensed `Everything64.dll` and `EverythingARM64.dll` (signed by `voidtools PTY LTD`) and self-contained .NET / runtime libraries (signed by Microsoft).

### Team Roles
- **Authors / Committers**: [@get1024](https://github.com/get1024) (repository maintainers with commit access).
- **Reviewers**: [@get1024](https://github.com/get1024) (all external pull requests are reviewed before merging).
- **Approvers**: [@get1024](https://github.com/get1024) (manually reviews build provenance and approves every release signing request in SignPath).
- Multi-factor authentication (MFA) is enforced on all GitHub and SignPath accounts with repository or signing access.

### Privacy Policy
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Spotright stores settings, clipboard history, AI chat history, snippets, notes, quicklinks, learned ranking, and favorites strictly locally under `%LOCALAPPDATA%\Spotright\`; API keys, OAuth tokens, and sync secrets are encrypted per-user via Windows DPAPI in `secrets.dpapi` and never written to `settings.json`. Optional file search communicates locally via IPC with [voidtools Everything](https://www.voidtools.com/). All network access is strictly user-configured or toggleable in Settings with zero telemetry: Calculator currency conversion (`api.frankfurter.dev`), optional GitHub Releases update checks (`api.github.com`), optional Weather widget (`api.met.no`), optional ICS calendar feeds, user-configured BYOK AI / MCP endpoints, and optional zero-knowledge AES-256-GCM Cloud Sync (local/OneDrive folder or user-supplied WebDAV server).

### Verifying Signatures
Right-click any downloaded installer or `Spotright.exe` → **Properties** → **Digital Signatures** and confirm the signer is **SignPath Foundation**, or run in PowerShell:

```powershell
Get-AuthenticodeSignature .\Spotright-*-Setup.exe | Format-List Status, SignerCertificate
```

## Acknowledgments

Spotright started as a Windows port and re-implementation of [Tinycast](https://github.com/abue-ammar/tinycast) by [@abue-ammar](https://github.com/abue-ammar), which is built natively for macOS.

Huge thanks to Abue Ammar for the clean architecture, ranking design, and fast, local-first philosophy that laid the foundation for this project. Building on those ideas, Spotright is rewritten in .NET 10 / Avalonia 12 and expanded specifically for Windows with SkSL Liquid Glass rendering, Everything file search, ICU/Pinyin matching, clipboard OCR, and a native settings suite.

Spotright is an independent community project and is not affiliated with or endorsed by Tinycast — please report Windows-specific issues here rather than upstream. If you are on macOS, check out [Tinycast](https://github.com/abue-ammar/tinycast)!

## License

Spotright is licensed under the [AGPL-3.0 license](LICENSE). The redistributed Everything SDK DLLs in `third_party/Everything-SDK` are © David Carpenter under the MIT license (see [NOTICE.md](NOTICE.md)).
