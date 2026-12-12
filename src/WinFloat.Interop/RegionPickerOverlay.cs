using System.Runtime.InteropServices;
using WinFloat.Core.Models;
using WinFloat.Core.Services;

namespace WinFloat.Interop;

/// <summary>
/// Zero-lag full-virtual-screen Win32 overlay for selecting a window (click) or region (drag).
/// Uses a hardware-composited LWA_ALPHA dim backdrop, SetWindowRgn cutout, four 2px border strips,
/// and a single startup snapshot of top-level windows so mouse movement never enumerates windows
/// or uploads megabyte bitmaps.
/// </summary>
public sealed class RegionPickerOverlay
{
    private const string BackdropClassName = "WinFloat.PickerBackdrop";
    private const string BorderClassName = "WinFloat.PickerBorder";
    private const int ClickThresholdPx = 8;
    private const int MinRegionSizePx = 40;
    private const int BorderThicknessPx = 3;
    private const byte DimAlpha = 115; // ~0.45 opacity for clear cutout contrast on dark and light themes

    // Win32 COLORREF is 0x00BBGGRR -> #0078D4 (Windows accent blue).
    private const uint AccentColorRef = 0x00D47800;

    private readonly object _sync = new();
    private bool _isActive;

    public Task<SelectionResult?> PickAsync()
    {
        lock (_sync)
        {
            if (_isActive)
            {
                return Task.FromResult<SelectionResult?>(null);
            }

            _isActive = true;
        }

        var tcs = new TaskCompletionSource<SelectionResult?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                var result = RunOverlayLoop();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                AppLog.Error("RegionPickerOverlay loop failed", ex);
                tcs.TrySetResult(null);
            }
            finally
            {
                lock (_sync)
                {
                    _isActive = false;
                }
            }
        })
        {
            Name = "WinFloat.RegionPicker",
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static SelectionResult? RunOverlayLoop()
    {
        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (vw <= 0 || vh <= 0)
        {
            return null;
        }

        // Snapshot all valid top-level windows ONCE before showing overlay (instant hit-testing during drag/hover).
        var cachedWindows = WindowEnumerator.EnumerateCandidates(maxCount: 64);

        nint hInstance = NativeMethods.GetModuleHandle(null);
        nint crossCursor = NativeMethods.LoadCursorW(0, NativeMethods.IDC_CROSS);
        nint dimBrush = NativeMethods.CreateSolidBrush(0x00000000);
        nint accentBrush = NativeMethods.CreateSolidBrush(AccentColorRef);

        var state = new OverlaySessionState(vx, vy, vw, vh, cachedWindows, crossCursor);
        NativeMethods.WndProcDelegate backdropProc = state.WndProc;
        NativeMethods.WndProcDelegate borderProc = (h, m, w, l) => NativeMethods.DefWindowProcW(h, m, w, l);

        var backdropClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(backdropProc),
            hInstance = hInstance,
            hCursor = crossCursor,
            hbrBackground = dimBrush,
            lpszClassName = BackdropClassName
        };

        var borderClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(borderProc),
            hInstance = hInstance,
            hCursor = crossCursor,
            hbrBackground = accentBrush,
            lpszClassName = BorderClassName
        };

        NativeMethods.RegisterClassExW(ref backdropClass);
        NativeMethods.RegisterClassExW(ref borderClass);

        nint backdropHwnd = NativeMethods.CreateWindowExW(
            NativeMethods.WS_EX_TOPMOST_U | NativeMethods.WS_EX_TOOLWINDOW_U | NativeMethods.WS_EX_LAYERED_U,
            BackdropClassName,
            "WinFloatPickerBackdrop",
            NativeMethods.WS_POPUP,
            vx,
            vy,
            vw,
            vh,
            0,
            0,
            hInstance,
            0);

        if (backdropHwnd == 0)
        {
            AppLog.Error($"RegionPickerOverlay CreateWindowExW failed (err={Marshal.GetLastWin32Error()})");
            NativeMethods.DeleteObject(dimBrush);
            NativeMethods.DeleteObject(accentBrush);
            NativeMethods.UnregisterClassW(BackdropClassName, hInstance);
            NativeMethods.UnregisterClassW(BorderClassName, hInstance);
            return null;
        }

        state.BackdropHwnd = backdropHwnd;
        NativeMethods.SetLayeredWindowAttributes(backdropHwnd, 0, DimAlpha, NativeMethods.LWA_ALPHA);

        // Create 4 thin non-interactive topmost border strip windows for crisp, zero-copy highlight outlines.
        uint borderExStyle = NativeMethods.WS_EX_TOPMOST_U | NativeMethods.WS_EX_TOOLWINDOW_U |
                             NativeMethods.WS_EX_TRANSPARENT_U | NativeMethods.WS_EX_NOACTIVATE_U;
        for (int i = 0; i < 4; i++)
        {
            nint strip = NativeMethods.CreateWindowExW(
                borderExStyle,
                BorderClassName,
                string.Empty,
                NativeMethods.WS_POPUP,
                0,
                0,
                0,
                0,
                0,
                0,
                hInstance,
                0);
            state.BorderHwnds[i] = strip;
        }

        AppLog.Info($"RegionPickerOverlay opened hwnd=0x{backdropHwnd:X}, rect={vx},{vy},{vw}x{vh}, cachedWindows={cachedWindows.Count}");

        NativeMethods.ShowWindow(backdropHwnd, NativeMethods.SW_SHOW);
        NativeMethods.SetForegroundWindow(backdropHwnd);
        NativeMethods.SetCapture(backdropHwnd);
        if (crossCursor != 0)
        {
            NativeMethods.SetCursor(crossCursor);
        }

        if (NativeMethods.GetCursorPos(out var initialPt))
        {
            state.HandleHover(initialPt);
        }

        while (NativeMethods.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessageW(ref msg);
        }

        NativeMethods.ReleaseCapture();

        for (int i = 0; i < 4; i++)
        {
            if (state.BorderHwnds[i] != 0)
            {
                NativeMethods.DestroyWindow(state.BorderHwnds[i]);
                state.BorderHwnds[i] = 0;
            }
        }

        NativeMethods.DestroyWindow(backdropHwnd);
        NativeMethods.DeleteObject(dimBrush);
        NativeMethods.DeleteObject(accentBrush);
        NativeMethods.UnregisterClassW(BackdropClassName, hInstance);
        NativeMethods.UnregisterClassW(BorderClassName, hInstance);

        GC.KeepAlive(backdropProc);
        GC.KeepAlive(borderProc);
        return state.Result;
    }

    private sealed class OverlaySessionState
    {
        private readonly int _vx;
        private readonly int _vy;
        private readonly int _vw;
        private readonly int _vh;
        private readonly List<WindowCandidate> _windows;
        private readonly nint _crossCursor;

        private WindowCandidate? _hovered;
        private bool _isDragging;
        private NativeMethods.POINT _dragStart;
        private NativeMethods.POINT _dragCurrent;
        private bool _hasCutout;

        public nint BackdropHwnd { get; set; }
        public nint[] BorderHwnds { get; } = new nint[4]; // Top, Bottom, Left, Right
        public SelectionResult? Result { get; private set; }

        public OverlaySessionState(int vx, int vy, int vw, int vh, List<WindowCandidate> windows, nint crossCursor)
        {
            _vx = vx;
            _vy = vy;
            _vw = vw;
            _vh = vh;
            _windows = windows;
            _crossCursor = crossCursor;
        }

        public nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
        {
            switch (msg)
            {
                case NativeMethods.WM_SETCURSOR:
                    NativeMethods.SetCursor(_crossCursor);
                    return 1;

                case NativeMethods.WM_KEYDOWN:
                    if ((int)wParam == NativeMethods.VK_ESCAPE)
                    {
                        Cancel();
                        return 0;
                    }
                    break;

                case NativeMethods.WM_RBUTTONUP:
                    Cancel();
                    return 0;

                case NativeMethods.WM_LBUTTONDOWN:
                    NativeMethods.SetCapture(hWnd);
                    if (NativeMethods.GetCursorPos(out var downPt))
                    {
                        _isDragging = true;
                        _dragStart = downPt;
                        _dragCurrent = downPt;
                    }
                    return 0;

                case NativeMethods.WM_MOUSEMOVE:
                    // Windows suppresses WM_SETCURSOR while SetCapture is active, so enforce crosshair here too.
                    if (_crossCursor != 0)
                    {
                        NativeMethods.SetCursor(_crossCursor);
                    }

                    if (NativeMethods.GetCursorPos(out var movePt))
                    {
                        if (_isDragging)
                        {
                            if (movePt.X != _dragCurrent.X || movePt.Y != _dragCurrent.Y)
                            {
                                _dragCurrent = movePt;
                                var sel = NormalizeRect(_dragStart, _dragCurrent);
                                if (sel.Width >= ClickThresholdPx || sel.Height >= ClickThresholdPx)
                                {
                                    UpdateCutout(sel);
                                    ShowBorderRect(sel);
                                }
                            }
                        }
                        else
                        {
                            HandleHover(movePt);
                        }
                    }
                    return 0;

                case NativeMethods.WM_LBUTTONUP:
                    if (_isDragging)
                    {
                        _isDragging = false;
                        if (NativeMethods.GetCursorPos(out var upPt))
                        {
                            _dragCurrent = upPt;
                        }

                        HandleSelectionRelease();
                    }
                    return 0;

                case NativeMethods.WM_DESTROY:
                    NativeMethods.PostQuitMessage(0);
                    return 0;
            }

            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        public void HandleHover(NativeMethods.POINT pt)
        {
            var hit = HitTest(pt);
            if (hit?.Hwnd == _hovered?.Hwnd)
            {
                return;
            }

            _hovered = hit;
            ClearCutout();

            if (hit.HasValue)
            {
                ShowBorderRect(hit.Value.Bounds);
            }
            else
            {
                HideBorderRect();
            }
        }

        private WindowCandidate? HitTest(NativeMethods.POINT pt)
        {
            foreach (var candidate in _windows)
            {
                var b = candidate.Bounds;
                if (pt.X >= b.Left && pt.X < b.Right && pt.Y >= b.Top && pt.Y < b.Bottom)
                {
                    return candidate;
                }
            }

            return null;
        }

        private void UpdateCutout(NativeMethods.RECT screenRect)
        {
            int lx = Math.Clamp(screenRect.Left - _vx, 0, _vw);
            int ly = Math.Clamp(screenRect.Top - _vy, 0, _vh);
            int rx = Math.Clamp(screenRect.Right - _vx, 0, _vw);
            int ry = Math.Clamp(screenRect.Bottom - _vy, 0, _vh);

            nint fullRgn = NativeMethods.CreateRectRgn(0, 0, _vw, _vh);
            nint holeRgn = NativeMethods.CreateRectRgn(lx, ly, rx, ry);
            NativeMethods.CombineRgn(fullRgn, fullRgn, holeRgn, NativeMethods.RGN_DIFF);
            NativeMethods.DeleteObject(holeRgn);

            // Windows takes ownership of fullRgn only when SetWindowRgn succeeds (non-zero).
            if (NativeMethods.SetWindowRgn(BackdropHwnd, fullRgn, true) == 0)
            {
                NativeMethods.DeleteObject(fullRgn);
                return;
            }

            _hasCutout = true;
        }

        private void ClearCutout()
        {
            if (!_hasCutout)
            {
                return;
            }

            NativeMethods.SetWindowRgn(BackdropHwnd, 0, true);
            _hasCutout = false;
        }

        private void ShowBorderRect(NativeMethods.RECT r)
        {
            int left = Math.Clamp(r.Left, _vx, _vx + _vw);
            int top = Math.Clamp(r.Top, _vy, _vy + _vh);
            int right = Math.Clamp(r.Right, _vx, _vx + _vw);
            int bottom = Math.Clamp(r.Bottom, _vy, _vy + _vh);
            int width = right - left;
            int height = bottom - top;

            if (width < 2 || height < 2)
            {
                HideBorderRect();
                return;
            }

            // Use HWND_TOPMOST (never SWP_NOZORDER) so the 4 strips always render ABOVE backdropHwnd.
            // Draw INSET inside the clamped rect so maximized windows always display all 4 visible edges.
            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            int t = Math.Min(BorderThicknessPx, Math.Min(width, height));

            // Top
            NativeMethods.SetWindowPos(BorderHwnds[0], NativeMethods.HWND_TOPMOST, left, top, width, t, flags);
            // Bottom
            NativeMethods.SetWindowPos(BorderHwnds[1], NativeMethods.HWND_TOPMOST, left, bottom - t, width, t, flags);
            // Left
            NativeMethods.SetWindowPos(BorderHwnds[2], NativeMethods.HWND_TOPMOST, left, top, t, height, flags);
            // Right
            NativeMethods.SetWindowPos(BorderHwnds[3], NativeMethods.HWND_TOPMOST, right - t, top, t, height, flags);

            for (int i = 0; i < 4; i++)
            {
                if (BorderHwnds[i] != 0)
                {
                    NativeMethods.InvalidateRect(BorderHwnds[i], 0, true);
                }
            }
        }

        private void HideBorderRect()
        {
            const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                               NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER |
                               NativeMethods.SWP_HIDEWINDOW;
            for (int i = 0; i < 4; i++)
            {
                if (BorderHwnds[i] != 0)
                {
                    NativeMethods.SetWindowPos(BorderHwnds[i], 0, 0, 0, 0, 0, flags);
                }
            }
        }

        private void HandleSelectionRelease()
        {
            int dx = Math.Abs(_dragCurrent.X - _dragStart.X);
            int dy = Math.Abs(_dragCurrent.Y - _dragStart.Y);

            // Click -> Window capture mode.
            if (dx < ClickThresholdPx && dy < ClickThresholdPx)
            {
                var target = HitTest(_dragCurrent) ?? _hovered;
                if (target.HasValue)
                {
                    var w = target.Value;
                    Result = new SelectionResult(
                        w.Hwnd,
                        w.Title,
                        CaptureMode.Window,
                        NormalizedRect.Full,
                        w.Bounds.Width,
                        w.Bounds.Height);
                    NativeMethods.PostQuitMessage(0);
                }

                return;
            }

            // Drag too small -> reset and stay in picker mode.
            if (dx < MinRegionSizePx || dy < MinRegionSizePx)
            {
                ClearCutout();
                HandleHover(_dragCurrent);
                return;
            }

            var selRect = NormalizeRect(_dragStart, _dragCurrent);
            var center = new NativeMethods.POINT
            {
                X = (selRect.Left + selRect.Right) / 2,
                Y = (selRect.Top + selRect.Bottom) / 2
            };

            var host = HitTest(center);
            if (!host.HasValue)
            {
                ClearCutout();
                HandleHover(_dragCurrent);
                return;
            }

            var winRect = host.Value.Bounds;
            var clipped = Intersect(selRect, winRect);
            if (clipped.Width < MinRegionSizePx || clipped.Height < MinRegionSizePx ||
                winRect.Width <= 0 || winRect.Height <= 0)
            {
                ClearCutout();
                HandleHover(_dragCurrent);
                return;
            }

            var crop = new NormalizedRect(
                (clipped.Left - winRect.Left) / (double)winRect.Width,
                (clipped.Top - winRect.Top) / (double)winRect.Height,
                clipped.Width / (double)winRect.Width,
                clipped.Height / (double)winRect.Height).Clamp();

            Result = new SelectionResult(
                host.Value.Hwnd,
                host.Value.Title,
                CaptureMode.Region,
                crop,
                clipped.Width,
                clipped.Height);

            NativeMethods.PostQuitMessage(0);
        }

        private void Cancel()
        {
            Result = null;
            NativeMethods.PostQuitMessage(0);
        }

        private static NativeMethods.RECT NormalizeRect(NativeMethods.POINT a, NativeMethods.POINT b)
        {
            return new NativeMethods.RECT
            {
                Left = Math.Min(a.X, b.X),
                Top = Math.Min(a.Y, b.Y),
                Right = Math.Max(a.X, b.X),
                Bottom = Math.Max(a.Y, b.Y)
            };
        }

        private static NativeMethods.RECT Intersect(NativeMethods.RECT a, NativeMethods.RECT b)
        {
            int left = Math.Max(a.Left, b.Left);
            int top = Math.Max(a.Top, b.Top);
            int right = Math.Min(a.Right, b.Right);
            int bottom = Math.Min(a.Bottom, b.Bottom);

            if (right <= left || bottom <= top)
            {
                return new NativeMethods.RECT();
            }

            return new NativeMethods.RECT
            {
                Left = left,
                Top = top,
                Right = right,
                Bottom = bottom
            };
        }
    }
}
