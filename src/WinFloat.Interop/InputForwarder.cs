using WinFloat.Core.Models;

namespace WinFloat.Interop;

/// <summary>
/// Forwards lightweight mouse clicks, wheel scrolls, and keyboard/text messages from a FloatingViewWindow
/// to the underlying captured window (automatically resolving Chromium/Electron render child HWNDs).
/// </summary>
public static class InputForwarder
{
    public static bool ForwardMouseButton(
        nint rootTargetHwnd,
        NormalizedRect cropRect,
        double normX,
        double normY,
        bool isDown,
        bool isRightButton,
        out nint resolvedInputHwnd)
    {
        resolvedInputHwnd = 0;
        if (!TryResolveTargetPoint(rootTargetHwnd, cropRect, normX, normY, out nint inputHwnd, out _, out var clientPt))
        {
            return false;
        }

        resolvedInputHwnd = inputHwnd;
        int msg = isRightButton
            ? (isDown ? NativeMethods.WM_RBUTTONDOWN : NativeMethods.WM_RBUTTONUP)
            : (isDown ? NativeMethods.WM_LBUTTONDOWN : NativeMethods.WM_LBUTTONUP);

        nint wParam = isDown
            ? (isRightButton ? NativeMethods.MK_RBUTTON : NativeMethods.MK_LBUTTON)
            : 0;
        nint lParam = PackPoint(clientPt.X, clientPt.Y);

        // Send WM_ACTIVATE / WM_SETFOCUS + preceding WM_MOUSEMOVE so controls like Windows 11 Notepad
        // (RichEditD2DPT) and hover-sensitive video controls activate their caret/focus without stealing OS foreground.
        if (isDown)
        {
            EnsureTargetFocus(rootTargetHwnd, inputHwnd);
            NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_MOUSEMOVE, 0, lParam);
        }

