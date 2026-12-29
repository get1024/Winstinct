<h1 align="center">
  <a href="https://github.com/get1024/Winstinct"><img src="docs/images/icon.png" alt="Winstinct app icon" width="112" height="112"></a><br>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/winstinct-wordmark-dark.svg">
    <source media="(prefers-color-scheme: light)" srcset="docs/images/winstinct-wordmark-light.svg">
    <img src="docs/images/winstinct-wordmark-light.svg" alt="Winstinct — Win + instinct" width="340">
  </picture>
</h1>

<p align="center">
  <strong>It doesn't feel like a launcher. It feels like Winstinct.</strong><br>
  Press <kbd>Alt</kbd>+<kbd>Space</kbd> to launch apps, preview files, search your clipboard and arrange windows.
</p>

<p align="center">
  <a href="#features"><strong>Features</strong></a> ·
  <a href="#install"><strong>Install</strong></a> ·
  <a href="#usage"><strong>Usage</strong></a> ·
  <a href="#shortcuts"><strong>Shortcuts</strong></a> ·
  <a href="#privacy--code-signing"><strong>Privacy</strong></a> ·
  <a href="README.zh-CN.md"><strong>简体中文</strong></a>
</p>

<p align="center">
  <a href="https://github.com/get1024/Winstinct/releases/latest"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/DOWNLOAD-LATEST.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Download&amp;valueColor=60A5FA" /><img alt="Download the latest release" src="https://shieldcn.dev/badge/DOWNLOAD-LATEST.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Download&amp;valueColor=2563EB" /></picture></a>
  <a href="https://github.com/get1024/Winstinct/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/downloads/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=A78BFA" /><img alt="Total downloads" src="https://shieldcn.dev/github/downloads/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;label=DOWNLOADS&amp;logo=lu:CloudDownload&amp;valueColor=7C3AED" /></picture></a>
  <a href="https://github.com/get1024/Winstinct/actions/workflows/ci.yml"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/ci/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;workflow=ci.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=4ADE80" /><img alt="CI build status" src="https://shieldcn.dev/github/ci/get1024/Winstinct.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;workflow=ci.yml&amp;label=BUILD&amp;logo=lu:Hammer&amp;valueColor=16A34A" /></picture></a>
  <br>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/WINDOWS-10%20%2F%2011.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Monitor&amp;valueColor=38BDF8" /><img alt="Windows 10 and 11" src="https://shieldcn.dev/badge/WINDOWS-10%20%2F%2011.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Monitor&amp;valueColor=0284C7" /></picture>
  <picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/ELECTRON-ZERO.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Zap&amp;valueColor=60A5FA" /><img alt="Zero Electron" src="https://shieldcn.dev/badge/ELECTRON-ZERO.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Zap&amp;valueColor=2563EB" /></picture>
  <a href="LICENSE"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=dark&amp;logo=lu:Scale" /><img alt="License: AGPL-3.0" src="https://shieldcn.dev/badge/LICENSE-AGPL--3.0.svg?variant=ghost&amp;font=geist-mono&amp;mode=light&amp;logo=lu:Scale" /></picture></a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshot.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/screenshot-light.png">
    <img src="docs/screenshot.png" width="768" alt="Winstinct Liquid Glass launcher on Windows">
  </picture>
</p>

---

## Features

### Liquid Glass on Windows

Press <kbd>Alt</kbd>+<kbd>Space</kbd> to open the palette over your work. The background follows changes on the desktop. Press <kbd>Ctrl</kbd>+<kbd>K</kbd> to see actions for the selected result.

<p align="center">
  <img src="docs/images/features/01-liquid-glass.gif" alt="Scrolling through the palette over a document and a code editor" width="760">
</p>

