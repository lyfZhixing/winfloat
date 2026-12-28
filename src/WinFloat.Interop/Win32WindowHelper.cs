using System.Runtime.InteropServices;

namespace WinFloat.Interop;

/// <summary>High-level Win32 window behavior helpers for floating views.</summary>
public static class Win32WindowHelper
{
    /// <summary>Excludes or includes a window from screen/window capture to prevent recursive mirroring.</summary>
    public static bool SetExcludeFromCapture(nint hwnd, bool exclude)
    {
        var affinity = exclude ? NativeMethods.WDA_EXCLUDEFROMCAPTURE : NativeMethods.WDA_NONE;
        return NativeMethods.SetWindowDisplayAffinity(hwnd, affinity);
    }

    /// <summary>Toggles always-on-top Z-order without activating or moving the window.</summary>
    public static bool SetAlwaysOnTop(nint hwnd, bool isTopMost)
    {
        var insertAfter = isTopMost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
        return NativeMethods.SetWindowPos(
            hwnd,
            insertAfter,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>Applies Windows 11 corner preference based on the configured corner radius.</summary>
    public static bool SetCornerPreference(nint hwnd, int cornerRadius)
    {
        var preference = cornerRadius switch
        {
            <= 0 => NativeMethods.DWMWCP_DONOTROUND,
            <= 6 => NativeMethods.DWMWCP_ROUNDSMALL,
            _ => NativeMethods.DWMWCP_ROUND
        };

        return NativeMethods.DwmSetWindowAttribute(
            hwnd,
            NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE,
            ref preference,
            sizeof(int)) == 0;
    }

    /// <summary>
    /// Controls tool-window extended style and attempts virtual desktop pinning via COM with silent fallback.
    /// </summary>
    public static void SetShowOnAllDesktops(nint hwnd, bool showOnAllDesktops)
    {
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        var updated = showOnAllDesktops
            ? (exStyle | NativeMethods.WS_EX_TOOLWINDOW) & ~NativeMethods.WS_EX_APPWINDOW
            : (exStyle & ~NativeMethods.WS_EX_TOOLWINDOW) | NativeMethods.WS_EX_APPWINDOW;

        if (updated != exStyle)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, updated);
            NativeMethods.SetWindowPos(
                hwnd,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }

        VirtualDesktopPinHelper.TrySetPinned(hwnd, showOnAllDesktops);
    }

    /// <summary>Starts native OS window dragging from any non-interactive client area.</summary>
    public static void BeginDrag(nint hwnd)
    {
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(hwnd, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HTCAPTION, 0);
    }

    /// <summary>Restores the source window if minimized, switches virtual desktop if needed, and brings it to the foreground.</summary>
    public static bool ActivateSourceWindow(nint sourceHwnd)
    {
        if (!NativeMethods.IsWindow(sourceHwnd))
        {
            return false;
        }

        if (NativeMethods.IsIconic(sourceHwnd))
        {
            NativeMethods.ShowWindow(sourceHwnd, NativeMethods.SW_RESTORE);
        }

        // If the window is cloaked on another virtual desktop, SwitchToThisWindow switches to its desktop
        // and brings it to the foreground. On the current desktop, prefer SetForegroundWindow first and
        // only fall back to SwitchToThisWindow if foreground activation was blocked.
        if (IsCloaked(sourceHwnd))
        {
            NativeMethods.SwitchToThisWindow(sourceHwnd, true);
            return NativeMethods.SetForegroundWindow(sourceHwnd);
        }

        bool ok = NativeMethods.SetForegroundWindow(sourceHwnd);
        if (!ok)
        {
            NativeMethods.SwitchToThisWindow(sourceHwnd, true);
            ok = NativeMethods.SetForegroundWindow(sourceHwnd);
        }

        return ok;
    }

    /// <summary>Returns the DWM extended frame bounds in physical pixels, excluding invisible drop shadows.</summary>
    public static bool TryGetExtendedFrameBounds(nint hwnd, out NativeMethods.RECT rect)
    {
        return NativeMethods.DwmGetWindowAttribute(
            hwnd,
            NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS,
            out rect,
            Marshal.SizeOf<NativeMethods.RECT>()) == 0;
    }

    /// <summary>Returns true when the window is cloaked (e.g., on an inactive virtual desktop or suspended UWP).</summary>
    public static bool IsCloaked(nint hwnd)
    {
        return NativeMethods.DwmGetWindowAttribute(
            hwnd,
            NativeMethods.DWMWA_CLOAKED,
            out int cloaked,
            sizeof(int)) == 0 && cloaked != 0;
    }

    /// <summary>Distinguishes GPU-composed modern windows from classic Win32 GDI windows.</summary>
    public enum WindowRenderKind
    {
        ModernComposition,
        ClassicGdi
    }

    /// <summary>
    /// Classifies a top-level window as either a modern GPU-composed window (Chromium/Electron/WinUI 3/UWP/WPF)
    /// or a classic Win32 GDI window (standard dialog #32770 such as CPU-Z, MFC, WinForms, Delphi, etc.).
    /// </summary>
    public static WindowRenderKind DetectWindowRenderKind(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
        {
            return WindowRenderKind.ModernComposition;
        }

        nint topExStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        if ((topExStyle & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0)
        {
            return WindowRenderKind.ModernComposition;
        }

        string topClass = NativeMethods.GetWindowClassName(hwnd);
        if (IsModernClassName(topClass))
        {
            return WindowRenderKind.ModernComposition;
        }

        bool foundModernChild = false;
        bool foundClassicGdiChild = false;
        int inspectedChildren = 0;

        NativeMethods.EnumChildWindows(hwnd, (childHwnd, _) =>
        {
            inspectedChildren++;
            if (inspectedChildren > 64)
            {
                return false;
            }

            nint childExStyle = NativeMethods.GetWindowLongPtr(childHwnd, NativeMethods.GWL_EXSTYLE);
            if ((childExStyle & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0)
            {
                foundModernChild = true;
                return false;
            }

            string childClass = NativeMethods.GetWindowClassName(childHwnd);
            if (IsModernClassName(childClass))
            {
                foundModernChild = true;
                return false;
            }

            if (IsClassicGdiControlClass(childClass))
            {
                foundClassicGdiChild = true;
            }

            return true;
        }, 0);

        if (foundModernChild)
        {
            return WindowRenderKind.ModernComposition;
        }

        if (IsClassicTopLevelClassName(topClass) || foundClassicGdiChild)
        {
            return WindowRenderKind.ClassicGdi;
        }

        // Unknown custom windows (e.g. DirectX/Vulkan/OpenGL games without child windows) default to ModernComposition.
        return WindowRenderKind.ModernComposition;
    }

    private static bool IsModernClassName(string className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        return className.StartsWith("Chrome_WidgetWin_", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Intermediate D3D Window", StringComparison.OrdinalIgnoreCase)
            || className.Equals("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase)
            || className.Equals("WinUIDesktopWin32WindowClass", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Microsoft.UI.Content.DesktopChildSiteBridge", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Windows.UI.Composition.DesktopWindowContentBridge", StringComparison.OrdinalIgnoreCase)
            || className.Equals("MozillaWindowClass", StringComparison.OrdinalIgnoreCase)
            || className.Equals("CefBrowserWindow", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("HwndWrapper[", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("Qt5QWindow", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("Qt6QWindow", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsClassicTopLevelClassName(string className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        return className.Equals("#32770", StringComparison.Ordinal)
            || className.StartsWith("Afx:", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase)
            || className.Equals("TForm", StringComparison.OrdinalIgnoreCase)
            || className.Equals("TApplication", StringComparison.OrdinalIgnoreCase)
            || className.Equals("ThunderRT6FormDC", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsClassicGdiControlClass(string className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        return className.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Static", StringComparison.OrdinalIgnoreCase)
            || className.Equals("Button", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SysTabControl32", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SysListView32", StringComparison.OrdinalIgnoreCase)
            || className.Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase)
            || className.Equals("ComboBox", StringComparison.OrdinalIgnoreCase)
            || className.Equals("ListBox", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("msctls_", StringComparison.OrdinalIgnoreCase)
            || className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns true if the target window is cloaked (e.g. on another virtual desktop) or completely occluded
    /// by opaque visible windows above it in Z-order. Minimized/closed windows return false.
    /// </summary>
    public static bool IsWindowOccludedOrCloaked(nint targetHwnd, nint ignoreHwnd = 0)
    {
        if (targetHwnd == 0 || !NativeMethods.IsWindow(targetHwnd) || NativeMethods.IsIconic(targetHwnd))
        {
            return false;
        }

        if (IsCloaked(targetHwnd))
        {
            return true;
        }

        if (!TryGetExtendedFrameBounds(targetHwnd, out var targetRect) &&
            !NativeMethods.GetWindowRect(targetHwnd, out targetRect))
        {
            return false;
        }

        if (targetRect.Width <= 0 || targetRect.Height <= 0)
        {
            return false;
        }

        nint remainingRgn = NativeMethods.CreateRectRgn(targetRect.Left, targetRect.Top, targetRect.Right, targetRect.Bottom);
        if (remainingRgn == 0)
        {
            return false;
        }

        try
        {
            nint cur = NativeMethods.GetWindow(targetHwnd, NativeMethods.GW_HWNDPREV);
            int guard = 0;
            while (cur != 0 && guard++ < 256)
            {
                if (cur != ignoreHwnd &&
                    NativeMethods.IsWindowVisible(cur) &&
                    !NativeMethods.IsIconic(cur) &&
                    !IsCloaked(cur))
                {
                    nint exStyle = NativeMethods.GetWindowLongPtr(cur, NativeMethods.GWL_EXSTYLE);
                    bool isTranslucent = false;
                    if ((exStyle & NativeMethods.WS_EX_LAYERED) != 0)
                    {
                        if (NativeMethods.GetLayeredWindowAttributes(cur, out _, out byte alpha, out uint flags))
                        {
                            if ((flags & NativeMethods.LWA_ALPHA) != 0 && alpha < 250)
                            {
                                isTranslucent = true;
                            }
                        }
                        else
                        {
                            // Per-pixel layered window (UpdateLayeredWindow) may be transparent/shaped; do not assume opaque.
                            isTranslucent = true;
                        }
                    }

                    if (!isTranslucent &&
                        (TryGetExtendedFrameBounds(cur, out var otherRect) || NativeMethods.GetWindowRect(cur, out otherRect)) &&
                        otherRect.Right > targetRect.Left &&
                        otherRect.Left < targetRect.Right &&
                        otherRect.Bottom > targetRect.Top &&
                        otherRect.Top < targetRect.Bottom)
                    {
                        nint otherRgn = NativeMethods.CreateRectRgn(otherRect.Left, otherRect.Top, otherRect.Right, otherRect.Bottom);
                        if (otherRgn != 0)
                        {
                            try
                            {
                                int rgnType = NativeMethods.CombineRgn(remainingRgn, remainingRgn, otherRgn, NativeMethods.RGN_DIFF);
                                if (rgnType == NativeMethods.NULLREGION)
                                {
                                    return true;
                                }
                            }
                            finally
                            {
                                NativeMethods.DeleteObject(otherRgn);
                            }
                        }
                    }
                }

                cur = NativeMethods.GetWindow(cur, NativeMethods.GW_HWNDPREV);
            }

            return false;
        }
        finally
        {
            NativeMethods.DeleteObject(remainingRgn);
        }
    }

    /// <summary>Returns the physical monitor bounds and work area for the monitor nearest to the given window.</summary>
    public static bool TryGetMonitorBounds(nint hwnd, out NativeMethods.RECT monitorRect, out NativeMethods.RECT workRect)
    {
        nint hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return TryGetMonitorInfo(hMonitor, out monitorRect, out workRect);
    }

    /// <summary>Returns the physical monitor bounds and work area for the monitor nearest to the given screen point.</summary>
    public static bool TryGetMonitorBoundsForPoint(NativeMethods.POINT pt, out NativeMethods.RECT monitorRect, out NativeMethods.RECT workRect)
    {
        nint hMonitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return TryGetMonitorInfo(hMonitor, out monitorRect, out workRect);
    }

    private static bool TryGetMonitorInfo(nint hMonitor, out NativeMethods.RECT monitorRect, out NativeMethods.RECT workRect)
    {
        if (hMonitor != 0)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
            {
                monitorRect = info.rcMonitor;
                workRect = info.rcWork;
                return true;
            }
        }

        int sw = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
        int sh = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
        monitorRect = new NativeMethods.RECT { Left = 0, Top = 0, Right = sw, Bottom = sh };
        workRect = monitorRect;
        return false;
    }

    /// <summary>Returns the bounding rectangle of the entire virtual screen across all monitors.</summary>
    public static NativeMethods.RECT GetVirtualScreenBounds()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
        {
            x = 0;
            y = 0;
            w = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
            h = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));
        }

        return new NativeMethods.RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    /// <summary>Returns a normalized process name key (e.g. "chrome", "windowsterminal") for per-app settings.</summary>
    public static string? TryGetProcessKey(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.IsWindow(hwnd))
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return null;
        }

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            string name = proc.ProcessName.Trim();
            return string.IsNullOrWhiteSpace(name) ? null : name.ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Best-effort wrapper around undocumented IVirtualDesktopPinnedApps COM interface.
/// Fails silently if the current Windows build uses an incompatible interface GUID.
/// </summary>
internal static class VirtualDesktopPinHelper
{
    private static readonly Guid ClsidImmersiveShell = new("C2F03A33-21F5-47FA-B4BB-156362A2F239");
    private static readonly Guid ClsidVirtualDesktopPinnedApps = new("B5A399E7-1C87-46B8-88E9-FC5747B171BD");
    private static readonly Guid IidVirtualDesktopPinnedApps = new("4CE81583-1E4C-4632-A621-07A53543148F");

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out nint ppvObject);
    }

    [ComImport]
    [Guid("4CE81583-1E4C-4632-A621-07A53543148F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopPinnedApps
    {
        bool IsAppIdPinned([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void PinAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void UnpinAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        bool IsViewPinned(nint applicationView);
        void PinView(nint applicationView);
        void UnpinView(nint applicationView);
    }

    public static void TrySetPinned(nint hwnd, bool pinned)
    {
        try
        {
            var shellType = Type.GetTypeFromCLSID(ClsidImmersiveShell);
            if (shellType is null)
            {
                return;
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell is not IServiceProvider sp)
            {
                return;
            }

            var serviceId = ClsidVirtualDesktopPinnedApps;
            var iid = IidVirtualDesktopPinnedApps;
            if (sp.QueryService(ref serviceId, ref iid, out var ptr) != 0 || ptr == 0)
            {
                return;
            }

            try
            {
                var pinnedApps = Marshal.GetObjectForIUnknown(ptr) as IVirtualDesktopPinnedApps;
                // View-level pinning requires IApplicationView resolved via IApplicationViewCollection in Milestone 3+.
                _ = pinnedApps;
                _ = hwnd;
                _ = pinned;
            }
            finally
            {
                Marshal.Release(ptr);
            }
        }
        catch
        {
            // Undocumented COM may differ across Windows 11 builds; rely on WS_EX_TOOLWINDOW fallback.
        }
    }
}
