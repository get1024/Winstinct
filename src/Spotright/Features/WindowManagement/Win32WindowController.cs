using System.Diagnostics;
using System.Runtime.InteropServices;
using Spotright.Core.Search;
using Spotright.Core.WindowManagement;
using Spotright.Palette;

namespace Spotright.Features.WindowManagement;

/// <summary>
/// Pure Win32 window inspection and placement controller backing Spotright's 39 Window Management
/// commands, Window Switcher, multi-window Layouts, and Workspace Rooms.
/// All P/Invoke declarations are isolated inside this class.
/// </summary>
public static class Win32WindowController
{
    private const int MaxCapturedLayoutSlots = 12;
    private static readonly nuint SpotrightExtraInfo = 0x53505254; // "SPRT"

    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow",
        "Windows.UI.Core.CoreWindow",
        "Button",
    };

    private sealed record FullscreenBackup(
        nint Style,
        nint ExStyle,
        WindowRect OuterBounds,
        bool WasMaximized);

    private static readonly object FullscreenGate = new();
    private static readonly Dictionary<long, FullscreenBackup> FullscreenBackups = [];

    // ==================== Monitor Enumeration ====================

    /// <summary>
    /// Enumerates all active physical monitors via <c>EnumDisplayMonitors</c>, <c>GetMonitorInfo</c>,
    /// and <c>GetDpiForMonitor</c>, ordered left-to-right then top-to-bottom.
    /// </summary>
    public static IReadOnlyList<MonitorWorkArea> EnumerateMonitors()
    {
        var monitors = new List<MonitorWorkArea>();
        var index = 0;

        MonitorEnumProc callback = (hMonitor, hdcMonitor, lprcMonitor, dwData) =>
        {
            index++;
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfoW(hMonitor, ref info))
            {
                return true;
            }

            var scale = 1.0;
            try
            {
                if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
                {
                    scale = dpiX / 96.0;
                }
            }
            catch
            {
                scale = 1.0;
            }

            var rawDevice = (info.szDevice ?? string.Empty).Trim('\0', ' ');
            var displayId = string.IsNullOrWhiteSpace(rawDevice) ? $"DISPLAY-{index}" : rawDevice;
            var friendlyName = FormatDisplayName(displayId, index);
            var isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;

            monitors.Add(new MonitorWorkArea(
                DisplayId: displayId,
                Name: friendlyName,
                WorkArea: ToWindowRect(info.rcWork),
                MonitorBounds: ToWindowRect(info.rcMonitor),
                IsPrimary: isPrimary,
                ScaleFactor: scale));

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        return MonitorWorkArea.OrderDisplays(monitors);
    }

    // ==================== Window Enumeration ====================

    /// <summary>
    /// Enumerates top-level OS windows in native MRU Z-order with DWM cloak state, styles, bounds,
    /// and resolved process/executable metadata.
    /// </summary>
    public static IReadOnlyList<WindowInfo> EnumerateWindows(bool excludeSpotright = true)
    {
        var currentPid = (uint)Environment.ProcessId;
        var results = new List<WindowInfo>();
        var processCache = new Dictionary<uint, (string ProcessName, string? ExecutablePath)>();
        var zOrder = 0;

        EnumWindowsProc callback = (hwnd, lParam) =>
        {
            if (hwnd == IntPtr.Zero) return true;

            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (excludeSpotright && pid == currentPid)
            {
                return true;
            }

            var isVisible = IsWindowVisible(hwnd);
            if (!isVisible)
            {
                return true;
            }

            var title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title))
            {
                return true;
            }

            var isMinimized = IsIconic(hwnd);
            var isCloaked = IsWindowCloaked(hwnd);
            var exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE);
            var isToolWindow = ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                || (exStyle & WS_EX_NOACTIVATE) != 0
                || IsShellSurface(hwnd);

            var resolvedPid = pid;
            var (processName, executablePath) = ResolveProcessInfo(pid, processCache);

            // Unwrap UWP ApplicationFrameHost windows to their hosted CoreWindow process for accurate names & icons.
            if (string.Equals(processName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                var childPid = FindHostedUwpProcessId(hwnd, pid);
                if (childPid != 0 && childPid != pid)
                {
                    resolvedPid = childPid;
                    (processName, executablePath) = ResolveProcessInfo(childPid, processCache);
                }
            }

            var bounds = isMinimized
                ? TryGetNormalPlacementBounds(hwnd)
                : TryGetVisibleBounds(hwnd, out _);

            results.Add(new WindowInfo(
                Handle: hwnd.ToInt64(),
                Title: title,
                ProcessName: processName,
                ExecutablePath: executablePath,
                ProcessId: unchecked((int)resolvedPid),
                IsMinimized: isMinimized,
                IsCloaked: isCloaked,
                IsToolWindow: isToolWindow,
                IsVisible: isVisible,
                ZOrder: zOrder++,
                Bounds: bounds));

            return true;
        };

        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        return results;
    }

    // ==================== Window Management Command Execution ====================

    /// <summary>
    /// Executes one of Spotright's 39 built-in Window Management commands against the target foreground
    /// window, applying DWM border compensation, cycling/restore memory, fullscreen toggling, or virtual
    /// desktop switching, and displays a status HUD notification.
    /// </summary>
    public static void ExecuteCommand(AppCore core, WindowCommandId command, IPaletteHost? host)
    {
        ArgumentNullException.ThrowIfNull(core);
        var info = WindowCommandCatalog.Get(command);
        var commandTitle = L.IsChinese ? info.ChineseName : info.Name;

        // Virtual desktop switches do not require a target window.
        if (command is WindowCommandId.NextDesktop or WindowCommandId.PreviousDesktop)
        {
            host?.Dismiss();
            var delta = command == WindowCommandId.NextDesktop ? 1 : -1;
            SendVirtualDesktopSwitch(delta, delayForDismiss: host is not null);
            core.ShowHud?.Invoke(info.Glyph, commandTitle, null);
            return;
        }

        var targetHwnd = ResolveTargetWindow(core, host);
        host?.Dismiss();

        if (targetHwnd == IntPtr.Zero)
        {
            core.ShowHud?.Invoke(info.Glyph, commandTitle, L.T("No active window", "未找到活动窗口"));
            return;
        }

        var monitors = EnumerateMonitors();
        if (monitors.Count == 0)
        {
            return;
        }

        // If the target window is minimized, restore it before measuring bounds so DWM frame insets are valid.
        if (IsIconic(targetHwnd))
        {
            ShowWindow(targetHwnd, SW_RESTORE);
        }

        var visibleRect = TryGetVisibleBounds(targetHwnd, out var outerRect);
        if (visibleRect.IsEmpty && !outerRect.IsEmpty)
        {
            visibleRect = outerRect;
        }

        var wm = core.Settings.WindowManagement;
        var options = new WindowPlacementOptions(
            GapPx: wm.GapPx,
            Cycling: wm.Cycling,
            WrapDisplays: wm.WrapDisplays,
            KeepAspectRatio: wm.KeepAspectRatio);

        var result = WindowPlacementEngine.Apply(
            targetHwnd.ToInt64(),
            command,
            visibleRect,
            monitors,
            core.WindowMemory,
            options);

        string? hudSubtitle = null;

        if (result.DesktopDelta != 0)
        {
            SendVirtualDesktopSwitch(result.DesktopDelta, delayForDismiss: host is not null);
        }
        else if (result.IsFullscreenToggle)
        {
            var entered = ToggleBorderlessFullscreen(targetHwnd, monitors, result.TargetDisplayId);
            hudSubtitle = entered ? L.T("Fullscreen", "全屏") : L.T("Restored", "已恢复");
        }
        else if (result.TargetRect is { } targetVisible)
        {
            // Exit borderless fullscreen first if the user tiles a fullscreened window.
            EnsureNotBorderlessFullscreen(targetHwnd);

            var currentMonitor = MonitorWorkArea.FindMonitorForWindow(visibleRect, monitors);
            var targetMonitor = FindMonitorById(monitors, result.TargetDisplayId) ?? currentMonitor;
            var crossDpi = currentMonitor is not null
                && targetMonitor is not null
                && Math.Abs(currentMonitor.ScaleFactor - targetMonitor.ScaleFactor) > 0.01;

            ApplyVisibleBounds(targetHwnd, targetVisible, crossDpi);
        }
        else if (command == WindowCommandId.Restore && !result.Restored)
        {
            hudSubtitle = L.T("No previous position", "无历史位置");
        }
        else if (command is WindowCommandId.NextDisplay or WindowCommandId.PreviousDisplay)
        {
            hudSubtitle = L.T("Single display", "仅检测到单个显示器");
        }

        core.ShowHud?.Invoke(info.Glyph, commandTitle, hudSubtitle);
    }

    // ==================== Layouts ====================

    /// <summary>
    /// Captures up to 12 currently visible non-minimized top-level windows as resolution-independent
    /// <see cref="WindowLayoutSlot"/>s and persists them via <see cref="WindowLayoutStore.SaveLayout"/>.
    /// </summary>
    public static WindowLayoutEntry CaptureLayout(AppCore core, string name)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Layout name cannot be empty.", nameof(name));
        }

        var monitors = EnumerateMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        var windows = EnumerateWindows(excludeSpotright: true)
            .Where(w => WindowSwitchOrder.IsSwitchable(w) && !w.IsMinimized && !w.Bounds.IsEmpty)
            .Take(MaxCapturedLayoutSlots)
            .ToList();

        // Count process occurrences so multi-window apps get a distinguishing title hint.
        var processCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in windows)
        {
            var key = NormalizeProcessKey(w.ProcessName, w.ExecutablePath);
            if (!string.IsNullOrEmpty(key))
            {
                processCounts[key] = processCounts.GetValueOrDefault(key) + 1;
            }
        }

        var slots = new List<WindowLayoutSlot>(windows.Count);
        foreach (var w in windows)
        {
            var monitor = MonitorWorkArea.FindMonitorForWindow(w.Bounds, monitors) ?? primary;
            if (monitor is null) continue;

            var appKey = NormalizeProcessKey(w.ProcessName, w.ExecutablePath);
            if (string.IsNullOrEmpty(appKey))
            {
                appKey = w.Title.Trim();
            }

            string? titleHint = null;
            if (processCounts.GetValueOrDefault(appKey) > 1 && !string.IsNullOrWhiteSpace(w.Title))
            {
                var trimmedTitle = w.Title.Trim();
                titleHint = trimmedTitle.Length > 48 ? trimmedTitle[..48] : trimmedTitle;
            }

            slots.Add(WindowLayoutEntry.CaptureSlot(w.Bounds, monitor, appKey, titleHint));
        }

        var entry = new WindowLayoutEntry(
            Id: string.Empty,
            Name: name.Trim(),
            Slots: slots,
            UpdatedAt: DateTimeOffset.UtcNow);

        return core.WindowLayouts.SaveLayout(entry);
    }

    /// <summary>
    /// Captures live windows into an existing layout entry (preserving its ID and name).
    /// </summary>
    public static WindowLayoutEntry UpdateLayoutWithCurrentWindows(AppCore core, WindowLayoutEntry existing)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(existing);

        var captured = CaptureLayout(core, existing.Name);
        // Replace the newly generated temporary layout with an in-place update of existing.Id.
        if (!string.Equals(captured.Id, existing.Id, StringComparison.OrdinalIgnoreCase))
        {
            core.WindowLayouts.DeleteLayout(captured.Id);
        }

        return core.WindowLayouts.SaveLayout(existing with { Slots = captured.Slots });
    }

    /// <summary>
    /// Matches open windows against <paramref name="layout"/>'s slots by process name and optional title hint,
    /// resolves each slot onto live monitors with <c>GapPx</c>, and positions every matched window.
    /// </summary>
    public static int ApplyLayout(AppCore core, WindowLayoutEntry layout)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(layout);

        var monitors = EnumerateMonitors();
        if (monitors.Count == 0 || layout.Slots.Count == 0)
        {
            return 0;
        }

        var windows = EnumerateWindows(excludeSpotright: true)
            .Where(WindowSwitchOrder.IsSwitchable)
            .OrderBy(w => w.IsMinimized ? 1 : 0)
            .ThenBy(w => w.ZOrder)
            .ToList();

        if (windows.Count == 0)
        {
            return 0;
        }

        var gapPx = core.Settings.WindowManagement.GapPx;
        var usedHandles = new HashSet<long>();
        var positioned = 0;

        foreach (var slot in layout.Slots)
        {
            var match = FindBestWindowForSlot(slot, windows, usedHandles);
            if (match is null) continue;

            usedHandles.Add(match.Handle);

            var targetRect = WindowLayoutEntry.ResolveSlot(slot, monitors, gapPx);
            if (targetRect.IsEmpty) continue;

            var hwnd = new IntPtr(match.Handle);
            if (!IsWindow(hwnd)) continue;

            var currentMonitor = MonitorWorkArea.FindMonitorForWindow(match.Bounds, monitors);
            if (!match.IsMinimized && !match.Bounds.IsEmpty)
            {
                core.WindowMemory.TrySaveRestorePoint(match.Handle, match.Bounds, currentMonitor?.DisplayId);
            }

            EnsureNotBorderlessFullscreen(hwnd);
            var targetMonitor = MonitorWorkArea.FindMonitorForWindow(targetRect, monitors);
            var crossDpi = currentMonitor is not null
                && targetMonitor is not null
                && Math.Abs(currentMonitor.ScaleFactor - targetMonitor.ScaleFactor) > 0.01;

            ApplyVisibleBounds(hwnd, targetRect, crossDpi);
            positioned++;
        }

        return positioned;
    }

    // ==================== Workspace Rooms ====================

    /// <summary>
    /// Switches to <paramref name="room"/>: parks non-matching visible windows into <see cref="AppCore.RoomParking"/>
    /// and minimizes them, unparks and arranges matching windows via <see cref="RoomLayoutEngine.Arrange"/>,
    /// and activates the primary room window.
    /// </summary>
    public static (int ArrangedCount, int ParkedCount) SwitchToRoom(AppCore core, WindowRoomEntry room) =>
        ApplyRoomCore(core, room, parkNonMatching: true);

    /// <summary>
    /// Re-arranges windows matching <paramref name="room"/> in place without parking unrelated open windows.
    /// </summary>
    public static int TidyRoom(AppCore core, WindowRoomEntry room) =>
        ApplyRoomCore(core, room, parkNonMatching: false).ArrangedCount;

    /// <summary>
    /// Restores every window currently recorded in <see cref="AppCore.RoomParking"/> and clears the ledger.
    /// </summary>
    public static int UnparkAll(AppCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        var records = core.RoomParking.UnparkAll();
        var restored = 0;

        foreach (var record in records)
        {
            var hwnd = new IntPtr(record.Handle);
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) continue;

            if (!record.WasMinimized)
            {
                ShowWindow(hwnd, SW_RESTORE);
                if (!record.PreviousBounds.IsEmpty)
                {
                    ApplyVisibleBounds(hwnd, record.PreviousBounds, crossDpi: false);
                }
                restored++;
            }
        }

        return restored;
    }

    /// <summary>Checks whether <paramref name="window"/> matches any filter in <paramref name="appFilters"/>.</summary>
    public static bool MatchesRoomFilters(WindowInfo window, IReadOnlyList<string> appFilters)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (appFilters is null || appFilters.Count == 0) return true;

        var processKey = NormalizeProcessKey(window.ProcessName, window.ExecutablePath);
        foreach (var rawFilter in appFilters)
        {
            if (string.IsNullOrWhiteSpace(rawFilter)) continue;
            var filter = EntryNaming.StrippingExecutableExtension(rawFilter.Trim());
            if (filter.Length == 0) continue;

            if (string.Equals(processKey, filter, StringComparison.OrdinalIgnoreCase)
                || processKey.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || window.Title.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // ==================== Direct Window Actions ====================

    /// <summary>Restores (if minimized) and brings the window identified by <paramref name="handle"/> to the foreground.</summary>
    public static bool ActivateWindow(long handle)
    {
        var hwnd = new IntPtr(handle);
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;

        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        AllowSetForegroundWindow(ASFW_ANY);
        BringWindowToTop(hwnd);
        if (SetForegroundWindow(hwnd))
        {
            return true;
        }

        // Fallback via temporary AttachThreadInput when Windows foreground lock resists focus transfer.
        var fg = GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != hwnd)
        {
            var fgThread = GetWindowThreadProcessId(fg, out _);
            var targetThread = GetWindowThreadProcessId(hwnd, out _);
            var currentThread = GetCurrentThreadId();

            var attachedFg = fgThread != 0 && fgThread != currentThread && AttachThreadInput(currentThread, fgThread, true);
            var attachedTarget = targetThread != 0 && targetThread != currentThread && targetThread != fgThread
                && AttachThreadInput(currentThread, targetThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attachedTarget) AttachThreadInput(currentThread, targetThread, false);
                if (attachedFg) AttachThreadInput(currentThread, fgThread, false);
            }
        }

        return GetForegroundWindow() == hwnd;
    }

    /// <summary>Minimizes the window identified by <paramref name="handle"/>.</summary>
    public static bool MinimizeWindow(long handle)
    {
        var hwnd = new IntPtr(handle);
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        return ShowWindow(hwnd, SW_MINIMIZE);
    }

    /// <summary>Requests graceful closure of the window identified by <paramref name="handle"/> via <c>WM_CLOSE</c>.</summary>
    public static bool CloseWindow(long handle)
    {
        var hwnd = new IntPtr(handle);
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return false;
        return PostMessageW(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    // ==================== Internal Helpers ====================

    private static (int ArrangedCount, int ParkedCount) ApplyRoomCore(
        AppCore core,
        WindowRoomEntry room,
        bool parkNonMatching)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(room);

        var monitors = EnumerateMonitors();
        if (monitors.Count == 0) return (0, 0);

        var targetMonitor = FindMonitorById(monitors, room.DisplayId)
            ?? monitors.FirstOrDefault(m => m.IsPrimary)
            ?? monitors[0];

        var switchable = EnumerateWindows(excludeSpotright: true)
            .Where(WindowSwitchOrder.IsSwitchable)
            .ToList();

        var liveHandles = new HashSet<long>(switchable.Select(w => w.Handle));
        core.RoomParking.PruneDeadHandles(liveHandles);

        var hasFilters = room.AppFilters.Count > 0;
        var matching = new List<WindowInfo>();
        var toPark = new List<WindowInfo>();

        foreach (var w in switchable)
        {
            if (hasFilters)
            {
                if (MatchesRoomFilters(w, room.AppFilters))
                {
                    matching.Add(w);
                }
                else if (parkNonMatching && !w.IsMinimized)
                {
                    toPark.Add(w);
                }
            }
            else if (!w.IsMinimized)
            {
                matching.Add(w);
            }
        }

        // Order matching windows: non-minimized first, then MRU Z-order.
        matching = matching
            .OrderBy(w => w.IsMinimized ? 1 : 0)
            .ThenBy(w => w.ZOrder)
            .ToList();

        // Park non-matching visible windows into the crash-safe ledger and minimize them.
        var parkedCount = 0;
        if (toPark.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            var records = toPark.Select(w => new ParkedWindowRecord(
                Handle: w.Handle,
                ProcessId: w.ProcessId,
                ProcessName: w.ProcessName,
                Title: w.Title,
                SourceRoomId: room.Id,
                PreviousBounds: w.Bounds,
                WasMinimized: w.IsMinimized,
                ParkedAtUtc: now)).ToList();

            core.RoomParking.ParkMany(records);
            foreach (var w in toPark)
            {
                if (MinimizeWindow(w.Handle))
                {
                    parkedCount++;
                }
            }
        }

        if (matching.Count == 0)
        {
            return (0, parkedCount);
        }

        // Remove any matching windows from the parking ledger now that they are active in this room.
        core.RoomParking.UnparkMany(matching.Select(w => w.Handle));

        var arrangedCount = 0;
        var gapPx = core.Settings.WindowManagement.GapPx;

        if (room.Mode == RoomLayoutMode.AsArranged)
        {
            foreach (var w in matching)
            {
                var hwnd = new IntPtr(w.Handle);
                if (!IsWindow(hwnd)) continue;
                if (IsIconic(hwnd))
                {
                    ShowWindow(hwnd, SW_RESTORE);
                }
                arrangedCount++;
            }
        }
        else
        {
            var rects = RoomLayoutEngine.Arrange(matching.Count, targetMonitor, room.Mode, gapPx);
            var count = Math.Min(matching.Count, rects.Length);
            for (var i = 0; i < count; i++)
            {
                var w = matching[i];
                var hwnd = new IntPtr(w.Handle);
                if (!IsWindow(hwnd)) continue;

                var currentMonitor = MonitorWorkArea.FindMonitorForWindow(w.Bounds, monitors);
                if (!w.IsMinimized && !w.Bounds.IsEmpty)
                {
                    core.WindowMemory.TrySaveRestorePoint(w.Handle, w.Bounds, currentMonitor?.DisplayId);
                }

                EnsureNotBorderlessFullscreen(hwnd);
                var crossDpi = currentMonitor is not null
                    && Math.Abs(currentMonitor.ScaleFactor - targetMonitor.ScaleFactor) > 0.01;
                ApplyVisibleBounds(hwnd, rects[i], crossDpi);
                arrangedCount++;
            }
        }

        // Bring the primary room window cleanly into focus.
        ActivateWindow(matching[0].Handle);

        return (arrangedCount, parkedCount);
    }

    private static IntPtr ResolveTargetWindow(AppCore core, IPaletteHost? host)
    {
        var currentPid = (uint)Environment.ProcessId;
        var paletteHwnd = core.Palette?.WindowHandle ?? IntPtr.Zero;

        bool IsValidTarget(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || hwnd == paletteHwnd || !IsWindow(hwnd) || !IsWindowVisible(hwnd))
            {
                return false;
            }
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == currentPid) return false;
            if (IsShellSurface(hwnd)) return false;
            return true;
        }

        // When invoked via a global hotkey while the palette is hidden, target the live foreground window first.
        if (host is null)
        {
            var fg = GetForegroundWindow();
            if (IsValidTarget(fg))
            {
                return fg;
            }
        }

        var previous = core.Palette?.PreviousForegroundHwnd ?? IntPtr.Zero;
        if (IsValidTarget(previous))
        {
            return previous;
        }

        var windows = WindowSwitchOrder.FilterAndOrder(EnumerateWindows(excludeSpotright: true), null);
        if (windows.Count > 0)
        {
            return new IntPtr(windows[0].Handle);
        }

        return IntPtr.Zero;
    }

    private static void ApplyVisibleBounds(IntPtr hwnd, WindowRect targetVisible, bool crossDpi)
    {
        if (IsIconic(hwnd) || IsZoomed(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        var currentVisible = TryGetVisibleBounds(hwnd, out var currentOuter);
        var outerTarget = currentOuter.IsEmpty || currentVisible.IsEmpty
            ? targetVisible
            : DwmBorderCompensation.ToWindowBounds(targetVisible, currentOuter, currentVisible);

        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            outerTarget.Left,
            outerTarget.Top,
            Math.Max(1, outerTarget.Width),
            Math.Max(1, outerTarget.Height),
            SWP_NOZORDER | SWP_NOACTIVATE);

        // On mixed-DPI monitor hops, re-measure DWM frame borders at the destination DPI for exact alignment.
        if (crossDpi)
        {
            var afterVisible = TryGetVisibleBounds(hwnd, out var afterOuter);
            if (!afterOuter.IsEmpty && !afterVisible.IsEmpty && !afterVisible.NearlyEquals(targetVisible, 2))
            {
                var refinedOuter = DwmBorderCompensation.ToWindowBounds(targetVisible, afterOuter, afterVisible);
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    refinedOuter.Left,
                    refinedOuter.Top,
                    Math.Max(1, refinedOuter.Width),
                    Math.Max(1, refinedOuter.Height),
                    SWP_NOZORDER | SWP_NOACTIVATE);
            }
        }
    }

    private static bool ToggleBorderlessFullscreen(
        IntPtr hwnd,
        IReadOnlyList<MonitorWorkArea> monitors,
        string? targetDisplayId)
    {
        var key = hwnd.ToInt64();
        FullscreenBackup? existing = null;
        lock (FullscreenGate)
        {
            if (FullscreenBackups.Remove(key, out var backup))
            {
                existing = backup;
            }
        }

        if (existing is not null)
        {
            SetWindowLongPtrCompat(hwnd, GWL_STYLE, existing.Style);
            SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, existing.ExStyle);
            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                existing.OuterBounds.Left,
                existing.OuterBounds.Top,
                Math.Max(1, existing.OuterBounds.Width),
                Math.Max(1, existing.OuterBounds.Height),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            if (existing.WasMaximized)
            {
                ShowWindow(hwnd, SW_MAXIMIZE);
            }
            return false;
        }

        var style = GetWindowLongPtrCompat(hwnd, GWL_STYLE);
        var exStyle = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE);
        var wasMaximized = IsZoomed(hwnd);
        var outerBounds = wasMaximized ? TryGetNormalPlacementBounds(hwnd) : GetOuterRect(hwnd);
        if (outerBounds.IsEmpty)
        {
            outerBounds = GetOuterRect(hwnd);
        }

        var monitor = FindMonitorById(monitors, targetDisplayId)
            ?? MonitorWorkArea.FindMonitorForWindow(outerBounds, monitors)
            ?? monitors.FirstOrDefault(m => m.IsPrimary)
            ?? monitors[0];

        lock (FullscreenGate)
        {
            FullscreenBackups[key] = new FullscreenBackup(style, exStyle, outerBounds, wasMaximized);
        }

        if (wasMaximized || IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        const long stripStyle = WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
        const long stripExStyle = WS_EX_DLGMODALFRAME | WS_EX_CLIENTEDGE | WS_EX_STATICEDGE;

        SetWindowLongPtrCompat(hwnd, GWL_STYLE, (nint)((long)style & ~stripStyle));
        SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, (nint)((long)exStyle & ~stripExStyle));

        var mb = monitor.MonitorBounds;
        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            mb.Left,
            mb.Top,
            Math.Max(1, mb.Width),
            Math.Max(1, mb.Height),
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

        return true;
    }

    private static void EnsureNotBorderlessFullscreen(IntPtr hwnd)
    {
        FullscreenBackup? existing = null;
        lock (FullscreenGate)
        {
            if (FullscreenBackups.Remove(hwnd.ToInt64(), out var backup))
            {
                existing = backup;
            }
        }

        if (existing is null) return;

        SetWindowLongPtrCompat(hwnd, GWL_STYLE, existing.Style);
        SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, existing.ExStyle);
        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    private static void SendVirtualDesktopSwitch(int delta, bool delayForDismiss)
    {
        if (delta == 0) return;
        var arrowVk = delta > 0 ? VK_RIGHT : VK_LEFT;

        void Dispatch()
        {
            var inputs = new List<INPUT>(12);

            // Release any stray held modifiers from a triggering hotkey chord so Win+Ctrl+Arrow registers cleanly.
            ReleaseIfHeld(inputs, VK_LMENU, extended: false);
            ReleaseIfHeld(inputs, VK_RMENU, extended: true);
            ReleaseIfHeld(inputs, VK_LSHIFT, extended: false);
            ReleaseIfHeld(inputs, VK_RSHIFT, extended: false);

            inputs.Add(KeyInput(VK_LWIN, keyUp: false, extended: true));
            inputs.Add(KeyInput(VK_LCONTROL, keyUp: false, extended: false));
            inputs.Add(KeyInput(arrowVk, keyUp: false, extended: true));
            inputs.Add(KeyInput(arrowVk, keyUp: true, extended: true));
            inputs.Add(KeyInput(VK_LCONTROL, keyUp: true, extended: false));
            inputs.Add(KeyInput(VK_LWIN, keyUp: true, extended: true));

            var arr = inputs.ToArray();
            _ = SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        }

        if (delayForDismiss)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(35).ConfigureAwait(false);
                Dispatch();
            });
        }
        else
        {
            Dispatch();
        }
    }

    private static WindowInfo? FindBestWindowForSlot(
        WindowLayoutSlot slot,
        IReadOnlyList<WindowInfo> windows,
        HashSet<long> usedHandles)
    {
        var targetApp = EntryNaming.StrippingExecutableExtension(slot.AppNameOrProcess?.Trim() ?? string.Empty);
        var titleHint = slot.TitleContains?.Trim();

        // Pass 1: exact process match + title hint match.
        if (!string.IsNullOrEmpty(titleHint))
        {
            foreach (var w in windows)
            {
                if (usedHandles.Contains(w.Handle)) continue;
                if (MatchesAppKey(w, targetApp) && w.Title.Contains(titleHint, StringComparison.OrdinalIgnoreCase))
                {
                    return w;
                }
            }
        }

        // Pass 2: exact process match.
        if (!string.IsNullOrEmpty(targetApp))
        {
            foreach (var w in windows)
            {
                if (usedHandles.Contains(w.Handle)) continue;
                if (MatchesAppKey(w, targetApp))
                {
                    return w;
                }
            }
        }

        // Pass 3: title substring fallback (useful if process name changed or slot used title).
        var fallbackTerm = !string.IsNullOrEmpty(titleHint) ? titleHint : targetApp;
        if (!string.IsNullOrEmpty(fallbackTerm))
        {
            foreach (var w in windows)
            {
                if (usedHandles.Contains(w.Handle)) continue;
                if (w.Title.Contains(fallbackTerm, StringComparison.OrdinalIgnoreCase))
                {
                    return w;
                }
            }
        }

        return null;
    }

    private static bool MatchesAppKey(WindowInfo window, string targetApp)
    {
        if (string.IsNullOrEmpty(targetApp)) return false;
        var key = NormalizeProcessKey(window.ProcessName, window.ExecutablePath);
        return string.Equals(key, targetApp, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeProcessKey(string? processName, string? executablePath)
    {
        if (!string.IsNullOrWhiteSpace(processName))
        {
            return EntryNaming.StrippingExecutableExtension(processName.Trim());
        }
        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            return EntryNaming.StrippingExecutableExtension(Path.GetFileName(executablePath.Trim()));
        }
        return string.Empty;
    }

    private static MonitorWorkArea? FindMonitorById(IReadOnlyList<MonitorWorkArea> monitors, string? displayId)
    {
        if (string.IsNullOrWhiteSpace(displayId)) return null;
        return monitors.FirstOrDefault(m => string.Equals(m.DisplayId, displayId, StringComparison.OrdinalIgnoreCase));
    }

    private static string FormatDisplayName(string displayId, int fallbackIndex)
    {
        var clean = displayId.StartsWith(@"\\.\", StringComparison.Ordinal)
            ? displayId[4..]
            : displayId;
        return string.IsNullOrWhiteSpace(clean) ? $"Display {fallbackIndex}" : clean;
    }

    private static WindowRect GetOuterRect(IntPtr hwnd) =>
        GetWindowRect(hwnd, out var r) ? ToWindowRect(r) : WindowRect.Empty;

    private static WindowRect TryGetVisibleBounds(IntPtr hwnd, out WindowRect outerRect)
    {
        outerRect = GetOuterRect(hwnd);
        if (DwmGetWindowAttributeRect(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var ext, Marshal.SizeOf<RECT>()) == 0)
        {
            var visible = ToWindowRect(ext);
            if (!visible.IsEmpty)
            {
                return visible;
            }
        }
        return outerRect;
    }

    private static WindowRect TryGetNormalPlacementBounds(IntPtr hwnd)
    {
        var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (GetWindowPlacement(hwnd, ref placement))
        {
            var rect = ToWindowRect(placement.rcNormalPosition);
            if (!rect.IsEmpty) return rect;
        }
        return GetOuterRect(hwnd);
    }

    private static bool IsWindowCloaked(IntPtr hwnd) =>
        DwmGetWindowAttributeInt(hwnd, DWMWA_CLOAKED, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    private static bool IsShellSurface(IntPtr hwnd)
    {
        var cls = GetWindowClassName(hwnd);
        return cls.Length > 0 && ShellWindowClasses.Contains(cls);
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var len = GetWindowTextLengthW(hwnd);
        if (len <= 0) return string.Empty;
        var buffer = new char[len + 1];
        var copied = GetWindowTextW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied).Trim() : string.Empty;
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new char[256];
        var copied = GetClassNameW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static (string ProcessName, string? ExecutablePath) ResolveProcessInfo(
        uint pid,
        Dictionary<uint, (string ProcessName, string? ExecutablePath)> cache)
    {
        if (pid == 0) return (string.Empty, null);
        if (cache.TryGetValue(pid, out var cached)) return cached;

        string? exePath = null;
        string processName = string.Empty;

        var hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var buffer = new char[1024];
                var size = (uint)buffer.Length;
                if (QueryFullProcessImageNameW(hProc, 0, buffer, ref size) && size > 0)
                {
                    exePath = new string(buffer, 0, (int)size);
                    processName = Path.GetFileNameWithoutExtension(exePath);
                }
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        if (string.IsNullOrEmpty(processName))
        {
            try
            {
                using var proc = Process.GetProcessById(unchecked((int)pid));
                processName = proc.ProcessName;
                if (exePath is null)
                {
                    try { exePath = proc.MainModule?.FileName; }
                    catch { /* elevated or protected process */ }
                }
            }
            catch
            {
                processName = string.Empty;
            }
        }

        var result = (processName, exePath);
        cache[pid] = result;
        return result;
    }

    private static uint FindHostedUwpProcessId(IntPtr frameHwnd, uint hostPid)
    {
        uint foundPid = 0;
        EnumWindowsProc childProc = (childHwnd, lParam) =>
        {
            _ = GetWindowThreadProcessId(childHwnd, out var childPid);
            if (childPid != 0 && childPid != hostPid)
            {
                foundPid = childPid;
                return false;
            }
            return true;
        };

        EnumChildWindows(frameHwnd, childProc, IntPtr.Zero);
        GC.KeepAlive(childProc);
        return foundPid;
    }

    private static WindowRect ToWindowRect(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static void ReleaseIfHeld(List<INPUT> inputs, ushort vk, bool extended)
    {
        if ((GetAsyncKeyState(vk) & 0x8000) != 0)
        {
            inputs.Add(KeyInput(vk, keyUp: true, extended));
        }
    }

    private static INPUT KeyInput(ushort vk, bool keyUp, bool extended)
    {
        var flags = 0u;
        if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKeyW(vk, MAPVK_VK_TO_VSC),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = SpotrightExtraInfo,
                },
            },
        };
    }

    private static nint GetWindowLongPtrCompat(IntPtr hwnd, int index) =>
        IntPtr.Size == 8 ? GetWindowLongPtrW(hwnd, index) : GetWindowLongW(hwnd, index);

    private static nint SetWindowLongPtrCompat(IntPtr hwnd, int index, nint newLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtrW(hwnd, index, newLong) : SetWindowLongW(hwnd, index, (int)newLong);

    // ==================== Isolated Win32 P/Invokes ====================

    private const uint MONITORINFOF_PRIMARY = 0x00000001;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;

    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;

    private const long WS_EX_DLGMODALFRAME = 0x00000001L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_CLIENTEDGE = 0x00000200L;
    private const long WS_EX_STATICEDGE = 0x00020000L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    private const int SW_MAXIMIZE = 3;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const uint WM_CLOSE = 0x0010;
    private const int ASFW_ANY = -1;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MAPVK_VK_TO_VSC = 0;

    private const ushort VK_LEFT = 0x25;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtrW(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetWindowAttributeInt(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, [Out] char[] lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