        return NativeMethods.PostMessageW(inputHwnd, msg, wParam, lParam);
    }

    public static bool ForwardMouseMove(
        nint rootTargetHwnd,
        NormalizedRect cropRect,
        double normX,
        double normY,
        bool leftButtonDown)
    {
        if (!TryResolveTargetPoint(rootTargetHwnd, cropRect, normX, normY, out nint inputHwnd, out _, out var clientPt))
        {
            return false;
        }

        nint wParam = leftButtonDown ? NativeMethods.MK_LBUTTON : 0;
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_MOUSEMOVE, wParam, PackPoint(clientPt.X, clientPt.Y));
    }

    public static bool ForwardMouseWheel(
        nint rootTargetHwnd,
        NormalizedRect cropRect,
        double normX,
        double normY,
        int wheelDelta)
    {
        if (!TryResolveTargetPoint(rootTargetHwnd, cropRect, normX, normY, out nint inputHwnd, out var screenPt, out _))
        {
            return false;
        }

        // Win32 WM_MOUSEWHEEL expects wheel delta in HIWORD(wParam) and SCREEN coordinates in lParam.
        nint wParam = (nint)((wheelDelta & 0xFFFF) << 16);
        nint lParam = PackPoint(screenPt.X, screenPt.Y);
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_MOUSEWHEEL, wParam, lParam);
    }

    public static bool ForwardKeyDown(nint rootTargetHwnd, nint wParam, nint lParam, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;
        EnsureTargetFocus(rootTargetHwnd, inputHwnd);
        nint lp = lParam == 1 ? MakeKeyLParam((int)wParam, isKeyUp: false) : lParam;
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_KEYDOWN, wParam, lp);
    }

    public static bool ForwardKeyUp(nint rootTargetHwnd, nint wParam, nint lParam, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;
        nint lp = lParam == unchecked((nint)0xC0000001) ? MakeKeyLParam((int)wParam, isKeyUp: true) : lParam;
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_KEYUP, wParam, lp);
    }

    public static bool ForwardChar(nint rootTargetHwnd, char ch, nint lParam = 1, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;
        EnsureTargetFocus(rootTargetHwnd, inputHwnd);
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_CHAR, ch, lParam);
    }

    /// <summary>
    /// Forwards Ctrl+C / Ctrl+V / Ctrl+X / Ctrl+A / Ctrl+Z / Ctrl+Y to the target window.
    /// Native EDIT/RichEdit controls receive direct WM_COPY/WM_PASTE/WM_CUT/WM_UNDO/EM_SETSEL messages;
    /// Chromium/Electron and other frameworks receive synchronous WM_KEYDOWN/UP while thread input is attached
    /// so GetKeyState(VK_CONTROL) reflects the physically held Ctrl key without stealing foreground focus.
    /// </summary>
    public static bool ForwardCtrlShortcut(nint rootTargetHwnd, int vk, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;

        EnsureTargetFocus(rootTargetHwnd, inputHwnd);
        string cls = NativeMethods.GetWindowClassName(inputHwnd);
        bool isNativeEdit = cls.Contains("EDIT", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(cls, "Scintilla", StringComparison.OrdinalIgnoreCase);

        if (isNativeEdit)
        {
            switch (vk)
            {
                case 'C': return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_COPY, 0, 0);
                case 'V': return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_PASTE, 0, 0);
                case 'X': return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_CUT, 0, 0);
                case 'Z': return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_UNDO, 0, 0);
                case 'A': return NativeMethods.PostMessageW(inputHwnd, NativeMethods.EM_SETSEL, 0, -1);
            }
        }

        uint curTid = NativeMethods.GetCurrentThreadId();
        uint targetTid = NativeMethods.GetWindowThreadProcessId(inputHwnd, out _);
        bool attached = false;
        if (targetTid != 0 && targetTid != curTid)
        {
            attached = NativeMethods.AttachThreadInput(curTid, targetTid, true);
        }

        try
        {
            NativeMethods.SendMessage(inputHwnd, NativeMethods.WM_KEYDOWN, NativeMethods.VK_CONTROL, MakeKeyLParam(NativeMethods.VK_CONTROL, isKeyUp: false));
            NativeMethods.SendMessage(inputHwnd, NativeMethods.WM_KEYDOWN, vk, MakeKeyLParam(vk, isKeyUp: false));
            NativeMethods.SendMessage(inputHwnd, NativeMethods.WM_KEYUP, vk, MakeKeyLParam(vk, isKeyUp: true));
            NativeMethods.SendMessage(inputHwnd, NativeMethods.WM_KEYUP, NativeMethods.VK_CONTROL, MakeKeyLParam(NativeMethods.VK_CONTROL, isKeyUp: true));
            return true;
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(curTid, targetTid, false);
            }
        }
    }

    private static void EnsureTargetFocus(nint rootTargetHwnd, nint inputHwnd)
    {
        if (rootTargetHwnd != 0 && rootTargetHwnd != inputHwnd && NativeMethods.IsWindow(rootTargetHwnd))
        {
            NativeMethods.PostMessageW(rootTargetHwnd, NativeMethods.WM_ACTIVATE, NativeMethods.WA_ACTIVE, 0);
        }

        NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_SETFOCUS, 0, 0);
    }

    private static nint MakeKeyLParam(int vk, bool isKeyUp)
    {
        uint scan = NativeMethods.MapVirtualKeyW((uint)vk, 0) & 0xFF;
        uint lp = 1u | (scan << 16);
        if (isKeyUp)
        {
            lp |= 0xC0000000u;
        }
        return unchecked((nint)lp);
    }

    private static bool TryResolveTargetPoint(
        nint rootTargetHwnd,
        NormalizedRect cropRect,
        double normX,
        double normY,
        out nint inputHwnd,
        out NativeMethods.POINT screenPt,
        out NativeMethods.POINT clientPt)
    {
        inputHwnd = 0;
        screenPt = default;
        clientPt = default;

        if (rootTargetHwnd == 0 || !NativeMethods.IsWindow(rootTargetHwnd))
        {
            return false;
        }

        if (!Win32WindowHelper.TryGetExtendedFrameBounds(rootTargetHwnd, out var frameRect) &&
            !NativeMethods.GetWindowRect(rootTargetHwnd, out frameRect))
        {
            return false;
        }

        if (frameRect.Width <= 0 || frameRect.Height <= 0)
        {
            return false;
        }

        double clampedX = Math.Clamp(normX, 0.0, 1.0);
        double clampedY = Math.Clamp(normY, 0.0, 1.0);
        double targetNormX = cropRect.X + clampedX * cropRect.Width;
        double targetNormY = cropRect.Y + clampedY * cropRect.Height;

        screenPt = new NativeMethods.POINT
        {
            X = frameRect.Left + (int)Math.Round(targetNormX * frameRect.Width),
            Y = frameRect.Top + (int)Math.Round(targetNormY * frameRect.Height)
        };

        inputHwnd = ResolveMouseTargetHwnd(rootTargetHwnd, screenPt);
        clientPt = screenPt;
        NativeMethods.ScreenToClient(inputHwnd, ref clientPt);
        return true;
    }

    private static nint ResolveMouseTargetHwnd(nint rootHwnd, NativeMethods.POINT screenPt)
    {
        // First check for well-known hosted render/editor HWNDs (Chromium/Electron, Windows 11 Notepad RichEditD2DPT)
        // that may sit beneath wrapper/XAML sibling HWNDs in Z-order.
        nint preferredHost = 0;
        NativeMethods.EnumChildWindows(rootHwnd, (child, _) =>
        {
            if (!NativeMethods.IsWindowVisible(child))
            {
                return true;
            }

            string cls = NativeMethods.GetWindowClassName(child);
            if ((string.Equals(cls, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(cls, "RichEditD2DPT", StringComparison.OrdinalIgnoreCase)) &&
                NativeMethods.GetWindowRect(child, out var r) &&
                screenPt.X >= r.Left && screenPt.X < r.Right &&
                screenPt.Y >= r.Top && screenPt.Y < r.Bottom)
            {
                preferredHost = child;
                return false;
            }

            return true;
        }, 0);

        if (preferredHost != 0)
        {
            return preferredHost;
        }

        // Otherwise walk down the child hierarchy using Windows' native Z-order hit-test (ChildWindowFromPointEx).
        nint current = rootHwnd;
        const uint flags = NativeMethods.CWP_SKIPINVISIBLE | NativeMethods.CWP_SKIPDISABLED | NativeMethods.CWP_SKIPTRANSPARENT;
        for (int depth = 0; depth < 16; depth++)
        {
            var pt = screenPt;
            if (!NativeMethods.ScreenToClient(current, ref pt))
            {
                break;
            }

            nint next = NativeMethods.ChildWindowFromPointEx(current, pt, flags);
            if (next == 0 || next == current)
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static nint ResolveKeyboardTargetHwnd(nint rootHwnd, nint preferredChildHwnd)
    {
        if (preferredChildHwnd != 0 && NativeMethods.IsWindow(preferredChildHwnd))
        {
            return preferredChildHwnd;
        }

        if (rootHwnd == 0 || !NativeMethods.IsWindow(rootHwnd))
        {
            return 0;
        }

        nint preferred = 0;
        NativeMethods.EnumChildWindows(rootHwnd, (child, _) =>
        {
            if (!NativeMethods.IsWindowVisible(child))
            {
                return true;
            }

            string cls = NativeMethods.GetWindowClassName(child);
            if (string.Equals(cls, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase) ||
                cls.Contains("EDIT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cls, "Scintilla", StringComparison.OrdinalIgnoreCase))
            {
                preferred = child;
                return false;
            }

            return true;
        }, 0);

        return preferred != 0 ? preferred : rootHwnd;
    }

    private static nint PackPoint(int x, int y)
    {
        int packed = (y << 16) | (x & 0xFFFF);
        return packed;
    }
}
