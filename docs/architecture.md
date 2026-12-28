# Architecture

How Spotright maps onto [Tinycast](https://github.com/abue-ammar/tinycast)'s design.
The macOS app's docs remain the reference for *why* a rule exists; this page records *where* each
rule lives here and what changed for Windows.

## Layers

The same four layers as Tinycast, held apart by project boundaries rather than a lint rule:

| Layer | Here | Holds |
| --- | --- | --- |
| Pure | `src/Spotright.Core` (`net10.0`, no WinUI) | `SearchNormalization`, `ScriptRomanization`, `SearchText`, `LauncherMatch`, `EntryNaming`, `LauncherOrder`, `LauncherRankingStore`, `LauncherSuggestions`, `FileSearchQuery`, `WebAddress` |
| Effect | `src/Spotright/Services`, `src/Spotright/Native` | `AppCatalog`, `AppLauncher`, `IconCache`, `EverythingClient`, `FileSearchService`, `HotKeyService`, `TrayIcon`, `FileEffects`, `SettingsStore` |
| State | `src/Spotright/Launcher`, `AppCore` | `AppIndex`, `AppEntry`, `CommandCatalog`, favorites and ranking stores |
| View | `src/Spotright/Palette`, `src/Spotright/UI` | `PaletteWindow`, the screens, row views, `Theme`, `EdgeDissolve`, `BlurBackdrop` |

`Spotright.Core` takes every environment fact as a parameter: the ranking store takes its clock and
file path, file scoring takes a `FileSearchEnvironment` (home, system and program roots).
`tests/Spotright.Core.Tests` ports Tinycast's `FuzzTests` and `RankingTests`, so both platforms
pin the same scores and orderings.

## Ranking

Ported rule for rule from `LauncherMatch.swift`, `LauncherOrder.swift` and
`LauncherRankingStore.swift`: the alignment scorer (4/3/2/1/−1 points), the three sensitivities, the
fourteen-step comparator, frecency with a ten-day half-life and the 17-day search-term window.

Non-Latin names are matched through their Latin reading. Tinycast uses Foundation's ICU transforms;
Windows 10 1903+ ships ICU as `icu.dll`, so `ScriptRomanization` calls the same `Han-Latin` and
`Any-Latin` transliterators. Cyrillic keeps Tinycast's BGN table.

## Applications

Tinycast walks its search scopes for `.app` bundles. Windows has no bundle, so `AppCatalog`
enumerates `shell:AppsFolder`: the list the Start menu draws, covering desktop shortcuts and
packaged (Store/MSIX) apps alike. Each item gives:

- its display name (Explorer's localized name, which is the row label, as Finder's is on macOS);
- its parsing name (an AUMID or known-folder path), launched as `shell:AppsFolder\<name>` through
  `ShellExecuteEx`, so both kinds launch the way Start launches them;
- `System.Link.TargetParsingPath`, the executable a shortcut points at, which enables Run as
  Administrator, Open File Location and Copy Path. The executable's file name is indexed as a
  keyword, so `wechat` finds 微信 and `code` finds Visual Studio Code.

Start menu folders also hold uninstallers, readmes and web links; `AppCatalog.IsNoise` drops those by
target type and name.

## Files

Tinycast crawls with its own helper and keeps the index current from FSEvents. On Windows,
[Everything](https://www.voidtools.com/) already maintains an NTFS index from the USN journal, so
`EverythingClient` queries it over IPC through the Everything SDK DLL. The SDK holds global state,
so calls are serialized on one worker.

`FileSearchService` keeps Tinycast's session rules: one search at a time, a superseded query never
publishes, and the launcher borrows the same session as Search Files. Everything returns hits in name
order, so each query is sent twice (all hits, then `startwith:` hits) and the merged set is ranked by
Tinycast's file score: exact name +4000, prefix +2000, word boundary +1000, terms in order +1500,
word end +500, prior × 1500, −4 per name byte. Priors are 2 for home and data drives, 1 for hidden
paths and Program Files, 0 for Windows, ProgramData and AppData.

An empty query lists **Recent**: the newest files under the user profile, skipping AppData, dot
folders and shell metadata (`desktop.ini`, `thumbs.db`, `ntuser.dat`). Multi-term queries also
match through parent folders after pure filename hits, and typed local paths (`~`, `~\…`, `C:\…`)
resolve directly on disk. Plain-text and source files render an opening monospaced preview in the
stage above the Information block; other files render shell thumbnails or large icons.

## The palette

`PaletteWindow` is a WinUI 3 window with no title bar, always on top and hidden from Alt+Tab. As on
macOS, the window alone owns its frame: the anchor (cursor's display, centred, raised 8%) is resolved
once per summon, and the compact↔expanded swap changes only the height. The XAML root keeps the
expanded height and is clipped by the window, so nothing re-lays out on the swap.

| Tinycast | Spotright (Windows) |
| --- | --- |
| behind-window blur under a 40% black scrim | `DesktopAcrylicController` with a low tint, under `Theme.PanelScrim` |
| Liquid Glass floating controls | in-app `AcrylicBrush` on the menu circle, action capsule and menus |
| `.continuous` 26 pt panel corners | DWM rounded corners (Windows 11) |
| `edgeDissolve()` gradient mask | `EdgeDissolve`: per-row opacity from the same bands and floors |
| `NSPanel` child-window menus | an in-window glass panel with its own search field |
| ⌘ chords | Ctrl chords; Alt+Enter for Properties, as Explorer does |
| Tab → Quick AI | Tab → Search Files (no AI here), carrying the query |

Keyboard routing follows Tinycast's rules: the keyboard belongs to the search field, the flat
selection walks visible rows only, Escape clears before it leaves, a bare Backspace steps back but
never closes, and IME composition keeps the arrows, Enter and Escape.

## Processes

One process. A second launch signals the first (named event) to show the palette and exits. The
global hotkey is `RegisterHotKey` on the palette's window, and the notification-area icon is
`Shell_NotifyIcon` with a native popup menu.

## Not yet ported

Everything else in Tinycast's feature list (clipboard history, snippets, quicklinks, calculator,
window management, AI, notes, settings UI…). `AppSettings` is the place new preferences go; the
pure ranking already supports aliases and boosted terms.
