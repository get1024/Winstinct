# Architecture

An overview of Winstinct's layered structure, search and ranking pipeline, Windows integration, and
palette presentation.

## Boundaries

The desktop project depends on `Winstinct.Core`. Keep search, scoring, data formats, migration rules
and geometry in Core. Its stores can access the filesystem. Pass in paths, clocks and search
environment where the result depends on them. The Core architecture tests reject desktop UI
dependencies and native imports other than the existing ICU transliterator.

| Owner | Responsibility |
| --- | --- |
| `Winstinct.Core/Launcher`, `Search`, `Files` | Match and rank candidates. Use `LauncherOrder.SearchCatalog` for catalog searches that follow the common scoring and ordering rules. |
| `Winstinct.Core/Persistence`, `FileSystemSafety` | Read optional state with `JsonFile.ReadOrDefault`. Use strict reads before merging existing data. Write replaceable files atomically. |
| `Winstinct/Native`, `Services` | Own Windows handles, IPC, caches, shell icons and secret storage. Keep native lifetime and cancellation here. |
| `AppCore`, `Launcher`, `Features/FeatureCommands` | Compose services, parse command names and dispatch features. Keep activation, authorization and history in the caller. |
| `Features`, `Palette` | Screens use `IPaletteHost` for navigation. Share editor layout and key handling through `PaletteEditorForm`. Editors own fields, validation and saving. |
| `UI/LiquidGlass` | Bind Avalonia controls to immutable rendering inputs. Keep Skia objects scoped to a draw or a retained snapshot. |

### Change rules

- Add a command by its canonical `CommandId` name. Keep shortcut and URI aliases in `CommandNames`,
  scoped to their respective input channels. Test both valid and invalid external names.
- In migrations, distinguish missing data from unreadable data. Preserve failed inputs and targets
  for retry. Never initialize a writable store just to inspect its contents.
- Cancel obsolete work and verify ownership before publishing results. `FilePreviewSelection`
  treats a return to the original file as a new request after an intervening selection.
- Keep test state isolated. Cover domain rules in `Winstinct.Core.Tests` and adapter lifetimes,
  routing and rendering in `Winstinct.Desktop.Tests`. A bug fix should include a reproducing test.

## Settings

`SettingsCatalog` owns sidebar labels and search terms. Register each tab ID once in
`SettingsPaneBuilder`. A desktop test compares the registered IDs with the catalog. Only
the active tab constructs controls. Its factory lives with its feature group in
`Features/Settings`.

`SettingsWindow` owns navigation, persistence callbacks and theme changes. Factories receive
those callbacks through `SettingsPaneContext`. Use `SettingsCommandControls` for shared
command tables, key recording and conflict checks, and `SettingsUiKit` for reusable visuals.
Keep the appearance preview in `SettingsGlassPreview` so rendering a sample cannot save a setting.

## Ranking

Launcher search combines a dynamic-programming alignment scorer (4/3/2/1/−1 points per matched unit),
three configurable sensitivity thresholds (`low`, `medium`, `high`), a fourteen-step deterministic
comparator, exponentially decaying frecency (10-day half-life), and a 17-day past-search-term memory
window.

Non-Latin application names are matched through their Latin readings. Windows 10 1903+ ships system
ICU as `icu.dll`, so `ScriptRomanization` invokes the `Han-Latin` and `Any-Latin` transliterators
for CJK and other scripts (`wx` matches `微信`), alongside a phonetic BGN table for Cyrillic.

## Applications

`AppCatalog` enumerates `shell:AppsFolder` on a dedicated STA thread—the same unified catalog the
Windows Start menu presents, covering both classic desktop shortcuts and packaged (Store/MSIX) apps.
Each item provides:

- its localized Explorer display name as the primary row title;
- its parsing name (AUMID or known-folder path), launched via `shell:AppsFolder\<name>` through
  `ShellExecuteEx`, so both desktop and packaged apps launch reliably;
- `System.Link.TargetParsingPath`, the underlying executable path for shortcuts, powering **Run as
  Administrator**, **Open File Location**, and **Copy Path**, while indexing the executable stem as
  an alternate title (`wechat` finds `微信`, `code` finds `Visual Studio Code`).

Start menu folders also contain uninstallers, documentation links, and internet shortcuts;
`AppCatalog.IsNoise` filters those out by target type and name.

## Files

File search integrates with [voidtools Everything](https://www.voidtools.com/), which maintains an
instant NTFS index from the USN journal. `EverythingClient` queries it over IPC via the Everything
SDK DLL, serializing calls on a single gate because the SDK retains process-wide state.

`FileSearchService` enforces single-flight session rules: only one search runs at a time, a
superseded query never publishes stale results, and root launcher search shares the same session as
the dedicated **Search Files** view. Because Everything sorts by name, each query issues both a broad
clean search and a `startwith:` prefix search, merging and scoring candidates with a deterministic
ranker: exact name (+4000), prefix (+2000), word boundary (+1000), ordered multi-term (+1500), word
end (+500), path prior × 1500, minus 4 per UTF-8 name byte. Path priors assign 2 to user home and
data drives, 1 to dot-folders and Program Files, and 0 to Windows, ProgramData, AppData, and cache
directories.

An empty Search Files query lists **Recent** files under the user profile (skipping AppData,
dot-folders, and shell metadata like `desktop.ini`, `thumbs.db`, and `ntuser.dat`). Multi-term
queries also match through parent directory names after filename matches, and typed local paths
(`~`, `~\…`, `C:\…`) resolve directly on disk. Plain-text and source files display an opening
monospaced preview above the Information metadata block; other files render shell thumbnails or
high-DPI icons.

## Palette and glass

`PaletteWindow` anchors to a monitor once per summon. Changing between compact and expanded
layouts preserves the top edge. The search box retains focus while keyboard navigation moves
through visible rows. IME composition takes precedence over launcher shortcuts.

`LiveGlassBackdrop` requests DWM acrylic with transparent fallback. Windows composites the
changing desktop behind the panel. `GlassOutline` supplies the window region. Studio captures
and deterministic optical fixtures can supply a separate `BehindWindowCapture`.

`LiquidGlassSurface` resolves the theme and geometry into a `GlassLens`. The footer uses only
a tint and highlight overlay, so repainting part of a button preserves transmission. Popovers
sample the underlying app content within a padded region and replace the sampled layer once.
See the [glass implementation and desktop checks](../src/Winstinct/UI/LiquidGlass/README.md)
for the composition model and interactive regression suites.

## Processes

Winstinct runs as a single instance per user session. Launching a second instance signals the running
process over a named `EventWaitHandle` to summon the palette immediately and exits. Global hotkeys
use Win32 `RegisterHotKey` on the palette HWND, and the notification-area tray icon uses
`Shell_NotifyIcon` with a native Win32 popup menu.

## Local checks

Use the .NET 10 SDK on Windows. `Directory.Build.props` enables nullable analysis and treats
compiler warnings as errors across the solution. The desktop test project uses Debug to include
the same optical fixtures as the interactive checks. CI and release workflows run both suites.

```powershell
dotnet test --project tests/Winstinct.Core.Tests -c Release
dotnet test --project tests/Winstinct.Desktop.Tests -c Debug -p:Platform=x64
dotnet build Winstinct.slnx -c Release -p:Platform=x64
dotnet build Winstinct.slnx -c Release -p:Platform=ARM64
dotnet format analyzers Winstinct.slnx --no-restore --verify-no-changes --severity warn
```
