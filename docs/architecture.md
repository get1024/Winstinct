# Architecture

An overview of Spotright's layered structure, search and ranking pipeline, Windows integration, and
palette presentation.

## Layers

Spotright separates pure logic, platform effects, application state, feature modules, and Avalonia 12 + SkiaSharp SkSL views across explicit project and namespace boundaries:

| Layer | Location | Responsibility |
| --- | --- | --- |
| Pure | `src/Spotright.Core` (`net10.0`, UI-free) | `Search` (`SearchNormalization`, `ScriptRomanization`, `LauncherMatch`, `EntryNaming`), `Launcher`, `Files`, `Imaging` (`IconPixels`), `Calculator`, `Clipboard`, `Snippets`, `Quicklinks`, `Emoji`, `Settings`, `WindowManagement`, `SystemActions`, `MenuSearch`, `Notes`, `Dictionary`, `CustomCommands`, `Uninstall`, `Automations`, `Backup`, `DeepLinks`, `Updates`, `AI`, `MCP`, `QuickActions`, `Calendar`, `Camera`, `Widgets`, `Dictation`, `Extensions`, `CloudSync`, `Support` |
| Effect | `src/Spotright/Services`, `src/Spotright/Native` | `AppCatalog`, `AppLauncher`, `IconCache`, `EverythingClient`, `FileSearchService`, `HotKeyService`, `TrayIcon`, `FileEffects`, `SettingsStore`, `SecretVault` (Windows DPAPI), `TextPreview`, Named-Pipe single-instance & `spotright://` IPC |
| Features | `src/Spotright/Features/*` | 24-tab native `Settings`, `Clipboard` (Win32 + WinRT OCR + Sequential Paste), `TextInjection` & `Snippets` (`SendInput` + `WH_KEYBOARD_LL`), `Quicklinks`, `Emoji`, `Calculator`, `HotKeys` (`MultiHotKeyService` + `HyperKeyService`), `WindowManagement` (39 cmds + Layouts + Rooms + Switcher), `SystemActions` + `Hud` + `MenuSearch`, `Notes`, `Dictionary`, `CustomCommands` (Win32 Job Object) + `Uninstall` + `Automations`, `Backup` + `DeepLinks` + `Updates` + `Onboarding`, `AI` + `MCP` + `QuickActions` (inline Myers diff), `Calendar` + `Camera` (WinRT `MediaCapture`) + `Widgets` (12-col live sparklines), `Dictation` (WaveIn + 21-band HUD) + `Extensions` (NDJSON JSON-RPC host), `CloudSync` (E2EE Folder/WebDAV) + `Support` |
| State | `src/Spotright/Launcher`, `AppCore` | `AppIndex`, `AppEntry`, `CommandCatalog`, favorites, customization, and all 33 domain stores |
| View | `src/Spotright/Palette`, `src/Spotright/UI` | `PaletteWindow`, screens, row views, `PaletteTheme`, `EdgeDissolve`, `LiquidGlass` (`LiquidGlassShaders`, `BehindWindowCapture`, `LiquidGlassPanel`, `LiquidGlassSurface`) |

`Spotright.Core` receives all environment facts as parameters: the ranking store accepts its clock
and storage path, and file scoring accepts a `FileSearchEnvironment` (user home, system roots, and
program roots). `tests/Spotright.Core.Tests` exercises the pure search, ranking, and file-scoring
rules directly without launching a UI host.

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

## Palette & Liquid Glass UI

`PaletteWindow` is a borderless, transparent, always-on-top Avalonia 12 window hidden from the taskbar and Alt+Tab, with OS DWM corner rounding disabled (`DWMWCP_DONOTROUND`) so Skia owns the exact 26px G² continuous superellipse silhouette and multi-layered outer drop shadow inside a 28 DIP shadow gutter. The anchor (cursor monitor, horizontally centered, raised 8% above vertical center) is resolved once per summon, and compact↔expanded transitions only adjust window height so the top edge never drifts (`top_edge_drift = 0`).

Key visual and interaction elements:

- **SkSL Optical Liquid Glass backdrop**: `BehindWindowCapture` captures the live desktop region behind the panel just before showing (`~1–2ms` GDI `BitBlt`, zero yellow border), generating blurred and sharp mip snapshots fed into `LiquidGlassShaders.Backdrop` (`SKRuntimeEffect`) for genuine Snell's Law rim refraction, subtle RGB chromatic dispersion, and directional Fresnel rim highlights.
- **Live glass-over-glass capsules**: `LiquidGlassSurface` wraps the circular app menu button, action capsule, notification pill, and popup menus, taking a zero-copy GPU sub-rect snapshot of the live framebuffer directly underneath each control and running `LiquidGlassShaders.Lens` so scrolling rows and icons physically refract beneath them.
- **Crisp icon pipeline**: `Spotright.Core.Imaging.IconPixels` normalizes Windows Shell's straight-alpha BGRA icons to premultiplied BGRA, detects small legacy icons inside oversized frames, and resamples with a 2-pass linear-light Lanczos-3 kernel so every icon renders razor-sharp at any DPI.
- **Edge dissolve**: `EdgeDissolve` softly attenuates list rows as they approach and glide beneath the floating header and footer bars.
- **Keyboard-first routing & CJK IME Day-1 Guard**: the search box retains focus, flat selection steps across visible rows only, Win32 `WM_IME_STARTCOMPOSITION` / `WM_IME_ENDCOMPOSITION` hooks protect CJK IME candidate navigation, `Esc` follows configurable collapse/dismiss behavior, bare `Backspace` steps back without closing, and `Tab` hops between launcher and file search while carrying the query.

## Processes

Spotright runs as a single instance per user session. Launching a second instance signals the running
process over a named `EventWaitHandle` to summon the palette immediately and exits. Global hotkeys
use Win32 `RegisterHotKey` on the palette HWND, and the notification-area tray icon uses
`Shell_NotifyIcon` with a native Win32 popup menu.
