# Spotright

[![CI](https://github.com/get1024/Spotright/actions/workflows/ci.yml/badge.svg)](https://github.com/get1024/Spotright/actions/workflows/ci.yml)
[![Release](https://github.com/get1024/Spotright/actions/workflows/release.yml/badge.svg)](https://github.com/get1024/Spotright/releases)

A native Windows launcher built on WinUI 3 and the Windows App SDK with no third-party UI
dependencies, ported from [Tinycast](https://github.com/abue-ammar/tinycast) (the macOS menu-bar
launcher) while keeping its look, keyboard model and ranking.

- **Launcher**: a floating palette summoned with <kbd>Alt</kbd>+<kbd>Space</kbd>. It opens as the compact
  bar and expands as you type or press <kbd>↓</kbd>.
- **Applications**: everything the Start menu lists (desktop and Store apps), read from
  `shell:AppsFolder`. Ranked by Tinycast's fuzzy scorer, its comparator and learned frecency, with
  pinyin matching for Chinese names (`wx` finds 微信) through the ICU that ships with Windows.
- **Files**: powered by [voidtools Everything](https://www.voidtools.com/). The launcher shows the top
  five hits once a query has three characters, and **Search Files** (<kbd>Tab</kbd>) opens the full
  list with a preview pane, a type filter and file actions.

> [!NOTE]
> File search needs Everything 1.4 or later to be running. Spotright talks to it through the
> MIT-licensed Everything SDK; when Everything is missing, Search Files offers to start or download it.

## Keyboard

| Keys | Action |
| --- | --- |
| <kbd>Alt</kbd>+<kbd>Space</kbd> | Show or hide the palette (configurable) |
| <kbd>↑</kbd> <kbd>↓</kbd> | Move the selection; <kbd>↓</kbd> on the compact bar expands it |
| <kbd>Enter</kbd> | Run the primary action |
| <kbd>Ctrl</kbd>+<kbd>K</kbd> | Open the Actions menu for the selected row |
| <kbd>Ctrl</kbd>+<kbd>Enter</kbd> | Open file location / Show in Explorer |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>Enter</kbd> | Run as administrator |
| <kbd>Alt</kbd>+<kbd>Enter</kbd> | File properties |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>C</kbd> | Copy path (apps) / copy file (files) |
| <kbd>Ctrl</kbd>+<kbd>Shift</kbd>+<kbd>F</kbd> | Add to or remove from Favorites |
| <kbd>Ctrl</kbd>+<kbd>1</kbd>…<kbd>9</kbd> | Open a favorite |
| <kbd>Ctrl</kbd>+<kbd>P</kbd> | File type filter (Search Files) |
| <kbd>Ctrl</kbd>+<kbd>Delete</kbd> | Move a file to the Recycle Bin |
| <kbd>Tab</kbd> | Hop between root search and Search Files, carrying the query |
| <kbd>Esc</kbd> | Clear the query, go back, collapse, then hide |

## Settings

Settings live in `%LOCALAPPDATA%\Spotright\settings.json` (Debug builds use `Spotright Dev`) and are
re-read whenever the palette is summoned. Open the file from the app menu, the tray icon or the
**Spotright Settings** command.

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

Learned ranking (`launcher-ranking.json`) and favorites (`favorites.json`) stay on this machine in
the same folder.

## Download

Download the latest self-contained portable release (`win-x64` or `win-arm64`) from
[GitHub Releases](https://github.com/get1024/Spotright/releases), extract it, and run
`Spotright.exe`. No separate .NET or Windows App Runtime installation is required.

## Building

Requires Windows 10 1903 or later (Windows 11 for rounded corners) and the .NET 10 SDK. Visual
Studio is not needed.

```powershell
dotnet test --project tests/Spotright.Core.Tests
dotnet build src/Spotright/Spotright.csproj -p:Platform=x64
.\src\Spotright\bin\x64\Debug\net10.0-windows10.0.22621.0\Spotright.exe
```

A self-contained release folder:

```powershell
dotnet publish src/Spotright/Spotright.csproj -c Release -r win-x64 -p:Platform=x64 -o publish
```

See [docs/architecture.md](docs/architecture.md) for how Spotright maps onto Tinycast's design.

## License

Spotright is a derivative of Tinycast and is licensed under the GNU Affero General
Public License v3 (see [LICENSE](LICENSE)). The Everything SDK DLLs in `third_party/Everything-SDK`
are © David Carpenter under the MIT license (see [NOTICE.md](NOTICE.md)).
