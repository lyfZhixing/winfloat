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

        // Send a preceding WM_MOUSEMOVE so hover-sensitive controls (e.g. video play/pause) register the position first.
        if (isDown)
        {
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
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_KEYDOWN, wParam, lParam);
    }

    public static bool ForwardKeyUp(nint rootTargetHwnd, nint wParam, nint lParam, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_KEYUP, wParam, lParam);
    }

    public static bool ForwardChar(nint rootTargetHwnd, char ch, nint lParam = 1, nint preferredChildHwnd = 0)
    {
        nint inputHwnd = ResolveKeyboardTargetHwnd(rootTargetHwnd, preferredChildHwnd);
        if (inputHwnd == 0) return false;
        return NativeMethods.PostMessageW(inputHwnd, NativeMethods.WM_CHAR, ch, lParam);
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
        nint chromeRender = 0;
        nint deepestHit = 0;

        NativeMethods.EnumChildWindows(rootHwnd, (child, _) =>
        {
            if (!NativeMethods.IsWindowVisible(child))
            {
                return true;
            }

            string cls = NativeMethods.GetWindowClassName(child);
            if (string.Equals(cls, "Chrome_RenderWidgetHostHWND", StringComparison.OrdinalIgnoreCase))
            {
                chromeRender = child;
                return false;
            }

            if (NativeMethods.GetWindowRect(child, out var r) &&
                screenPt.X >= r.Left && screenPt.X < r.Right &&
                screenPt.Y >= r.Top && screenPt.Y < r.Bottom)
            {
                deepestHit = child;
            }

            return true;
        }, 0);

        if (chromeRender != 0) return chromeRender;
        return deepestHit != 0 ? deepestHit : rootHwnd;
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