The [v1.2.4 fixes](https://github.com/get1024/Winstinct/commit/164f86dc02201adf65fcda9a382897f97fc742c8) smooth the palette corners, keep menu borders continuous and prevent vertical bands when the cursor blinks.

### Dark and light themes

In **Settings → Appearance**, follow Windows or choose [Dark Glass](docs/screenshot.png) or [Light Glass](docs/screenshot-light.png). Start with a compact search bar that expands as you type, or keep the full panel open.

<p align="center">
  <img src="docs/images/features/08-dark-to-light.gif" alt="Automatic Dark and Light Liquid Glass adaptation" width="760">
</p>

### Apps, settings and Pinyin search

Type `wx` to find 微信 (WeChat) by its Pinyin initials. Search desktop apps, Store apps and Windows Settings with fuzzy matching, or assign your own aliases and hotkeys.

<p align="center">
  <img src="docs/images/features/02-instant-search.gif" alt="Instant app and Pinyin search" width="760">
</p>

### Calculator, currency, units and colors

Try `100 USD to CNY` for a conversion using cached rates, `180 cm in ft` for units or `#4DA3FF` for a color swatch. Press <kbd>Enter</kbd> to copy the result.

<p align="center">
  <img src="docs/images/features/03-inline-calculator.gif" alt="Inline calculator, currency, and color converter" width="760">
</p>

### File search and preview

Press <kbd>Tab</kbd> to carry your query into **Search Files**. Filter by type with <kbd>Ctrl</kbd>+<kbd>P</kbd> and move through the results to preview source code, text or thumbnails on the right.

<p align="center">
  <img src="docs/images/features/04-file-search.gif" alt="Instant file search and split-pane preview" width="760">
</p>

### Clipboard history and image OCR

Find a copied link, command or color, pin it, or paste several items in sequence. In **Settings → Clipboard History**, exclude sensitive apps or turn on Windows OCR to search for text in copied images.

<p align="center">
  <img src="docs/images/features/05-clipboard-ocr.gif" alt="Previewing copied text, a command and a color in the clipboard history" width="760">
</p>

### Window management

Snap an editor to the left and stack a browser and terminal on the right. Save multi-monitor layouts, group windows into **Rooms** or jump between them with **Window Switcher**.

<p align="center">
  <img src="docs/images/features/06-window-management.gif" alt="Desktop window snapping and management" width="760">
</p>

### Live widgets

Check CPU and memory usage or compare world clocks without leaving the palette. Add weather, playback information and upcoming meetings to the same view.

<p align="center">
  <img src="docs/images/features/07-widgets-ai.gif" alt="Live Liquid Glass dashboard widgets" width="760">
</p>

### AI Chat and Quick Actions

Use a local Ollama model or connect OpenAI, Anthropic, Gemini or OpenRouter with your own key. Select text and run **Quick Actions** to review each edit before replacing the original. The glass windows resize independently, and shortcut hints wrap in narrow windows.

<p align="center">
  <img src="docs/images/features/ai-suite-en.png" alt="Liquid Glass AI Chat and Quick Actions inline word diff" width="760">
</p>

### Also Built In

| | | |
| :--- | :--- | :--- |
| **Snippets & Text Expansion** | **Quicklinks & Web Search** | **650+ Emoji & Symbols Grid** |
| **Floating Markdown Notes** | **Offline Bilingual Dictionary** | **32 Native System Controls** |
| **Active App Menu Search** | **Calendar & One-Click Join** | **Mirrored Camera Preview** |
| **Local Voice Dictation** | **Custom Commands & Extensions** | **Optional Encrypted Sync** |

> [!NOTE]
> Instant file search uses [voidtools Everything](https://www.voidtools.com/) (1.4 or later). If Everything isn't running yet, Winstinct offers a one-click launch or download button right inside **Search Files**.

---

## Install

Requires **Windows 10 (1903+)** or **Windows 11** (`x64` or `ARM64`). Everything is self-contained — **no separate runtime installation needed**.

1. **Windows Installer (Recommended)** — Download `Winstinct-*-win-x64-Setup.exe` (or `win-arm64-Setup.exe`) from [**GitHub Releases**](https://github.com/get1024/Winstinct/releases) and run it. Installs cleanly for your user account without admin rights (or system-wide if you prefer).
2. **Portable Zip** — Download the `.zip` archive from [**GitHub Releases**](https://github.com/get1024/Winstinct/releases), unzip anywhere, and run `Winstinct.exe`.

---

## Usage

1. Press <kbd>Alt</kbd>+<kbd>Space</kbd> to summon Winstinct on your active screen.
2. Start typing any app name, calculation, Windows setting, or built-in command — press <kbd>Enter</kbd> to run it.
3. Press <kbd>Tab</kbd> to jump straight into **Search Files**, <kbd>Ctrl</kbd>+<kbd>K</kbd> to see extra actions for any item, or run **Winstinct Settings** to customize hotkeys, themes, widgets, and features.

---

## Shortcuts

| Keys | Action |
| --- | --- |
| <kbd>Alt</kbd>+<kbd>Space</kbd> | Show or hide Winstinct (customizable) |
| <kbd>↑</kbd> <kbd>↓</kbd> | Move selection (press <kbd>↓</kbd> in compact bar to expand) |
| <kbd>Enter</kbd> | Run primary action |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | Open Actions menu for the selected item |
| <kbd>Tab</kbd> | Switch between root search and **Search Files** |
| <kbd>Ctrl</kbd>+<kbd>1</kbd>…<kbd>9</kbd> | Launch a numbered favorite when the main search box is empty |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | Add or remove from Favorites |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Reveal file or app location in Explorer |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | Run as administrator |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> | Copy path or file |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | Filter by file type (in **Search Files**) |
| <kbd>Esc</kbd> | Clear the query, go back, collapse or hide the panel |
| <kbd>Ctrl</kbd>+<kbd>Esc</kbd> | Return to the main search |

---

## Privacy & Code Signing

### Privacy Policy

Winstinct stores settings, favorites, clipboard history, notes, snippets and chat history locally, with **zero telemetry**. Windows protects API keys and sync credentials per user. Update checks, exchange rates and weather can make network requests with the default settings. Calendar feeds, remote AI providers and encrypted sync use the services you configure.

### Code Signing Policy

**The v1.2.3 and [v1.2.4](https://github.com/get1024/Winstinct/releases/tag/v1.2.4) installers are unsigned.** Winstinct has applied to the [SignPath Foundation](https://signpath.org/) for free code signing. The automated [release workflow](.github/workflows/release.yml) requires [SignPath](https://signpath.io/) signatures and verifies the publisher before publishing.

- GitHub Actions builds `Winstinct.exe`, `Winstinct.dll`, `Winstinct.Core.dll` and the x64 and ARM64 installers from tagged commits. The Everything SDK and .NET runtime retain their vendor signatures.
- [@get1024](https://github.com/get1024) handles commits, code review and signing approvals.
- To **verify a signed download**, right-click the installer or `Winstinct.exe`, open **Properties → Digital Signatures** and check for [SignPath Foundation](https://signpath.org/).

---

## For Developers

Curious how Winstinct is structured under the hood or want to build from source? See [docs/architecture.md](docs/architecture.md).

## Acknowledgments

Winstinct began as a Windows tribute to [Tinycast](https://github.com/abue-ammar/tinycast) by [@abue-ammar](https://github.com/abue-ammar). Huge thanks to Abue Ammar for the crisp, local-first philosophy that sparked this project. Winstinct is an independent community project — if you're on macOS, check out **Tinycast**!

## License

Licensed under [AGPL-3.0](LICENSE). The redistributed Everything SDK DLLs are © David Carpenter under the MIT license (see [NOTICE.md](NOTICE.md)).
