using System.Runtime.InteropServices;
using WinFloat.Core.Models;
using WinFloat.Core.Services;

namespace WinFloat.Interop;

/// <summary>
/// Zero-lag full-virtual-screen Win32 overlay for selecting a window (instant click) or region (drag + interactive edit).
/// Uses a hardware-composited LWA_ALPHA dim backdrop, SetWindowRgn cutout, four 3px border strips,
/// 8 resize handles, a live dimension/aspect-ratio HUD badge, and a screenshot-style confirmation toolbar.
/// </summary>
public sealed class RegionPickerOverlay
{
    private const string BackdropClassName = "WinFloat.PickerBackdrop";
    private const string BorderClassName = "WinFloat.PickerBorder";
    private const string HudClassName = "WinFloat.PickerHud";
    private const int ClickThresholdPx = 8;
    private const int MinRegionSizePx = 40;
    private const int BorderThicknessPx = 3;
    private const int HandleSizePx = 8;
    private const int EdgeHitZonePx = 10;
    private const byte DimAlpha = 115; // ~0.45 opacity for clear cutout contrast on dark and light themes

    // Win32 COLORREF is 0x00BBGGRR
    private const uint AccentColorRef = 0x00D47800;      // #0078D4 (Windows accent blue)
    private const uint AccentHoverColorRef = 0x00E38B10; // lighter blue hover
    private const uint HudBgColorRef = 0x00242424;       // #242424 dark Fluent surface
    private const uint HudHoverBgColorRef = 0x003A3A3A;  // #3A3A3A button hover
    private const uint HudBorderColorRef = 0x004A4A4A;   // #4A4A4A subtle border
    private const uint WhiteColorRef = 0x00FFFFFF;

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
        var cursors = new PickerCursors(
            Cross: NativeMethods.LoadCursorW(0, NativeMethods.IDC_CROSS),
            Arrow: NativeMethods.LoadCursorW(0, NativeMethods.IDC_ARROW),
            Hand: NativeMethods.LoadCursorW(0, NativeMethods.IDC_HAND),
            SizeAll: NativeMethods.LoadCursorW(0, NativeMethods.IDC_SIZEALL),
            SizeWE: NativeMethods.LoadCursorW(0, NativeMethods.IDC_SIZEWE),
            SizeNS: NativeMethods.LoadCursorW(0, NativeMethods.IDC_SIZENS),
            SizeNWSE: NativeMethods.LoadCursorW(0, NativeMethods.IDC_SIZENWSE),
            SizeNESW: NativeMethods.LoadCursorW(0, NativeMethods.IDC_SIZENESW));

        nint dimBrush = NativeMethods.CreateSolidBrush(0x00000000);
        nint accentBrush = NativeMethods.CreateSolidBrush(AccentColorRef);
        nint accentHoverBrush = NativeMethods.CreateSolidBrush(AccentHoverColorRef);
        nint hudBgBrush = NativeMethods.CreateSolidBrush(HudBgColorRef);
        nint hudHoverBrush = NativeMethods.CreateSolidBrush(HudHoverBgColorRef);
        nint hudBorderBrush = NativeMethods.CreateSolidBrush(HudBorderColorRef);

        var state = new OverlaySessionState(
            vx, vy, vw, vh, cachedWindows, cursors,
            accentBrush, accentHoverBrush, hudBgBrush, hudHoverBrush, hudBorderBrush);

        NativeMethods.WndProcDelegate backdropProc = state.BackdropWndProc;
        NativeMethods.WndProcDelegate borderProc = (h, m, w, l) => NativeMethods.DefWindowProcW(h, m, w, l);
        NativeMethods.WndProcDelegate hudProc = state.HudWndProc;

