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

    /// <summary>Restores the source window if minimized and brings it to the foreground.</summary>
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

        return NativeMethods.SetForegroundWindow(sourceHwnd);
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
