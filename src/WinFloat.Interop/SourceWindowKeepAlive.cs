using System.Runtime.InteropServices;
using System.Text.Json;
using WinFloat.Core.Services;

namespace WinFloat.Interop;

/// <summary>Strategy used by <see cref="SourceWindowKeepAlive"/> to keep a source window updating.</summary>
public enum KeepAliveMode
{
    /// <summary>Modern GPU/DirectComposition apps: 2px screen-edge HWND_TOPMOST anchor + hidden taskbar tab.</summary>
    EdgeAnchor,

    /// <summary>Classic Win32 GDI apps (e.g. CPU-Z): keep within screen bounds, send to HWND_BOTTOM, hide taskbar tab, prevent minimize.</summary>
    InScreenBottom
}

/// <summary>
/// Keeps a captured source window actively rendering at full frame rate even when the user
/// switches windows, avoids minimizing it, or switches virtual desktops.
/// Supports dual modes: 2px screen-edge HWND_TOPMOST anchor for modern GPU apps, and in-screen
/// HWND_BOTTOM keep-alive for classic Win32 GDI apps (which stop painting when moved off-screen).
/// </summary>
public sealed class SourceWindowKeepAlive : IDisposable
{
    private static readonly object RegistrySync = new();
    private static readonly Dictionary<nint, StashedWindowState> StashedWindows = [];
    // Tracks HWNDs that were originally normal app windows (without WS_EX_TOOLWINDOW) so rapid
    // enable/disable cycles across virtual desktops can never persist a leaked WS_EX_TOOLWINDOW style.
    private static readonly HashSet<nint> KnownNonToolWindows = [];
    private static readonly string StashFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WinFloat",
        "stashed_windows.json");

    private static readonly Guid ClsidTaskbarList = new("56FDF344-FD6D-11D0-958A-006097C9A090");
    private static readonly Guid ClsidVirtualDesktopManager = new("AA509086-5CA9-4C25-8F95-589D3C07B48A");

    private readonly nint _targetHwnd;
    private bool _isEnabled;
    private bool _isDisposed;
    private KeepAliveMode _activeMode = KeepAliveMode.EdgeAnchor;

    public SourceWindowKeepAlive(nint targetHwnd)
    {
        _targetHwnd = targetHwnd;
    }

    public bool IsEnabled => _isEnabled;
    public KeepAliveMode ActiveMode => _activeMode;

    /// <summary>
    /// Restores any windows left stashed at the screen edge from a previous abnormal termination.
    /// Safe to call once on application startup.
    /// </summary>
    public static void RestoreOrphanedWindows()
    {
        lock (RegistrySync)
        {
            if (!File.Exists(StashFilePath))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(StashFilePath);
                var records = JsonSerializer.Deserialize<List<PersistedStashRecord>>(json);
                if (records is { Count: > 0 })
                {
                    foreach (var record in records)
                    {
                        nint hwnd = (nint)record.Hwnd;
                        if (hwnd != 0 && NativeMethods.IsWindow(hwnd))
                        {
                            AppLog.Info($"Restoring orphaned stashed window hwnd=0x{hwnd:X}");
                            RestoreWindowInternal(record.ToRuntimeState());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("RestoreOrphanedWindows failed", ex);
            }
            finally
            {
                TryDeleteStashFile();
            }
        }
    }

    /// <summary>
    /// Keeps the target window alive using either the 2px screen-edge anchor (modern GPU apps)
    /// or in-screen HWND_BOTTOM stashing (classic Win32 GDI apps such as CPU-Z).
    /// Sets <paramref name="needsCaptureRestart"/> to true if a cross-desktop hide/show cycle was
    /// required to uncloak the window (caller should restart its WGC session).
    /// Returns false if the window cannot be manipulated (e.g. UIPI elevated window).
    /// </summary>
    public bool Enable(nint hostWindowHwnd, out bool needsCaptureRestart, KeepAliveMode? preferredMode = null)
    {
        needsCaptureRestart = false;
        if (_isDisposed || _isEnabled)
        {
            return _isEnabled;
        }

        if (_targetHwnd == 0 || !NativeMethods.IsWindow(_targetHwnd))
        {
            return false;
        }

        lock (RegistrySync)
        {
            if (StashedWindows.TryGetValue(_targetHwnd, out var existing))
            {
                existing.RefCount++;
                _activeMode = existing.Mode;
                _isEnabled = true;
                AppLog.Info($"SourceWindowKeepAlive ref++ hwnd=0x{_targetHwnd:X}, mode={existing.Mode}, refCount={existing.RefCount}");
                return true;
            }

            // If currently minimized, restore without activating so we capture its real size and resume DWM rendering.
            if (NativeMethods.IsIconic(_targetHwnd))
            {
                NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            }

            nint origStyle = NativeMethods.GetWindowLongPtr(_targetHwnd, NativeMethods.GWL_STYLE);
            nint origExStyle = NativeMethods.GetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE);
            if ((origExStyle & NativeMethods.WS_EX_TOOLWINDOW) == 0)
            {
                KnownNonToolWindows.Add(_targetHwnd);
            }
            else if (KnownNonToolWindows.Contains(_targetHwnd))
            {
                // Guard against a previously leaked WS_EX_TOOLWINDOW from rapid desktop/toggle races.
                origExStyle &= ~NativeMethods.WS_EX_TOOLWINDOW;
            }
            if (!NativeMethods.GetWindowRect(_targetHwnd, out var origRect))
            {
                return false;
            }

            var placement = new NativeMethods.WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>()
            };
            bool hasPlacement = NativeMethods.GetWindowPlacement(_targetHwnd, ref placement);
            bool wasMaximized = (origStyle & NativeMethods.WS_MAXIMIZE) != 0
                             || (hasPlacement && placement.showCmd == NativeMethods.SW_SHOWMAXIMIZED);
            bool wasTopMost = (origExStyle & NativeMethods.WS_EX_TOPMOST) != 0;

            // Guard against minimized coordinates (-32000, -32000) if window hadn't finished restoring yet.
            if (origRect.Left <= -30000 && hasPlacement)
            {
                origRect = placement.rcNormalPosition;
            }

            int origWidth = Math.Max(1, origRect.Width);
            int origHeight = Math.Max(1, origRect.Height);
            Guid origDesktopId = TryGetWindowDesktopId(_targetHwnd);

            KeepAliveMode mode = preferredMode ??
                (Win32WindowHelper.DetectWindowRenderKind(_targetHwnd) == Win32WindowHelper.WindowRenderKind.ClassicGdi
                    ? KeepAliveMode.InScreenBottom
                    : KeepAliveMode.EdgeAnchor);

            bool wasCloakedOnEnable = mode == KeepAliveMode.EdgeAnchor && Win32WindowHelper.IsCloaked(_targetHwnd);
            if (wasCloakedOnEnable)
            {
                // On Windows 11, merely setting WS_EX_TOOLWINDOW on an already-cloaked window on another
                // virtual desktop does not immediately uncloak it until Shell sees a fresh show transition.
                // Hide briefly before applying WS_EX_TOOLWINDOW, then show at the edge and restart WGC.
                NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_HIDE);
            }

            // Apply WS_EX_TOOLWINDOW (and strip WS_EX_APPWINDOW) while stashed to hide from Alt-Tab and taskbar.
            nint stashedExStyle = (origExStyle | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
            if (stashedExStyle != origExStyle)
            {
                NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE, stashedExStyle);
            }

            int targetX = origRect.Left;
            int targetY = origRect.Top;

            if (mode == KeepAliveMode.InScreenBottom)
            {
                // Classic Win32 GDI windows (e.g. CPU-Z) stop painting child controls if moved off-screen,
                // but continue updating cleanly when occluded or cloaked. Keep on-screen and send to bottom.
                bool ok = NativeMethods.SetWindowPos(
                    _targetHwnd,
                    NativeMethods.HWND_BOTTOM,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

                if (!ok)
                {
                    if (stashedExStyle != origExStyle)
                    {
                        NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE, origExStyle);
                    }

                    AppLog.Info($"SourceWindowKeepAlive(InScreenBottom) blocked (likely UIPI) hwnd=0x{_targetHwnd:X}");
                    return false;
                }
            }
            else
            {
                // Standard Win32/WinUI3/Electron windows (e.g. Notepad, VS Code) have an invisible ~7px DWM left border
                // in GetWindowRect. Offset targetX by that inset so at least 2px of the visible extended frame stays
                // on-screen; otherwise Chromium occlusion tracking and WinUI 3/DWM suspend rendering until restored.
                int leftBorderInset = 0;
                if (Win32WindowHelper.TryGetExtendedFrameBounds(_targetHwnd, out var origExtRect))
                {
                    leftBorderInset = Math.Clamp(origExtRect.Left - origRect.Left, 0, Math.Max(0, origWidth / 4));
                }

                int virtualRight = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN)
                                 + NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
                targetX = virtualRight - leftBorderInset - 2;
                targetY = Math.Max(0, NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN));

                bool moved;
                if (wasMaximized)
                {
                    // Strip WS_MAXIMIZE while keeping exact physical dimensions so normalized crop coordinates do not drift.
                    nint unmaxStyle = origStyle & ~NativeMethods.WS_MAXIMIZE;
                    NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_STYLE, unmaxStyle);
                    moved = NativeMethods.SetWindowPos(
                        _targetHwnd,
                        NativeMethods.HWND_TOPMOST,
                        targetX,
                        targetY,
                        origWidth,
                        origHeight,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
                }
                else
                {
                    moved = NativeMethods.SetWindowPos(
                        _targetHwnd,
                        NativeMethods.HWND_TOPMOST,
                        targetX,
                        targetY,
                        origWidth,
                        origHeight,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
                }

                // Verify actual movement (UIPI blocks SetWindowPos on elevated windows).
                if (!moved || !NativeMethods.GetWindowRect(_targetHwnd, out var afterRect) || Math.Abs(afterRect.Left - targetX) > 16)
                {
                    if (stashedExStyle != origExStyle)
                    {
                        NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE, origExStyle);
                    }

                    if (wasMaximized)
                    {
                        NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_STYLE, origStyle);
                    }

                    if (wasCloakedOnEnable)
                    {
                        NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_SHOWNOACTIVATE);
                    }

                    AppLog.Info($"SourceWindowKeepAlive blocked (likely UIPI) hwnd=0x{_targetHwnd:X}, moved={moved}");
                    return false;
                }

                // Re-check extended frame bounds after moving (un-maximizing can change DWM border inset)
                // to guarantee at least 2px of actual visible frame intersects the virtual screen.
                if (Win32WindowHelper.TryGetExtendedFrameBounds(_targetHwnd, out var afterExtRect) &&
                    afterExtRect.Left > virtualRight - 2)
                {
                    int nudge = afterExtRect.Left - (virtualRight - 2);
                    if (nudge > 0 && nudge <= 64)
                    {
                        targetX -= nudge;
                        NativeMethods.SetWindowPos(
                            _targetHwnd,
                            NativeMethods.HWND_TOPMOST,
                            targetX,
                            targetY,
                            origWidth,
                            origHeight,
                            NativeMethods.SWP_NOACTIVATE);
                    }
                }

                if (wasCloakedOnEnable)
                {
                    // Show the window again with WS_EX_TOOLWINDOW already applied so Windows 11 Shell
                    // immediately uncloaks it onto the current virtual desktop and wakes GPU rendering.
                    NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_SHOWNOACTIVATE);
                    NativeMethods.SetWindowPos(
                        _targetHwnd,
                        NativeMethods.HWND_TOPMOST,
                        targetX,
                        targetY,
                        origWidth,
                        origHeight,
                        NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
                    NativeMethods.InvalidateRect(_targetHwnd, 0, false);
                    needsCaptureRestart = true;
                }
            }

            // Hide taskbar button via ITaskbarList as well.
            TrySetTaskbarTab(_targetHwnd, visible: false);

            var state = new StashedWindowState
            {
                Hwnd = _targetHwnd,
                Mode = mode,
                OrigStyle = origStyle,
                OrigExStyle = origExStyle,
                OrigDesktopId = origDesktopId,
                OrigRect = origRect,
                NormalRect = hasPlacement ? placement.rcNormalPosition : origRect,
                WasMaximized = wasMaximized,
                WasTopMost = wasTopMost,
                AnchorX = targetX,
                AnchorY = targetY,
                OrigWidth = origWidth,
                OrigHeight = origHeight,
                RefCount = 1
            };

            StashedWindows[_targetHwnd] = state;
            PersistStashRegistryLocked();
            _activeMode = mode;
            _isEnabled = true;

            AppLog.Info($"SourceWindowKeepAlive enabled hwnd=0x{_targetHwnd:X}, mode={mode}, anchor=({targetX},{targetY}), size={origWidth}x{origHeight}, wasMax={wasMaximized}");
            return true;
        }
    }

    /// <summary>
    /// Downgrades an active EdgeAnchor keep-alive session to InScreenBottom when off-screen clipping
    /// stalls rendering (e.g. an unrecognized GDI-backed window).
    /// </summary>
    public bool FallbackToInScreenBottom()
    {
        if (_isDisposed || !_isEnabled || _targetHwnd == 0 || !NativeMethods.IsWindow(_targetHwnd))
        {
            return false;
        }

        lock (RegistrySync)
        {
            if (!StashedWindows.TryGetValue(_targetHwnd, out var state) || state.Mode == KeepAliveMode.InScreenBottom)
            {
                return false;
            }

            var orig = state.OrigRect;
            // First demote out of the topmost band and move back on-screen, then send to HWND_BOTTOM.
            NativeMethods.SetWindowPos(
                _targetHwnd,
                NativeMethods.HWND_NOTOPMOST,
                orig.Left,
                orig.Top,
                Math.Max(1, state.OrigWidth),
                Math.Max(1, state.OrigHeight),
                NativeMethods.SWP_NOACTIVATE);

            NativeMethods.SetWindowPos(
                _targetHwnd,
                NativeMethods.HWND_BOTTOM,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);

            TrySetTaskbarTab(_targetHwnd, visible: false);

            state.Mode = KeepAliveMode.InScreenBottom;
            _activeMode = KeepAliveMode.InScreenBottom;
            PersistStashRegistryLocked();
            AppLog.Info($"SourceWindowKeepAlive downgraded to InScreenBottom hwnd=0x{_targetHwnd:X}");
            return true;
        }
    }

    /// <summary>
    /// Ensures the stashed source window stays un-minimized, and for EdgeAnchor mode stays anchored
    /// at the screen edge and on the current virtual desktop. Returns true if WGC capture should be restarted.
    /// </summary>
    public bool Maintain(nint hostWindowHwnd)
    {
        if (_isDisposed || !_isEnabled || _targetHwnd == 0 || !NativeMethods.IsWindow(_targetHwnd))
        {
            return false;
        }

        StashedWindowState? state;
        lock (RegistrySync)
        {
            StashedWindows.TryGetValue(_targetHwnd, out state);
        }

        if (state is null)
        {
            return false;
        }

        _activeMode = state.Mode;

        // Prevent accidental re-minimization while keep-alive is active.
        if (NativeMethods.IsIconic(_targetHwnd))
        {
            NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_SHOWNOACTIVATE);
            if (state.Mode == KeepAliveMode.InScreenBottom)
            {
                NativeMethods.SetWindowPos(
                    _targetHwnd,
                    NativeMethods.HWND_BOTTOM,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
                TrySetTaskbarTab(_targetHwnd, visible: false);
            }
            else
            {
                NativeMethods.SetWindowPos(
                    _targetHwnd,
                    NativeMethods.HWND_TOPMOST,
                    state.AnchorX,
                    state.AnchorY,
                    state.OrigWidth,
                    state.OrigHeight,
                    NativeMethods.SWP_NOACTIVATE);
            }
            return false;
        }

        // Classic GDI windows in InScreenBottom mode keep painting even when cloaked on another virtual desktop,
        // so do not pull them onto the current desktop where they might appear behind transparent areas.
        if (state.Mode == KeepAliveMode.InScreenBottom)
        {
            return false;
        }

        // If user switched virtual desktop and source window became cloaked, force uncloak onto current desktop.
        if (Win32WindowHelper.IsCloaked(_targetHwnd))
        {
            TryMoveToCurrentVirtualDesktop(_targetHwnd, hostWindowHwnd);

            // Re-assert WS_EX_TOOLWINDOW + HWND_TOPMOST so Windows 11 keeps it un-cloaked on all desktops.
            nint curEx = NativeMethods.GetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE);
            nint desiredEx = (curEx | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW;
            if (desiredEx != curEx)
            {
                NativeMethods.SetWindowLongPtr(_targetHwnd, NativeMethods.GWL_EXSTYLE, desiredEx);
            }

            if (Win32WindowHelper.IsCloaked(_targetHwnd))
            {
                NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_HIDE);
                NativeMethods.ShowWindow(_targetHwnd, NativeMethods.SW_SHOWNOACTIVATE);
                NativeMethods.SetWindowPos(
                    _targetHwnd,
                    NativeMethods.HWND_TOPMOST,
                    state.AnchorX,
                    state.AnchorY,
                    state.OrigWidth,
                    state.OrigHeight,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW | NativeMethods.SWP_FRAMECHANGED);
                NativeMethods.InvalidateRect(_targetHwnd, 0, false);
                return true;
            }
        }

        return false;
    }

    /// <summary>Restores the source window back to its original position, taskbar tab, and Z-order.</summary>
    public void Disable(bool forActivation = false)
    {
        if (!_isEnabled)
        {
            return;
        }

        _isEnabled = false;

        lock (RegistrySync)
        {
            if (!StashedWindows.TryGetValue(_targetHwnd, out var state))
            {
                return;
            }

            state.RefCount--;
            if (state.RefCount > 0)
            {
                AppLog.Info($"SourceWindowKeepAlive ref-- hwnd=0x{_targetHwnd:X}, refCount={state.RefCount}");
                return;
            }

            StashedWindows.Remove(_targetHwnd);
            PersistStashRegistryLocked();

            if (NativeMethods.IsWindow(_targetHwnd))
            {
                RestoreWindowInternal(state, forActivation);
            }
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Disable();
    }

    private static void RestoreWindowInternal(StashedWindowState state, bool forActivation = false)
    {
        nint hwnd = state.Hwnd;

        // 1. Restore original extended style (always strip WS_EX_TOPMOST, and strip WS_EX_TOOLWINDOW
        // unless the window was genuinely a tool window before WinFloat ever touched it).
        bool shouldStripToolWindow = KnownNonToolWindows.Contains(hwnd)
            || (state.OrigExStyle & NativeMethods.WS_EX_TOOLWINDOW) == 0;
        nint restoredExStyle = state.OrigExStyle & ~NativeMethods.WS_EX_TOPMOST;
        if (shouldStripToolWindow)
        {
            restoredExStyle &= ~NativeMethods.WS_EX_TOOLWINDOW;
        }

        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, restoredExStyle);

        // 2. Apply SWP_FRAMECHANGED and restore bounds BEFORE calling ITaskbarList::AddTab so
        // Explorer Shell sees the updated non-tool-window style and properly restores the taskbar icon.
        if (state.WasMaximized)
        {
            var normal = state.NormalRect;
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_NOTOPMOST,
                normal.Left,
                normal.Top,
                Math.Max(160, normal.Width),
                Math.Max(90, normal.Height),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

            var placement = new NativeMethods.WINDOWPLACEMENT
            {
                length = Marshal.SizeOf<NativeMethods.WINDOWPLACEMENT>(),
                showCmd = NativeMethods.SW_SHOWMAXIMIZED,
                rcNormalPosition = normal
            };
            NativeMethods.SetWindowPlacement(hwnd, ref placement);
            NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWMAXIMIZED);
        }
        else
        {
            var orig = state.OrigRect;
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_NOTOPMOST,
                orig.Left,
                orig.Top,
                Math.Max(160, orig.Width),
                Math.Max(90, orig.Height),
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
            NativeMethods.ShowWindow(hwnd, forActivation ? NativeMethods.SW_RESTORE : NativeMethods.SW_SHOWNOACTIVATE);
        }

        // 3. Final safety pass: explicitly demote to HWND_NOTOPMOST and verify WS_EX_TOOLWINDOW
        // did not remain stuck.
        nint curExAfter = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        if (shouldStripToolWindow && (curExAfter & NativeMethods.WS_EX_TOOLWINDOW) != 0)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, curExAfter & ~NativeMethods.WS_EX_TOOLWINDOW);
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_NOTOPMOST,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        // 4. Restore taskbar tab AFTER SWP_FRAMECHANGED. Only push back to original virtual desktop
        // when silently disabling (when waking via double-click, caller will SwitchToThisWindow immediately).
        TrySetTaskbarTab(hwnd, visible: true);
        if (!forActivation && state.OrigDesktopId != Guid.Empty)
        {
            TryMoveWindowToDesktopId(hwnd, state.OrigDesktopId);
        }

        nint finalEx = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        bool topMostAfter = (finalEx & NativeMethods.WS_EX_TOPMOST) != 0;
        bool toolWinAfter = (finalEx & NativeMethods.WS_EX_TOOLWINDOW) != 0;
        AppLog.Info($"SourceWindowKeepAlive restored hwnd=0x{hwnd:X}, forActivation={forActivation}, wasMax={state.WasMaximized}, topMostAfter={topMostAfter}, toolWinAfter={toolWinAfter}, rect=({state.OrigRect.Left},{state.OrigRect.Top},{state.OrigRect.Right},{state.OrigRect.Bottom})");
    }

    private static void TrySetTaskbarTab(nint hwnd, bool visible)
    {
        try
        {
            var taskbarType = Type.GetTypeFromCLSID(ClsidTaskbarList);
            if (taskbarType is null)
            {
                return;
            }

            if (Activator.CreateInstance(taskbarType) is ITaskbarList taskbar)
            {
                try
                {
                    if (taskbar.HrInit() == 0)
                    {
                        if (visible)
                        {
                            taskbar.AddTab(hwnd);
                        }
                        else
                        {
                            taskbar.DeleteTab(hwnd);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(taskbar);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"ITaskbarList(visible={visible}) failed for hwnd=0x{hwnd:X}", ex);
        }
    }

    private static Guid TryGetWindowDesktopId(nint hwnd)
    {
        try
        {
            var vdmType = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager);
            if (vdmType is not null && Activator.CreateInstance(vdmType) is IVirtualDesktopManager vdm)
            {
                try
                {
                    if (vdm.GetWindowDesktopId(hwnd, out Guid desktopId) == 0)
                    {
                        return desktopId;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(vdm);
                }
            }
        }
        catch
        {
            // Ignore COM failures.
        }

        return Guid.Empty;
    }

    private static bool TryMoveWindowToDesktopId(nint hwnd, Guid desktopId)
    {
        if (desktopId == Guid.Empty)
        {
            return false;
        }

        try
        {
            var vdmType = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager);
            if (vdmType is not null && Activator.CreateInstance(vdmType) is IVirtualDesktopManager vdm)
            {
                try
                {
                    return vdm.MoveWindowToDesktop(hwnd, ref desktopId) == 0;
                }
                finally
                {
                    Marshal.ReleaseComObject(vdm);
                }
            }
        }
        catch
        {
            // Cross-process MoveWindowToDesktop may be denied by Windows security boundaries.
        }

        return false;
    }

    private static bool TryMoveToCurrentVirtualDesktop(nint targetHwnd, nint hostWindowHwnd)
    {
        try
        {
            var vdmType = Type.GetTypeFromCLSID(ClsidVirtualDesktopManager);
            if (vdmType is null)
            {
                return false;
            }

            if (Activator.CreateInstance(vdmType) is IVirtualDesktopManager vdm)
            {
                try
                {
                    if (vdm.IsWindowOnCurrentVirtualDesktop(targetHwnd, out bool onCurrent) == 0 && onCurrent)
                    {
                        return true;
                    }

                    Guid desktopId = Guid.Empty;
                    if (hostWindowHwnd != 0)
                    {
                        vdm.GetWindowDesktopId(hostWindowHwnd, out desktopId);
                    }

                    if (desktopId == Guid.Empty)
                    {
                        nint fg = NativeMethods.GetForegroundWindow();
                        if (fg != 0)
                        {
                            vdm.GetWindowDesktopId(fg, out desktopId);
                        }
                    }

                    if (desktopId != Guid.Empty && vdm.MoveWindowToDesktop(targetHwnd, ref desktopId) == 0)
                    {
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(vdm);
                }
            }
        }
        catch
        {
            // Expected for cross-process windows on some Windows builds; caller falls back gracefully.
        }

        return false;
    }

    private static void PersistStashRegistryLocked()
    {
        try
        {
            if (StashedWindows.Count == 0)
            {
                TryDeleteStashFile();
                return;
            }

            var dir = Path.GetDirectoryName(StashFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var records = StashedWindows.Values.Select(PersistedStashRecord.FromRuntimeState).ToList();
            File.WriteAllText(StashFilePath, JsonSerializer.Serialize(records));
        }
        catch (Exception ex)
        {
            AppLog.Error("PersistStashRegistryLocked failed", ex);
        }
    }

    private static void TryDeleteStashFile()
    {
        try
        {
            if (File.Exists(StashFilePath))
            {
                File.Delete(StashFilePath);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    [ComImport]
    [Guid("56FDF342-FD6D-11D0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        [PreserveSig]
        int HrInit();
        [PreserveSig]
        int AddTab(nint hwnd);
        [PreserveSig]
        int DeleteTab(nint hwnd);
        [PreserveSig]
        int ActivateTab(nint hwnd);
        [PreserveSig]
        int SetActiveAlt(nint hwnd);
    }

    [ComImport]
    [Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(nint topLevelWindow, [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig]
        int GetWindowDesktopId(nint topLevelWindow, out Guid desktopId);
        [PreserveSig]
        int MoveWindowToDesktop(nint topLevelWindow, ref Guid desktopId);
    }

    private sealed class StashedWindowState
    {
        public nint Hwnd { get; init; }
        public KeepAliveMode Mode { get; set; } = KeepAliveMode.EdgeAnchor;
        public nint OrigStyle { get; init; }
        public nint OrigExStyle { get; init; }
        public Guid OrigDesktopId { get; init; }
        public NativeMethods.RECT OrigRect { get; init; }
        public NativeMethods.RECT NormalRect { get; init; }
        public bool WasMaximized { get; init; }
        public bool WasTopMost { get; init; }
        public int AnchorX { get; init; }
        public int AnchorY { get; init; }
        public int OrigWidth { get; init; }
        public int OrigHeight { get; init; }
        public int RefCount { get; set; }
    }

    private sealed class PersistedStashRecord
    {
        public long Hwnd { get; set; }
        public long OrigStyle { get; set; }
        public long OrigExStyle { get; set; }
        public int OrigLeft { get; set; }
        public int OrigTop { get; set; }
        public int OrigRight { get; set; }
        public int OrigBottom { get; set; }
        public int NormalLeft { get; set; }
        public int NormalTop { get; set; }
        public int NormalRight { get; set; }
        public int NormalBottom { get; set; }
        public bool WasMaximized { get; set; }
        public bool WasTopMost { get; set; }

        public static PersistedStashRecord FromRuntimeState(StashedWindowState s) => new()
        {
            Hwnd = s.Hwnd,
            OrigStyle = s.OrigStyle,
            OrigExStyle = s.OrigExStyle,
            OrigLeft = s.OrigRect.Left,
            OrigTop = s.OrigRect.Top,
            OrigRight = s.OrigRect.Right,
            OrigBottom = s.OrigRect.Bottom,
            NormalLeft = s.NormalRect.Left,
            NormalTop = s.NormalRect.Top,
            NormalRight = s.NormalRect.Right,
            NormalBottom = s.NormalRect.Bottom,
            WasMaximized = s.WasMaximized,
            WasTopMost = s.WasTopMost
        };

        public StashedWindowState ToRuntimeState() => new()
        {
            Hwnd = (nint)Hwnd,
            OrigStyle = (nint)OrigStyle,
            OrigExStyle = (nint)OrigExStyle,
            OrigRect = new NativeMethods.RECT { Left = OrigLeft, Top = OrigTop, Right = OrigRight, Bottom = OrigBottom },
            NormalRect = new NativeMethods.RECT { Left = NormalLeft, Top = NormalTop, Right = NormalRight, Bottom = NormalBottom },
            WasMaximized = WasMaximized,
            WasTopMost = WasTopMost
        };
    }
}
