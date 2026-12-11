namespace WinFloat.Interop;

/// <summary>Information about a capturable top-level window.</summary>
public readonly record struct WindowCandidate(
    nint Hwnd,
    string Title,
    NativeMethods.RECT Bounds);

/// <summary>
/// Enumerates and hit-tests valid top-level user windows while excluding our own process,
/// invisible/minimized windows, cloaked virtual-desktop windows, and desktop shell hosts.
/// </summary>
public static class WindowEnumerator
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass",
        "EdgeUiInputWndClass"
    };

    /// <summary>Returns the topmost valid user window containing the given physical screen point.</summary>
    public static WindowCandidate? FindWindowAtPoint(NativeMethods.POINT screenPoint, nint excludeHwnd = 0)
    {
        WindowCandidate? found = null;
        uint currentPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == excludeHwnd)
            {
                return true;
            }

            if (!TryCreateCandidate(hwnd, currentPid, out var candidate))
            {
                return true;
            }

            var b = candidate.Bounds;
            if (screenPoint.X >= b.Left && screenPoint.X < b.Right &&
                screenPoint.Y >= b.Top && screenPoint.Y < b.Bottom)
            {
                found = candidate;
                return false; // Z-order first match is the topmost window.
            }

            return true;
        }, 0);

        return found;
    }

    /// <summary>Returns up to <paramref name="maxCount"/> valid user windows in Z-order.</summary>
    public static List<WindowCandidate> EnumerateCandidates(int maxCount = 20)
    {
        var list = new List<WindowCandidate>();
        uint currentPid = (uint)Environment.ProcessId;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (TryCreateCandidate(hwnd, currentPid, out var candidate))
            {
                list.Add(candidate);
            }

            return list.Count < maxCount;
        }, 0);

        return list;
    }

    private static bool TryCreateCandidate(nint hwnd, uint currentPid, out WindowCandidate candidate)
    {
        candidate = default;

        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
        {
            return false;
        }

        if (Win32WindowHelper.IsCloaked(hwnd))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == currentPid)
        {
            return false;
        }

        string className = NativeMethods.GetWindowClassName(hwnd);
        if (ExcludedClassNames.Contains(className))
        {
            return false;
        }

        string title = NativeMethods.GetWindowTitle(hwnd);
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        if (!Win32WindowHelper.TryGetExtendedFrameBounds(hwnd, out var bounds))
        {
            return false;
        }

        if (bounds.Width < 40 || bounds.Height < 40)
        {
            return false;
        }

        candidate = new WindowCandidate(hwnd, title, bounds);
        return true;
    }
}