        var backdropClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(backdropProc),
            hInstance = hInstance,
            hCursor = cursors.Cross,
            hbrBackground = dimBrush,
            lpszClassName = BackdropClassName
        };

        var borderClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(borderProc),
            hInstance = hInstance,
            hCursor = cursors.Cross,
            hbrBackground = accentBrush,
            lpszClassName = BorderClassName
        };

        var hudClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            style = NativeMethods.CS_HREDRAW | NativeMethods.CS_VREDRAW,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(hudProc),
            hInstance = hInstance,
            hCursor = cursors.Arrow,
            hbrBackground = hudBgBrush,
            lpszClassName = HudClassName
        };

        NativeMethods.RegisterClassExW(ref backdropClass);
        NativeMethods.RegisterClassExW(ref borderClass);
        NativeMethods.RegisterClassExW(ref hudClass);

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
            CleanupGdiAndClasses();
            return null;
        }

        state.BackdropHwnd = backdropHwnd;
        NativeMethods.SetLayeredWindowAttributes(backdropHwnd, 0, DimAlpha, NativeMethods.LWA_ALPHA);

        // 1/255 alpha shield placed over the cutout hole during edit mode: visually 100% transparent,
        // yet solid to Win32 hit-testing so clicks inside the candidate region never penetrate to the
        // underlying app and instead smoothly drag/move the candidate selection.
        nint shieldHwnd = NativeMethods.CreateWindowExW(
            NativeMethods.WS_EX_TOPMOST_U | NativeMethods.WS_EX_TOOLWINDOW_U |
            NativeMethods.WS_EX_LAYERED_U | NativeMethods.WS_EX_NOACTIVATE_U,
            BackdropClassName,
            "WinFloatPickerShield",
            NativeMethods.WS_POPUP,
            0, 0, 0, 0, 0, 0, hInstance, 0);
        if (shieldHwnd != 0)
        {
            NativeMethods.SetLayeredWindowAttributes(shieldHwnd, 0, 1, NativeMethods.LWA_ALPHA);
            state.SelectionShieldHwnd = shieldHwnd;
        }

        uint overlayExStyle = NativeMethods.WS_EX_TOPMOST_U | NativeMethods.WS_EX_TOOLWINDOW_U |
                              NativeMethods.WS_EX_TRANSPARENT_U | NativeMethods.WS_EX_NOACTIVATE_U;

        // 4 border strips
        for (int i = 0; i < 4; i++)
        {
            state.BorderHwnds[i] = NativeMethods.CreateWindowExW(
                overlayExStyle, BorderClassName, string.Empty, NativeMethods.WS_POPUP,
                0, 0, 0, 0, 0, 0, hInstance, 0);
        }

        // 8 resize handle dots (4 corners + 4 edge midpoints)
        for (int i = 0; i < 8; i++)
        {
            state.HandleHwnds[i] = NativeMethods.CreateWindowExW(
                overlayExStyle, BorderClassName, string.Empty, NativeMethods.WS_POPUP,
                0, 0, 0, 0, 0, 0, hInstance, 0);
        }

        // Live dimension/aspect-ratio info badge + floating edit action toolbar
        state.InfoHudHwnd = NativeMethods.CreateWindowExW(
            overlayExStyle, HudClassName, "WinFloatPickerInfo", NativeMethods.WS_POPUP,
            0, 0, 0, 0, 0, 0, hInstance, 0);
        state.ToolbarHudHwnd = NativeMethods.CreateWindowExW(
            overlayExStyle, HudClassName, "WinFloatPickerToolbar", NativeMethods.WS_POPUP,
            0, 0, 0, 0, 0, 0, hInstance, 0);

        AppLog.Info($"RegionPickerOverlay opened hwnd=0x{backdropHwnd:X}, rect={vx},{vy},{vw}x{vh}, cachedWindows={cachedWindows.Count}");

        NativeMethods.ShowWindow(backdropHwnd, NativeMethods.SW_SHOW);
        NativeMethods.SetForegroundWindow(backdropHwnd);
        NativeMethods.SetCapture(backdropHwnd);
        if (cursors.Cross != 0)
        {
            NativeMethods.SetCursor(cursors.Cross);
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

        DestroyIfValid(state.InfoHudHwnd);
        DestroyIfValid(state.ToolbarHudHwnd);
        for (int i = 0; i < 8; i++) DestroyIfValid(state.HandleHwnds[i]);
        for (int i = 0; i < 4; i++) DestroyIfValid(state.BorderHwnds[i]);
        DestroyIfValid(state.SelectionShieldHwnd);
        DestroyIfValid(backdropHwnd);

        CleanupGdiAndClasses();
        GC.KeepAlive(backdropProc);
        GC.KeepAlive(borderProc);
        GC.KeepAlive(hudProc);
        return state.Result;

        void CleanupGdiAndClasses()
        {
            state.DisposeGdiResources();
            NativeMethods.DeleteObject(dimBrush);
            NativeMethods.DeleteObject(accentBrush);
            NativeMethods.DeleteObject(accentHoverBrush);
            NativeMethods.DeleteObject(hudBgBrush);
            NativeMethods.DeleteObject(hudHoverBrush);
            NativeMethods.DeleteObject(hudBorderBrush);
            NativeMethods.UnregisterClassW(BackdropClassName, hInstance);
            NativeMethods.UnregisterClassW(BorderClassName, hInstance);
            NativeMethods.UnregisterClassW(HudClassName, hInstance);
        }

        static void DestroyIfValid(nint hwnd)
        {
            if (hwnd != 0) NativeMethods.DestroyWindow(hwnd);
        }
    }

    private readonly record struct PickerCursors(
        nint Cross,
        nint Arrow,
        nint Hand,
        nint SizeAll,
        nint SizeWE,
        nint SizeNS,
        nint SizeNWSE,
        nint SizeNESW);

    private enum DragAction
    {
        None,
        NewSelection,
        MoveSelection,
        ResizeSelection
    }

    private sealed class OverlaySessionState
    {
        private const int Btn16x9 = 0;
        private const int BtnReselect = 1;
        private const int BtnCancel = 2;
        private const int BtnConfirm = 3;

        private readonly int _vx;
        private readonly int _vy;
        private readonly int _vw;
        private readonly int _vh;
        private readonly List<WindowCandidate> _windows;
        private readonly PickerCursors _cursors;
        private readonly nint _accentBrush;
        private readonly nint _accentHoverBrush;
        private readonly nint _hudBgBrush;
        private readonly nint _hudHoverBrush;
        private readonly nint _hudBorderBrush;

        // Per-monitor DPI-scaled UI metrics (updated dynamically to match the monitor under the selection)
        private double _dpiScale = 1.0;
        private nint _hudFont;
        private int _toolbarWidth = 254;
        private int _toolbarHeight = 34;
        private int _infoHudHeight = 26;
        private int _borderThickness = BorderThicknessPx;
        private int _handleSize = HandleSizePx;
        private int _edgeHitZone = EdgeHitZonePx;

        private WindowCandidate? _hovered;
        private DragAction _dragAction = DragAction.None;
        private int _resizeEdge;
        private NativeMethods.POINT _dragStart;
        private NativeMethods.POINT _dragCurrent;
        private NativeMethods.RECT _dragStartRect;
        private NativeMethods.RECT _editRect;
        private bool _isEditing;
        private bool _lock16x9;
        private bool _hasCutout;
        private string _infoText = string.Empty;

        // Toolbar geometry in screen coordinates + per-button local rects
        private NativeMethods.RECT _toolbarScreenRect;
        private readonly NativeMethods.RECT[] _toolbarButtonLocalRects = new NativeMethods.RECT[4];
        private int _hoveredButton = -1;

        // Double-click detection inside _editRect
        private long _lastInsideClickMs;
        private NativeMethods.POINT _lastInsideClickPt;

        public nint BackdropHwnd { get; set; }
        public nint SelectionShieldHwnd { get; set; }
        public nint[] BorderHwnds { get; } = new nint[4]; // Top, Bottom, Left, Right
        public nint[] HandleHwnds { get; } = new nint[8]; // TL, T, TR, R, BR, B, BL, L
        public nint InfoHudHwnd { get; set; }
        public nint ToolbarHudHwnd { get; set; }
        public SelectionResult? Result { get; private set; }

        public OverlaySessionState(
            int vx, int vy, int vw, int vh,
            List<WindowCandidate> windows,
            PickerCursors cursors,
            nint accentBrush,
            nint accentHoverBrush,
            nint hudBgBrush,
            nint hudHoverBrush,
            nint hudBorderBrush)
        {
            _vx = vx;
            _vy = vy;
            _vw = vw;
            _vh = vh;
            _windows = windows;
            _cursors = cursors;
            _accentBrush = accentBrush;
            _accentHoverBrush = accentHoverBrush;
            _hudBgBrush = hudBgBrush;
            _hudHoverBrush = hudHoverBrush;
            _hudBorderBrush = hudBorderBrush;

            double initialScale = NativeMethods.GetCursorPos(out var pt)
                ? NativeMethods.GetDpiScaleForPoint(pt)
                : NativeMethods.GetDpiScaleForWindow(0);
            ApplyDpiScale(initialScale, force: true);
        }

        public void DisposeGdiResources()
        {
            if (_hudFont != 0)
            {
                NativeMethods.DeleteObject(_hudFont);
                _hudFont = 0;
            }
        }

        private int Scale(int basePx) => Math.Max(1, (int)Math.Round(basePx * _dpiScale));

        private void UpdateDpiScaleForRect(NativeMethods.RECT r)
        {
            var center = new NativeMethods.POINT
            {
                X = (r.Left + r.Right) / 2,
                Y = (r.Top + r.Bottom) / 2
            };
            ApplyDpiScale(NativeMethods.GetDpiScaleForPoint(center), force: false);
        }

        private void ApplyDpiScale(double scale, bool force)
        {
            double clamped = Math.Clamp(scale, 1.0, 4.0);
            if (!force && Math.Abs(clamped - _dpiScale) < 0.01)
            {
                return;
            }

            _dpiScale = clamped;
            if (_hudFont != 0)
            {
                NativeMethods.DeleteObject(_hudFont);
            }

            int fontHeight = -Math.Max(13, (int)Math.Round(13.0 * _dpiScale));
            _hudFont = NativeMethods.CreateFontW(fontHeight, 0, 0, 0, 600, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");

            _borderThickness = Math.Max(BorderThicknessPx, Scale(BorderThicknessPx));
            _handleSize = Math.Max(HandleSizePx, Scale(HandleSizePx));
            _edgeHitZone = Math.Max(EdgeHitZonePx, Scale(EdgeHitZonePx));
            _infoHudHeight = Scale(26);
            _toolbarHeight = Scale(34);

            int pad = Scale(4);
            int gap = Scale(4);
            int w0 = Scale(58);
            int w1 = Scale(52);
            int w2 = Scale(52);
            int w3 = Scale(72);
            int btnTop = pad;
            int btnBottom = _toolbarHeight - pad;

            int x0 = pad;
            int x1 = x0 + w0 + gap;
            int x2 = x1 + w1 + gap;
            int x3 = x2 + w2 + gap;
            _toolbarWidth = x3 + w3 + pad;

            // 4 buttons in toolbar: [16:9] [重选] [取消] [✓ 确认]
            _toolbarButtonLocalRects[Btn16x9] = new NativeMethods.RECT { Left = x0, Top = btnTop, Right = x0 + w0, Bottom = btnBottom };
            _toolbarButtonLocalRects[BtnReselect] = new NativeMethods.RECT { Left = x1, Top = btnTop, Right = x1 + w1, Bottom = btnBottom };
            _toolbarButtonLocalRects[BtnCancel] = new NativeMethods.RECT { Left = x2, Top = btnTop, Right = x2 + w2, Bottom = btnBottom };
            _toolbarButtonLocalRects[BtnConfirm] = new NativeMethods.RECT { Left = x3, Top = btnTop, Right = x3 + w3, Bottom = btnBottom };
        }

        public nint BackdropWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
        {
            switch (msg)
            {
                case NativeMethods.WM_SETCURSOR:
                    ApplyCursorForCurrentState();
                    return 1;

                case NativeMethods.WM_KEYDOWN:
                    return HandleKeyDown((int)wParam);

                case NativeMethods.WM_RBUTTONUP:
                    if (_isEditing)
                    {
                        ResetToHoverMode();
                    }
                    else
                    {
                        Cancel();
                    }
                    return 0;

                case NativeMethods.WM_LBUTTONDOWN:
                    NativeMethods.SetCapture(BackdropHwnd);
                    if (NativeMethods.GetCursorPos(out var downPt))
                    {
                        HandleLeftButtonDown(downPt);
                    }
                    return 0;

                case NativeMethods.WM_MOUSEMOVE:
                    if (NativeMethods.GetCursorPos(out var movePt))
                    {
                        HandleMouseMove(movePt);
                    }
                    return 0;

                case NativeMethods.WM_LBUTTONUP:
                    if (_dragAction != DragAction.None)
                    {
                        if (NativeMethods.GetCursorPos(out var upPt))
                        {
                            _dragCurrent = upPt;
                        }

                        HandleLeftButtonUp();
                    }
                    return 0;

                case NativeMethods.WM_DESTROY:
                    if (hWnd == BackdropHwnd)
                    {
                        NativeMethods.PostQuitMessage(0);
                    }
                    return 0;
            }

            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        public nint HudWndProc(nint hWnd, uint msg, nint wParam, nint lParam)
        {
            if (msg == NativeMethods.WM_PAINT)
            {
                nint hdc = NativeMethods.BeginPaint(hWnd, out var ps);
                try
                {
                    if (hWnd == InfoHudHwnd)
                    {
                        PaintInfoHud(hdc, ps.rcPaint);
                    }
                    else if (hWnd == ToolbarHudHwnd)
                    {
                        PaintToolbarHud(hdc, ps.rcPaint);
                    }
                }
                finally
                {
                    NativeMethods.EndPaint(hWnd, ref ps);
                }

                return 0;
            }

            return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
        }

        private nint HandleKeyDown(int vk)
        {
            if (vk == NativeMethods.VK_ESCAPE)
            {
                Cancel();
                return 0;
            }

            if (!_isEditing)
            {
                return 0;
            }

            if (vk == NativeMethods.VK_RETURN)
            {
                ConfirmEditSelection();
                return 0;
            }

            bool shiftDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_SHIFT) & 0x8000) != 0;
            int step = 1;
            var r = _editRect;
            bool changed = false;

            switch (vk)
            {
                case NativeMethods.VK_LEFT:
                    if (shiftDown) { r.Right = Math.Max(r.Left + MinRegionSizePx, r.Right - step); }
                    else { r.Left -= step; r.Right -= step; }
                    changed = true;
                    break;
                case NativeMethods.VK_RIGHT:
                    if (shiftDown) { r.Right += step; }
                    else { r.Left += step; r.Right += step; }
                    changed = true;
                    break;
                case NativeMethods.VK_UP:
                    if (shiftDown) { r.Bottom = Math.Max(r.Top + MinRegionSizePx, r.Bottom - step); }
                    else { r.Top -= step; r.Bottom -= step; }
                    changed = true;
                    break;
                case NativeMethods.VK_DOWN:
                    if (shiftDown) { r.Bottom += step; }
                    else { r.Top += step; r.Bottom += step; }
                    changed = true;
                    break;
            }

            if (changed)
            {
                if (shiftDown && _lock16x9)
                {
                    r = Enforce16x9(r, vk is NativeMethods.VK_LEFT or NativeMethods.VK_RIGHT ? AspectRatioSizer.WMSZ_RIGHT : AspectRatioSizer.WMSZ_BOTTOM);
                }

                _editRect = ClampToVirtualScreen(r);
                RenderEditSelection();
            }

            return 0;
        }

        private void HandleLeftButtonDown(NativeMethods.POINT pt)
        {
            _dragStart = pt;
            _dragCurrent = pt;

            if (_isEditing)
            {
                int btn = HitTestToolbarButton(pt);
                if (btn >= 0)
                {
                    ExecuteToolbarButton(btn);
                    return;
                }

                int edge = HitTestEditEdge(pt, _editRect);
                if (edge != 0)
                {
                    _dragAction = DragAction.ResizeSelection;
                    _resizeEdge = edge;
                    _dragStartRect = _editRect;
                    return;
                }

                if (PointInRect(pt, _editRect))
                {
                    long now = Environment.TickCount64;
                    if (now - _lastInsideClickMs <= 350 &&
                        Math.Abs(pt.X - _lastInsideClickPt.X) <= 6 &&
                        Math.Abs(pt.Y - _lastInsideClickPt.Y) <= 6)
                    {
                        ConfirmEditSelection();
                        return;
                    }

                    _lastInsideClickMs = now;
                    _lastInsideClickPt = pt;
                    _dragAction = DragAction.MoveSelection;
                    _dragStartRect = _editRect;
                    return;
                }

                // Dragging outside the current edit rect starts a brand-new selection.
                _isEditing = false;
                HideHandlesAndToolbar();
            }

            _dragAction = DragAction.NewSelection;
        }

        private void HandleMouseMove(NativeMethods.POINT pt)
        {
            if (_dragAction == DragAction.NewSelection)
            {
                SetCursorSafe(_cursors.Cross);
                if (pt.X != _dragCurrent.X || pt.Y != _dragCurrent.Y)
                {
                    _dragCurrent = pt;
                    var sel = NormalizeRect(_dragStart, _dragCurrent);
                    if (sel.Width >= ClickThresholdPx || sel.Height >= ClickThresholdPx)
                    {
                        if (_lock16x9)
                        {
                            sel = Enforce16x9(sel, AspectRatioSizer.WMSZ_BOTTOMRIGHT);
                        }

                        UpdateCutout(sel);
                        ShowBorderRect(sel);
                        ShowInfoHud(sel);
                    }
                }
                return;
            }

            if (_dragAction == DragAction.MoveSelection)
            {
                SetCursorSafe(_cursors.SizeAll);
                int dx = pt.X - _dragStart.X;
                int dy = pt.Y - _dragStart.Y;
                int w = _dragStartRect.Width;
                int h = _dragStartRect.Height;
                int left = Math.Clamp(_dragStartRect.Left + dx, _vx, _vx + _vw - w);
                int top = Math.Clamp(_dragStartRect.Top + dy, _vy, _vy + _vh - h);
                _editRect = new NativeMethods.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
                RenderEditSelection();
                return;
            }

            if (_dragAction == DragAction.ResizeSelection)
            {
                SetCursorForEdge(_resizeEdge);
                int dx = pt.X - _dragStart.X;
                int dy = pt.Y - _dragStart.Y;
                var r = _dragStartRect;

                switch (_resizeEdge)
                {
                    case AspectRatioSizer.WMSZ_LEFT: r.Left = Math.Min(r.Right - MinRegionSizePx, r.Left + dx); break;
                    case AspectRatioSizer.WMSZ_RIGHT: r.Right = Math.Max(r.Left + MinRegionSizePx, r.Right + dx); break;
                    case AspectRatioSizer.WMSZ_TOP: r.Top = Math.Min(r.Bottom - MinRegionSizePx, r.Top + dy); break;
                    case AspectRatioSizer.WMSZ_BOTTOM: r.Bottom = Math.Max(r.Top + MinRegionSizePx, r.Bottom + dy); break;
                    case AspectRatioSizer.WMSZ_TOPLEFT:
                        r.Left = Math.Min(r.Right - MinRegionSizePx, r.Left + dx);
                        r.Top = Math.Min(r.Bottom - MinRegionSizePx, r.Top + dy);
                        break;
                    case AspectRatioSizer.WMSZ_TOPRIGHT:
                        r.Right = Math.Max(r.Left + MinRegionSizePx, r.Right + dx);
                        r.Top = Math.Min(r.Bottom - MinRegionSizePx, r.Top + dy);
                        break;
                    case AspectRatioSizer.WMSZ_BOTTOMLEFT:
                        r.Left = Math.Min(r.Right - MinRegionSizePx, r.Left + dx);
                        r.Bottom = Math.Max(r.Top + MinRegionSizePx, r.Bottom + dy);
                        break;
                    case AspectRatioSizer.WMSZ_BOTTOMRIGHT:
                        r.Right = Math.Max(r.Left + MinRegionSizePx, r.Right + dx);
                        r.Bottom = Math.Max(r.Top + MinRegionSizePx, r.Bottom + dy);
                        break;
                }

                if (_lock16x9)
                {
                    r = Enforce16x9(r, _resizeEdge);
                }

                _editRect = ClampToVirtualScreen(r);
                RenderEditSelection();
                return;
            }

            if (_isEditing)
            {
                int btn = HitTestToolbarButton(pt);
                if (btn != _hoveredButton)
                {
                    _hoveredButton = btn;
                    if (ToolbarHudHwnd != 0)
                    {
                        NativeMethods.InvalidateRect(ToolbarHudHwnd, 0, true);
                    }
                }

                if (btn >= 0)
                {
                    SetCursorSafe(_cursors.Hand);
                }
                else
                {
                    int edge = HitTestEditEdge(pt, _editRect);
                    if (edge != 0)
                    {
                        SetCursorForEdge(edge);
                    }
                    else if (PointInRect(pt, _editRect))
                    {
                        SetCursorSafe(_cursors.SizeAll);
                    }
                    else
                    {
                        SetCursorSafe(_cursors.Cross);
                    }
                }
                return;
            }

            SetCursorSafe(_cursors.Cross);
            HandleHover(pt);
        }

        private void HandleLeftButtonUp()
        {
            var finishedAction = _dragAction;
            _dragAction = DragAction.None;
            _resizeEdge = 0;

            if (finishedAction is DragAction.MoveSelection or DragAction.ResizeSelection)
            {
                return;
            }

            int dx = Math.Abs(_dragCurrent.X - _dragStart.X);
            int dy = Math.Abs(_dragCurrent.Y - _dragStart.Y);

            // Instant click -> Window capture mode (zero extra confirmation clicks!).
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

            // Drag too small -> reset back to hover mode.
            if (dx < MinRegionSizePx || dy < MinRegionSizePx)
            {
                ResetToHoverMode();
                return;
            }

            var selRect = NormalizeRect(_dragStart, _dragCurrent);
            if (_lock16x9)
            {
                selRect = Enforce16x9(selRect, AspectRatioSizer.WMSZ_BOTTOMRIGHT);
            }

            // Enter interactive Edit Mode so the user can fine-tune edges, move, or snap to 16:9!
            _editRect = ClampToVirtualScreen(selRect);
            _isEditing = true;
            _hoveredButton = -1;
            RenderEditSelection();
        }

        private void ExecuteToolbarButton(int btn)
        {
            switch (btn)
            {
                case Btn16x9:
                    _lock16x9 = !_lock16x9;
                    if (_lock16x9)
                    {
                        _editRect = ClampToVirtualScreen(SnapRectTo16x9Centered(_editRect));
                    }
                    RenderEditSelection();
                    break;

                case BtnReselect:
                    ResetToHoverMode();
                    break;

                case BtnCancel:
                    Cancel();
                    break;

                case BtnConfirm:
                    ConfirmEditSelection();
                    break;
            }
        }

        private void ConfirmEditSelection()
        {
            var selRect = _editRect;
            if (selRect.Width < MinRegionSizePx || selRect.Height < MinRegionSizePx)
            {
                ResetToHoverMode();
                return;
            }

            var center = new NativeMethods.POINT
            {
                X = (selRect.Left + selRect.Right) / 2,
                Y = (selRect.Top + selRect.Bottom) / 2
            };

            var host = HitTest(center);
            if (!host.HasValue)
            {
                // Fallback: find the candidate with largest intersection area with selRect.
                int bestArea = 0;
                foreach (var candidate in _windows)
                {
                    var inter = Intersect(selRect, candidate.Bounds);
                    int area = inter.Width * inter.Height;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        host = candidate;
                    }
                }
            }

            if (!host.HasValue)
            {
                ResetToHoverMode();
                return;
            }

            var winRect = host.Value.Bounds;
            var clipped = Intersect(selRect, winRect);
            if (clipped.Width < MinRegionSizePx || clipped.Height < MinRegionSizePx ||
                winRect.Width <= 0 || winRect.Height <= 0)
            {
                ResetToHoverMode();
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

        private void ResetToHoverMode()
        {
            _isEditing = false;
            _dragAction = DragAction.None;
            _hoveredButton = -1;
            HideHandlesAndToolbar();
            HideWindow(InfoHudHwnd);
            ClearCutout();
            _hovered = null;
            if (NativeMethods.GetCursorPos(out var pt))
            {
                HandleHover(pt);
            }
        }

        private void RenderEditSelection()
        {
            UpdateCutout(_editRect);
            ShowBorderRect(_editRect);
            ShowHandles(_editRect);
            ShowInfoHud(_editRect);
            ShowToolbarHud(_editRect);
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
            HideHandlesAndToolbar();
            HideWindow(InfoHudHwnd);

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

            if (NativeMethods.SetWindowRgn(BackdropHwnd, fullRgn, true) == 0)
            {
                NativeMethods.DeleteObject(fullRgn);
                return;
            }

            if (SelectionShieldHwnd != 0 && rx > lx && ry > ly)
            {
                NativeMethods.SetWindowPos(
                    SelectionShieldHwnd,
                    NativeMethods.HWND_TOPMOST,
                    _vx + lx,
                    _vy + ly,
                    rx - lx,
                    ry - ly,
                    NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            }

            _hasCutout = true;
        }

        private void ClearCutout()
        {
            if (!_hasCutout)
            {
                return;
            }

            HideWindow(SelectionShieldHwnd);
            NativeMethods.SetWindowRgn(BackdropHwnd, 0, true);
            _hasCutout = false;
        }

        private void ShowBorderRect(NativeMethods.RECT r)
        {
            UpdateDpiScaleForRect(r);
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

            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            int t = Math.Min(_borderThickness, Math.Min(width, height));

            NativeMethods.SetWindowPos(BorderHwnds[0], NativeMethods.HWND_TOPMOST, left, top, width, t, flags);
            NativeMethods.SetWindowPos(BorderHwnds[1], NativeMethods.HWND_TOPMOST, left, bottom - t, width, t, flags);
            NativeMethods.SetWindowPos(BorderHwnds[2], NativeMethods.HWND_TOPMOST, left, top, t, height, flags);
            NativeMethods.SetWindowPos(BorderHwnds[3], NativeMethods.HWND_TOPMOST, right - t, top, t, height, flags);

            for (int i = 0; i < 4; i++)
            {
                if (BorderHwnds[i] != 0)
                {
                    NativeMethods.InvalidateRect(BorderHwnds[i], 0, true);
                }
            }
        }

        private void ShowHandles(NativeMethods.RECT r)
        {
            UpdateDpiScaleForRect(r);
            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            int handleSize = _handleSize;
            int half = handleSize / 2;
            int midX = (r.Left + r.Right) / 2;
            int midY = (r.Top + r.Bottom) / 2;

            (int x, int y)[] pts =
            [
                (r.Left, r.Top),
                (midX, r.Top),
                (r.Right, r.Top),
                (r.Right, midY),
                (r.Right, r.Bottom),
                (midX, r.Bottom),
                (r.Left, r.Bottom),
                (r.Left, midY)
            ];

            for (int i = 0; i < 8; i++)
            {
                if (HandleHwnds[i] == 0) continue;
                int hx = Math.Clamp(pts[i].x - half, _vx, _vx + _vw - handleSize);
                int hy = Math.Clamp(pts[i].y - half, _vy, _vy + _vh - handleSize);
                NativeMethods.SetWindowPos(HandleHwnds[i], NativeMethods.HWND_TOPMOST, hx, hy, handleSize, handleSize, flags);
                NativeMethods.InvalidateRect(HandleHwnds[i], 0, true);
            }
        }

        private void ShowInfoHud(NativeMethods.RECT r)
        {
            if (InfoHudHwnd == 0) return;

            UpdateDpiScaleForRect(r);
            string ratioLabel = FormatAspectRatio(r.Width, r.Height);
            _infoText = _lock16x9
                ? $"{r.Width} × {r.Height}  ({ratioLabel} · {LocalizationService.Get("Picker.Locked")})"
                : $"{r.Width} × {r.Height}  ({ratioLabel})";

            int hudW = Scale(_lock16x9 ? 236 : 186);
            int hudH = _infoHudHeight;
            int margin = Scale(4);
            int gap = Scale(6);
            int x = Math.Clamp(r.Left, _vx + margin, _vx + _vw - hudW - margin);
            int y = r.Top - hudH - gap;
            if (y < _vy + margin)
            {
                y = Math.Min(r.Top + gap, _vy + _vh - hudH - margin);
            }

            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            NativeMethods.SetWindowPos(InfoHudHwnd, NativeMethods.HWND_TOPMOST, x, y, hudW, hudH, flags);
            NativeMethods.InvalidateRect(InfoHudHwnd, 0, true);
        }

        private void ShowToolbarHud(NativeMethods.RECT r)
        {
            if (ToolbarHudHwnd == 0) return;

            UpdateDpiScaleForRect(r);
            int tbW = _toolbarWidth;
            int tbH = _toolbarHeight;
            int margin = Scale(4);
            int gap = Scale(8);
            int x = Math.Clamp(r.Right - tbW, _vx + margin, _vx + _vw - tbW - margin);
            int y = r.Bottom + gap;
            if (y + tbH > _vy + _vh - margin)
            {
                y = r.Top - tbH - gap;
            }
            if (y < _vy + margin)
            {
                y = Math.Clamp(r.Bottom - tbH - gap, _vy + margin, _vy + _vh - tbH - margin);
            }

            _toolbarScreenRect = new NativeMethods.RECT { Left = x, Top = y, Right = x + tbW, Bottom = y + tbH };
            const uint flags = NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW;
            NativeMethods.SetWindowPos(ToolbarHudHwnd, NativeMethods.HWND_TOPMOST, x, y, tbW, tbH, flags);
            NativeMethods.InvalidateRect(ToolbarHudHwnd, 0, true);
        }

        private void PaintInfoHud(nint hdc, NativeMethods.RECT rc)
        {
            NativeMethods.FillRect(hdc, ref rc, _hudBgBrush);
            NativeMethods.FrameRect(hdc, ref rc, _hudBorderBrush);

            nint oldFont = _hudFont != 0 ? NativeMethods.SelectObject(hdc, _hudFont) : 0;
            NativeMethods.SetBkMode(hdc, NativeMethods.TRANSPARENT);
            NativeMethods.SetTextColor(hdc, WhiteColorRef);
            NativeMethods.DrawTextW(hdc, _infoText, _infoText.Length, ref rc,
                NativeMethods.DT_CENTER | NativeMethods.DT_VCENTER | NativeMethods.DT_SINGLELINE);
            if (oldFont != 0) NativeMethods.SelectObject(hdc, oldFont);
        }

        private void PaintToolbarHud(nint hdc, NativeMethods.RECT rc)
        {
            NativeMethods.FillRect(hdc, ref rc, _hudBgBrush);
            NativeMethods.FrameRect(hdc, ref rc, _hudBorderBrush);

            nint oldFont = _hudFont != 0 ? NativeMethods.SelectObject(hdc, _hudFont) : 0;
            NativeMethods.SetBkMode(hdc, NativeMethods.TRANSPARENT);
            NativeMethods.SetTextColor(hdc, WhiteColorRef);

            string[] labels =
            [
                _lock16x9 ? "16:9 ✓" : "16:9",
                LocalizationService.Get("Picker.Reselect"),
                LocalizationService.Get("Picker.Cancel"),
                LocalizationService.Get("Picker.Confirm")
            ];
            for (int i = 0; i < 4; i++)
            {
                var br = _toolbarButtonLocalRects[i];
                bool isPrimary = i == BtnConfirm || (i == Btn16x9 && _lock16x9);
                nint fill = isPrimary
                    ? (_hoveredButton == i ? _accentHoverBrush : _accentBrush)
                    : (_hoveredButton == i ? _hudHoverBrush : _hudBgBrush);

                NativeMethods.FillRect(hdc, ref br, fill);
                if (!isPrimary)
                {
                    NativeMethods.FrameRect(hdc, ref br, _hudBorderBrush);
                }

                NativeMethods.DrawTextW(hdc, labels[i], labels[i].Length, ref br,
                    NativeMethods.DT_CENTER | NativeMethods.DT_VCENTER | NativeMethods.DT_SINGLELINE);
            }

            if (oldFont != 0) NativeMethods.SelectObject(hdc, oldFont);
        }

        private void HideBorderRect()
        {
            for (int i = 0; i < 4; i++) HideWindow(BorderHwnds[i]);
        }

        private void HideHandlesAndToolbar()
        {
            for (int i = 0; i < 8; i++) HideWindow(HandleHwnds[i]);
            HideWindow(ToolbarHudHwnd);
        }

        private static void HideWindow(nint hwnd)
        {
            if (hwnd == 0) return;
            const uint flags = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE |
                               NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER |
                               NativeMethods.SWP_HIDEWINDOW;
            NativeMethods.SetWindowPos(hwnd, 0, 0, 0, 0, 0, flags);
        }

        private int HitTestToolbarButton(NativeMethods.POINT screenPt)
        {
            if (!_isEditing || !PointInRect(screenPt, _toolbarScreenRect))
            {
                return -1;
            }

            int lx = screenPt.X - _toolbarScreenRect.Left;
            int ly = screenPt.Y - _toolbarScreenRect.Top;
            for (int i = 0; i < 4; i++)
            {
                var b = _toolbarButtonLocalRects[i];
                if (lx >= b.Left && lx < b.Right && ly >= b.Top && ly < b.Bottom)
                {
                    return i;
                }
            }

            return -1;
        }

        private int HitTestEditEdge(NativeMethods.POINT pt, NativeMethods.RECT r)
        {
            int zone = _edgeHitZone;
            bool nearLeft = Math.Abs(pt.X - r.Left) <= zone && pt.Y >= r.Top - zone && pt.Y <= r.Bottom + zone;
            bool nearRight = Math.Abs(pt.X - r.Right) <= zone && pt.Y >= r.Top - zone && pt.Y <= r.Bottom + zone;
            bool nearTop = Math.Abs(pt.Y - r.Top) <= zone && pt.X >= r.Left - zone && pt.X <= r.Right + zone;
            bool nearBottom = Math.Abs(pt.Y - r.Bottom) <= zone && pt.X >= r.Left - zone && pt.X <= r.Right + zone;

            if (nearTop && nearLeft) return AspectRatioSizer.WMSZ_TOPLEFT;
            if (nearTop && nearRight) return AspectRatioSizer.WMSZ_TOPRIGHT;
            if (nearBottom && nearLeft) return AspectRatioSizer.WMSZ_BOTTOMLEFT;
            if (nearBottom && nearRight) return AspectRatioSizer.WMSZ_BOTTOMRIGHT;
            if (nearLeft) return AspectRatioSizer.WMSZ_LEFT;
            if (nearRight) return AspectRatioSizer.WMSZ_RIGHT;
            if (nearTop) return AspectRatioSizer.WMSZ_TOP;
            if (nearBottom) return AspectRatioSizer.WMSZ_BOTTOM;
            return 0;
        }

        private void ApplyCursorForCurrentState()
        {
            if (_dragAction == DragAction.MoveSelection) { SetCursorSafe(_cursors.SizeAll); return; }
            if (_dragAction == DragAction.ResizeSelection) { SetCursorForEdge(_resizeEdge); return; }
            if (_isEditing && _hoveredButton >= 0) { SetCursorSafe(_cursors.Hand); return; }
            SetCursorSafe(_cursors.Cross);
        }

        private void SetCursorForEdge(int edge)
        {
            nint cursor = edge switch
            {
                AspectRatioSizer.WMSZ_LEFT or AspectRatioSizer.WMSZ_RIGHT => _cursors.SizeWE,
                AspectRatioSizer.WMSZ_TOP or AspectRatioSizer.WMSZ_BOTTOM => _cursors.SizeNS,
                AspectRatioSizer.WMSZ_TOPLEFT or AspectRatioSizer.WMSZ_BOTTOMRIGHT => _cursors.SizeNWSE,
                AspectRatioSizer.WMSZ_TOPRIGHT or AspectRatioSizer.WMSZ_BOTTOMLEFT => _cursors.SizeNESW,
                _ => _cursors.Cross
            };
            SetCursorSafe(cursor);
        }

        private static void SetCursorSafe(nint cursor)
        {
            if (cursor != 0) NativeMethods.SetCursor(cursor);
        }

        private static NativeMethods.RECT SnapRectTo16x9Centered(NativeMethods.RECT r)
        {
            const double targetRatio = 16.0 / 9.0;
            int cx = (r.Left + r.Right) / 2;
            int cy = (r.Top + r.Bottom) / 2;
            int w = Math.Max(MinRegionSizePx, r.Width);
            int h = Math.Max(MinRegionSizePx, (int)Math.Round(w / targetRatio));
            return new NativeMethods.RECT
            {
                Left = cx - w / 2,
                Top = cy - h / 2,
                Right = cx - w / 2 + w,
                Bottom = cy - h / 2 + h
            };
        }

        private static NativeMethods.RECT Enforce16x9(NativeMethods.RECT r, int edge)
        {
            var sizer = new AspectRatioSizer
            {
                AspectRatio = 16.0 / 9.0,
                MinWidth = MinRegionSizePx,
                MinHeight = MinRegionSizePx
            };
            return sizer.ComputeAdjustedRect(edge, r);
        }

        private NativeMethods.RECT ClampToVirtualScreen(NativeMethods.RECT r)
        {
            int w = Math.Clamp(r.Width, MinRegionSizePx, _vw);
            int h = Math.Clamp(r.Height, MinRegionSizePx, _vh);
            int left = Math.Clamp(r.Left, _vx, _vx + _vw - w);
            int top = Math.Clamp(r.Top, _vy, _vy + _vh - h);
            return new NativeMethods.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h };
        }

        private static string FormatAspectRatio(int w, int h)
        {
            if (w <= 0 || h <= 0) return "0:0";
            double ratio = (double)w / h;
            (double Target, string Label)[] presets =
            [
                (16.0 / 9.0, "16:9"),
                (21.0 / 9.0, "21:9"),
                (16.0 / 10.0, "16:10"),
                (4.0 / 3.0, "4:3"),
                (1.0, "1:1"),
                (9.0 / 16.0, "9:16")
            ];
            foreach (var p in presets)
            {
                if (Math.Abs(ratio - p.Target) / p.Target <= 0.015)
                {
                    return p.Label;
                }
            }

            return $"{ratio:F2}:1";
        }

        private static bool PointInRect(NativeMethods.POINT pt, NativeMethods.RECT r)
            => pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom;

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
