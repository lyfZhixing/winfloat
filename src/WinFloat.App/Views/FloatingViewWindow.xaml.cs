using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using WinFloat.Core.Abstractions;
using WinFloat.Core.Models;
using WinFloat.Interop;
using WinFloat.Rendering;
using WinRT.Interop;
using WinUIEx.Messaging;

namespace WinFloat.App.Views;

/// <summary>
/// Borderless rounded WinUI 3 floating view window with Fluent hover capsule toolbar,
/// WM_SIZING aspect-ratio locking, Ctrl+Wheel content opacity, and degraded state badges.
/// </summary>
public sealed partial class FloatingViewWindow : Window
{
    private static readonly int[] FpsSteps = [1, 5, 15, 30, 60];

    private readonly nint _hwnd;
    private readonly SelectionResult _selection;
    private readonly FloatingViewOptions _options;
    private readonly ICaptureSource _captureSource;
    private readonly Win2DSwapChainRenderer _renderer;
    private readonly Microsoft.Graphics.Canvas.CanvasDevice _canvasDevice;
    private readonly AspectRatioSizer _aspectRatioSizer = new();
    private readonly WindowMessageMonitor _messageMonitor;
    private readonly SourceWindowKeepAlive _sourceKeepAlive;
    private readonly Action? _onCloseAllRequested;
    private readonly Action<bool>? _onKeepAlivePreferenceChanged;

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverShowTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _hoverHideTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _toastHideTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _keepAliveTimer;

    private int _openFlyoutCount;
    private bool _isPointerInside;
    private bool _isToolbarVisible;
    private bool _isPointerDown;
    private bool _isDraggingWindow;
    private int _activeResizeEdge;
    private InputSystemCursorShape _currentCursorShape = InputSystemCursorShape.Arrow;
    private bool _isTemporarilyWoken;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.RECT _dragStartRect;
    private bool _isSuspendedByVisibility;
    private bool _isDisposed;

    public FloatingViewWindow(
        SelectionResult selection,
        FloatingViewOptions? options = null,
        Action? onCloseAllRequested = null,
        Action<bool>? onKeepAlivePreferenceChanged = null)
    {
        _selection = selection;
        _options = options ?? new FloatingViewOptions();
        _onCloseAllRequested = onCloseAllRequested;
        _onKeepAlivePreferenceChanged = onKeepAlivePreferenceChanged;

        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);

        // Configure aspect ratio before initial sizing and WM_SIZING hookup.
        _aspectRatioSizer.SetAspectRatioFromSize(
            Math.Max(1, _selection.InitialPhysicalWidth),
            Math.Max(1, _selection.InitialPhysicalHeight));

        // Bind UI controls to options.
        TitleText.Text = string.IsNullOrWhiteSpace(selection.SourceTitle) ? "WinFloat" : selection.SourceTitle;
        FpsButton.Content = $"{_options.TargetFps}fps";
        PauseButton.IsChecked = _options.IsPaused;
        UpdatePauseVisual();
        TopMostButton.IsChecked = _options.IsAlwaysOnTop;
        AllDesktopsButton.IsChecked = _options.ShowOnAllDesktops;
        KeepAliveButton.IsChecked = _options.KeepSourceAlive;
        KeepAliveMenuItem.IsChecked = _options.KeepSourceAlive;

        double opacityPercent = Math.Clamp(_options.ContentOpacity, 0.2f, 1.0f) * 100.0;
        OpacitySlider.Value = opacityPercent;
        OpacityLabel.Text = $"内容透明度: {(int)Math.Round(opacityPercent)}%";

        if (_onCloseAllRequested is not null)
        {
            CloseAllMenuItem.Visibility = Visibility.Visible;
        }

        // Anti-flicker hover timers (100ms enter delay, 200ms leave delay) and 800ms toast timer.
        _hoverShowTimer = DispatcherQueue.CreateTimer();
        _hoverShowTimer.Interval = TimeSpan.FromMilliseconds(100);
        _hoverShowTimer.IsRepeating = false;
        _hoverShowTimer.Tick += (_, _) => SetToolbarVisible(true);

        _hoverHideTimer = DispatcherQueue.CreateTimer();
        _hoverHideTimer.Interval = TimeSpan.FromMilliseconds(200);
        _hoverHideTimer.IsRepeating = false;
        _hoverHideTimer.Tick += (_, _) =>
        {
            if (!_isPointerInside && _openFlyoutCount == 0)
            {
                SetToolbarVisible(false);
            }
        };

        _toastHideTimer = DispatcherQueue.CreateTimer();
        _toastHideTimer.Interval = TimeSpan.FromMilliseconds(800);
        _toastHideTimer.IsRepeating = false;
        _toastHideTimer.Tick += (_, _) => OpacityToast.Opacity = 0.0;

        _sourceKeepAlive = new SourceWindowKeepAlive(_selection.TargetHwnd);
        _keepAliveTimer = DispatcherQueue.CreateTimer();
        _keepAliveTimer.Interval = TimeSpan.FromMilliseconds(400);
        _keepAliveTimer.IsRepeating = true;
        _keepAliveTimer.Tick += (_, _) =>
        {
            if (!_isDisposed && _sourceKeepAlive.IsEnabled)
            {
                _sourceKeepAlive.Maintain(_hwnd);
            }
        };

        _messageMonitor = new WindowMessageMonitor(_hwnd);
        _messageMonitor.WindowMessageReceived += OnWindowMessageReceived;

        ConfigureWindowChromeAndStyles();

        // Use a dedicated D3D11 CanvasDevice per floating window so multiple coexisting views
        // never contend or deadlock on the shared XAML/Win2D device lock.
        _canvasDevice = new Microsoft.Graphics.Canvas.CanvasDevice(forceSoftwareRenderer: false);
        _renderer = new Win2DSwapChainRenderer(VideoPanel, _selection.CropRect, _options.ContentOpacity, _canvasDevice);
        _captureSource = new WgcWindowCaptureSource(
            _selection.TargetHwnd,
            _selection.SourceTitle,
            _selection.CropRect,
            _options.TargetFps,
            _canvasDevice)
        {
            IsPaused = _options.IsPaused
        };

        _captureSource.FrameReady += OnFrameReady;
        _captureSource.StateChanged += OnSourceStateChanged;

        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        _captureSource.Start();
        UpdateStatusBadge(_captureSource.State);

        if (_options.KeepSourceAlive)
        {
            SetKeepSourceAlive(true, showToast: false, persistPreference: false);
        }
    }

    public nint WindowHandle => _hwnd;
    public SelectionResult Selection => _selection;
    public FloatingViewOptions Options => _options;
    public SourceState CurrentSourceState => _captureSource.State;
    public event Action<SourceState>? SourceStateUpdated;

    /// <summary>Shows or hides this floating view and suspends capture while hidden to save CPU/GPU.</summary>
    public void SetVisibleAndSuspended(bool visible)
    {
        _isSuspendedByVisibility = !visible;
        _captureSource.IsPaused = _options.IsPaused || _isSuspendedByVisibility;
        NativeMethods.ShowWindow(_hwnd, visible ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE);
    }

    /// <summary>Moves the floating view window to the specified physical top-left coordinate.</summary>
    public void MoveTo(int x, int y)
    {
        AppWindow.Move(new PointInt32(x, y));
    }

    /// <summary>Restores the source window temporarily for this session without changing the remembered per-app KeepAlive default.</summary>
    public void JumpToSource()
    {
        if (_sourceKeepAlive.IsEnabled)
        {
            _isTemporarilyWoken = true;
            SetKeepSourceAlive(false, showToast: false, persistPreference: false);
            Win32WindowHelper.ActivateSourceWindow(_selection.TargetHwnd);
            ShowToast("已临时唤醒 · 再次双击收回后台", 1400);
            return;
        }

        Win32WindowHelper.ActivateSourceWindow(_selection.TargetHwnd);
    }

    private void ToggleWakeOrRestash()
    {
        if (_sourceKeepAlive.IsEnabled)
        {
            JumpToSource();
        }
        else if (_isTemporarilyWoken)
        {
            _isTemporarilyWoken = false;
            SetKeepSourceAlive(true, showToast: false, persistPreference: false);
            if (_sourceKeepAlive.IsEnabled)
            {
                ShowToast("已收回后台保活", 1000);
            }
        }
        else
        {
            Win32WindowHelper.ActivateSourceWindow(_selection.TargetHwnd);
        }
    }

    /// <summary>Applies the requested ElementTheme (System / Light / Dark) to the window root.</summary>
    public void ApplyTheme(string theme)
    {
        RootGrid.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void OnWindowActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (!_isDisposed && _options.IsAlwaysOnTop)
        {
            Win32WindowHelper.SetAlwaysOnTop(_hwnd, true);
        }
    }

    private void ConfigureWindowChromeAndStyles()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = true;
            presenter.IsAlwaysOnTop = _options.IsAlwaysOnTop;
        }

        // Initial logical width clamped between 240 and 480 with source aspect ratio preserved.
        double aspect = _aspectRatioSizer.AspectRatio;
        int initialWidth = (int)Math.Clamp(_selection.InitialPhysicalWidth, 240, 480);
        int initialHeight = (int)Math.Max(90, Math.Round(initialWidth / aspect));
        AppWindow.Resize(new SizeInt32(initialWidth, initialHeight));

        // Apply Win32 window styles first, then enforce AlwaysOnTop last so SWP_FRAMECHANGED cannot demote Z-order.
        // Note: WGC CreateForWindow captures only the target HWND's own tree (no recursive mirroring),
        // so we intentionally avoid WDA_EXCLUDEFROMCAPTURE which hides windows in RustDesk/remote desktop.
        Win32WindowHelper.SetCornerPreference(_hwnd, _options.CornerRadius);
        Win32WindowHelper.SetShowOnAllDesktops(_hwnd, _options.ShowOnAllDesktops);
        Win32WindowHelper.SetAlwaysOnTop(_hwnd, _options.IsAlwaysOnTop);
    }

    private void OnWindowMessageReceived(object? sender, WindowMessageEventArgs e)
    {
        if (e.Message.MessageId == NativeMethods.WM_NCCALCSIZE && e.Message.WParam != 0)
        {
            // Eliminate the 6px Windows 11 top non-client white strip on borderless resizable WinUI 3 windows.
            e.Handled = true;
            e.Result = 0;
            return;
        }

        if (e.Message.MessageId == NativeMethods.WM_NCHITTEST &&
            NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            int x = unchecked((short)(e.Message.LParam & 0xFFFF));
            int y = unchecked((short)((e.Message.LParam >> 16) & 0xFFFF));
            const int resizeGrip = 6;

            bool left = x >= rect.Left && x < rect.Left + resizeGrip;
            bool right = x <= rect.Right && x > rect.Right - resizeGrip;
            bool top = y >= rect.Top && y < rect.Top + resizeGrip;
            bool bottom = y <= rect.Bottom && y > rect.Bottom - resizeGrip;

            nint hit = 0;
            if (top && left) hit = NativeMethods.HTTOPLEFT;
            else if (top && right) hit = NativeMethods.HTTOPRIGHT;
            else if (bottom && left) hit = NativeMethods.HTBOTTOMLEFT;
            else if (bottom && right) hit = NativeMethods.HTBOTTOMRIGHT;
            else if (left) hit = NativeMethods.HTLEFT;
            else if (right) hit = NativeMethods.HTRIGHT;
            else if (top) hit = NativeMethods.HTTOP;
            else if (bottom) hit = NativeMethods.HTBOTTOM;

            if (hit != 0)
            {
                e.Handled = true;
                e.Result = hit;
                return;
            }
        }

        if (e.Message.MessageId == NativeMethods.WM_SIZING)
        {
            _aspectRatioSizer.Apply((nint)e.Message.WParam, e.Message.LParam);
            e.Handled = true;
            e.Result = 1;
        }
    }

    private void OnFrameReady(Microsoft.Graphics.Canvas.CanvasBitmap bitmap, SizeInt32 contentSize)
    {
        _renderer.RenderFrame(bitmap, contentSize);
    }

    private void OnSourceStateChanged(SourceState state)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isDisposed)
            {
                UpdateStatusBadge(state);
                SourceStateUpdated?.Invoke(state);
            }
        });
    }

    private void UpdateStatusBadge(SourceState state)
    {
        AccessDeniedOverlay.Visibility = Visibility.Collapsed;
        StatusBadgeCloseButton.Visibility = Visibility.Collapsed;

        if (state == SourceState.AccessDenied)
        {
            StatusBadge.Visibility = Visibility.Collapsed;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
            AccessDeniedOverlay.Visibility = Visibility.Visible;
            return;
        }

        if (_options.IsPaused && state == SourceState.Active)
        {
            StatusBadgeText.Text = "PAUSED";
            StatusBadge.Visibility = Visibility.Visible;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
            return;
        }

        switch (state)
        {
            case SourceState.Minimized:
                StatusBadgeText.Text = "源已最小化 · 点击恢复";
                StatusBadge.Visibility = Visibility.Visible;
                KeepAliveHintPill.Visibility = Visibility.Collapsed;
                break;
            case SourceState.Closed:
                StatusBadgeText.Text = "源窗口已关闭";
                StatusBadgeCloseButton.Visibility = Visibility.Visible;
                StatusBadge.Visibility = Visibility.Visible;
                KeepAliveHintPill.Visibility = Visibility.Collapsed;
                break;
            default:
                StatusBadge.Visibility = Visibility.Collapsed;
                UpdateKeepAliveHintPill();
                break;
        }
    }

    private void UpdateKeepAliveHintPill()
    {
        if (_sourceKeepAlive.IsEnabled)
        {
            KeepAliveHintText.Text = "⚡ 双击唤醒";
            KeepAliveHintPill.Visibility = Visibility.Visible;
            KeepAliveHintPill.Opacity = _isToolbarVisible ? 1.0 : 0.0;
            KeepAliveHintPill.IsHitTestVisible = _isToolbarVisible;
        }
        else if (_isTemporarilyWoken)
        {
            KeepAliveHintText.Text = "↩ 双击收回";
            KeepAliveHintPill.Visibility = Visibility.Visible;
            KeepAliveHintPill.Opacity = _isToolbarVisible ? 1.0 : 0.0;
            KeepAliveHintPill.IsHitTestVisible = _isToolbarVisible;
        }
        else
        {
            KeepAliveHintPill.Opacity = 0.0;
            KeepAliveHintPill.IsHitTestVisible = false;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
        }
    }

    private void SetToolbarVisible(bool visible)
    {
        _isToolbarVisible = visible;
        HoverToolbar.Opacity = visible ? 1.0 : 0.0;
        HoverToolbar.IsHitTestVisible = visible;
        if (StatusBadge.Visibility != Visibility.Visible)
        {
            UpdateKeepAliveHintPill();
        }
    }

    private void UpdatePauseVisual()
    {
        // E769 = Pause, E768 = Play
        PauseIcon.Glyph = _options.IsPaused ? "\uE768" : "\uE769";
    }

    private void ApplyContentOpacity(float opacity, bool showToast)
    {
        float clamped = Math.Clamp(opacity, 0.2f, 1.0f);
        _options.ContentOpacity = clamped;
        _renderer.ContentOpacity = clamped;

        int percent = (int)Math.Round(clamped * 100.0);
        if (Math.Abs(OpacitySlider.Value - percent) >= 0.5)
        {
            OpacitySlider.Value = percent;
        }

        OpacityLabel.Text = $"内容透明度: {percent}%";

        if (showToast)
        {
            ShowToast($"{percent}%", 800);
        }
    }

    private void ApplyFps(int fps)
    {
        int clamped = Math.Clamp(fps, 1, 60);
        _options.TargetFps = clamped;
        _captureSource.TargetFps = clamped;
        FpsButton.Content = $"{clamped}fps";
    }

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInside = true;
        _hoverHideTimer.Stop();
        _hoverShowTimer.Stop();
        _hoverShowTimer.Start();
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInside = false;
        if (!_isPointerDown)
        {
            UpdateCursorShape(InputSystemCursorShape.Arrow);
        }

        _hoverShowTimer.Stop();
        _hoverHideTimer.Stop();
        _hoverHideTimer.Start();
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed &&
            NativeMethods.GetCursorPos(out var cursorPt) &&
            NativeMethods.GetWindowRect(_hwnd, out var winRect))
        {
            _isPointerDown = true;
            _isDraggingWindow = false;
            _activeResizeEdge = HitTestResizeEdge(cursorPt, winRect);
            _dragStartCursor = cursorPt;
            _dragStartRect = winRect;
            RootGrid.CapturePointer(e.Pointer);
        }
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!NativeMethods.GetCursorPos(out var currentPt))
        {
            return;
        }

        if (!_isPointerDown)
        {
            if (NativeMethods.GetWindowRect(_hwnd, out var curRect))
            {
                int hoverEdge = HitTestResizeEdge(currentPt, curRect);
                UpdateCursorShape(GetCursorForResizeEdge(hoverEdge));
            }
            return;
        }

        // Guard against missed PointerReleased events: stop immediately if left button is no longer held.
        if (!e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed)
        {
            EndWindowDrag(e.Pointer);
            return;
        }

        int dx = currentPt.X - _dragStartCursor.X;
        int dy = currentPt.Y - _dragStartCursor.Y;

        if (_activeResizeEdge != 0)
        {
            var proposed = _dragStartRect;
            switch (_activeResizeEdge)
            {
                case AspectRatioSizer.WMSZ_LEFT:
                    proposed.Left += dx;
                    break;
                case AspectRatioSizer.WMSZ_RIGHT:
                    proposed.Right += dx;
                    break;
                case AspectRatioSizer.WMSZ_TOP:
                    proposed.Top += dy;
                    break;
                case AspectRatioSizer.WMSZ_BOTTOM:
                    proposed.Bottom += dy;
                    break;
                case AspectRatioSizer.WMSZ_TOPLEFT:
                    proposed.Left += dx;
                    proposed.Top += dy;
                    break;
                case AspectRatioSizer.WMSZ_TOPRIGHT:
                    proposed.Right += dx;
                    proposed.Top += dy;
                    break;
                case AspectRatioSizer.WMSZ_BOTTOMLEFT:
                    proposed.Left += dx;
                    proposed.Bottom += dy;
                    break;
                case AspectRatioSizer.WMSZ_BOTTOMRIGHT:
                    proposed.Right += dx;
                    proposed.Bottom += dy;
                    break;
            }

            var adjusted = _aspectRatioSizer.ComputeAdjustedRect(_activeResizeEdge, proposed);
            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                adjusted.Left,
                adjusted.Top,
                Math.Max(1, adjusted.Width),
                Math.Max(1, adjusted.Height),
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            return;
        }

        if (!_isDraggingWindow && (Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4))
        {
            _isDraggingWindow = true;
        }

        if (_isDraggingWindow)
        {
            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                _dragStartRect.Left + dx,
                _dragStartRect.Top + dy,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isPointerDown)
        {
            EndWindowDrag(e.Pointer);
        }
    }

    private void OnRootPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isPointerDown = false;
        _isDraggingWindow = false;
        _activeResizeEdge = 0;
    }

    private void EndWindowDrag(Pointer pointer)
    {
        _isPointerDown = false;
        _isDraggingWindow = false;
        _activeResizeEdge = 0;
        RootGrid.ReleasePointerCapture(pointer);
    }

    private static int HitTestResizeEdge(NativeMethods.POINT pt, NativeMethods.RECT rect)
    {
        const int grip = 8;
        bool left = pt.X >= rect.Left && pt.X < rect.Left + grip;
        bool right = pt.X <= rect.Right && pt.X > rect.Right - grip;
        bool top = pt.Y >= rect.Top && pt.Y < rect.Top + grip;
        bool bottom = pt.Y <= rect.Bottom && pt.Y > rect.Bottom - grip;

        if (top && left) return AspectRatioSizer.WMSZ_TOPLEFT;
        if (top && right) return AspectRatioSizer.WMSZ_TOPRIGHT;
        if (bottom && left) return AspectRatioSizer.WMSZ_BOTTOMLEFT;
        if (bottom && right) return AspectRatioSizer.WMSZ_BOTTOMRIGHT;
        if (left) return AspectRatioSizer.WMSZ_LEFT;
        if (right) return AspectRatioSizer.WMSZ_RIGHT;
        if (top) return AspectRatioSizer.WMSZ_TOP;
        if (bottom) return AspectRatioSizer.WMSZ_BOTTOM;
        return 0;
    }

    private static InputSystemCursorShape GetCursorForResizeEdge(int edge) => edge switch
    {
        AspectRatioSizer.WMSZ_LEFT or AspectRatioSizer.WMSZ_RIGHT => InputSystemCursorShape.SizeWestEast,
        AspectRatioSizer.WMSZ_TOP or AspectRatioSizer.WMSZ_BOTTOM => InputSystemCursorShape.SizeNorthSouth,
        AspectRatioSizer.WMSZ_TOPLEFT or AspectRatioSizer.WMSZ_BOTTOMRIGHT => InputSystemCursorShape.SizeNorthwestSoutheast,
        AspectRatioSizer.WMSZ_TOPRIGHT or AspectRatioSizer.WMSZ_BOTTOMLEFT => InputSystemCursorShape.SizeNortheastSouthwest,
        _ => InputSystemCursorShape.Arrow
    };

    private void UpdateCursorShape(InputSystemCursorShape shape)
    {
        if (_currentCursorShape == shape)
        {
            return;
        }

        _currentCursorShape = shape;
        RootGrid.SetCursor(shape == InputSystemCursorShape.Arrow ? null : InputSystemCursor.Create(shape));
    }

    private void OnRootDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ToggleWakeOrRestash();
        e.Handled = true;
    }

    private void OnRootPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (!ctrlState.HasFlag(CoreVirtualKeyStates.Down))
        {
            return;
        }

        int delta = e.GetCurrentPoint(RootGrid).Properties.MouseWheelDelta;
        float step = delta > 0 ? 0.05f : -0.05f;
        ApplyContentOpacity(_options.ContentOpacity + step, showToast: true);
        e.Handled = true;
    }

    private void OnFpsButtonPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        int delta = e.GetCurrentPoint(FpsButton).Properties.MouseWheelDelta;
        int currentIndex = Array.IndexOf(FpsSteps, _options.TargetFps);
        if (currentIndex < 0)
        {
            currentIndex = 2; // 15 fps default
        }

        int nextIndex = Math.Clamp(currentIndex + (delta > 0 ? 1 : -1), 0, FpsSteps.Length - 1);
        ApplyFps(FpsSteps[nextIndex]);
        e.Handled = true;
    }

    private void OnFlyoutOpened(object? sender, object e)
    {
        _openFlyoutCount++;
        _hoverHideTimer.Stop();
        SetToolbarVisible(true);
    }

    private void OnFlyoutClosed(object? sender, object e)
    {
        _openFlyoutCount = Math.Max(0, _openFlyoutCount - 1);
        if (!_isPointerInside && _openFlyoutCount == 0)
        {
            _hoverHideTimer.Stop();
            _hoverHideTimer.Start();
        }
    }

    private void ShowToast(string text, int durationMs = 900)
    {
        OpacityToastText.Text = text;
        OpacityToast.Opacity = 1.0;
        _toastHideTimer.Stop();
        _toastHideTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        _toastHideTimer.Start();
    }

    private void SetKeepSourceAlive(bool enable, bool showToast, bool persistPreference)
    {
        if (enable)
        {
            bool ok = _sourceKeepAlive.Enable();
            if (!ok)
            {
                _options.KeepSourceAlive = false;
                KeepAliveButton.IsChecked = false;
                KeepAliveMenuItem.IsChecked = false;
                if (showToast)
                {
                    ShowToast("源窗口权限更高，无法后台保活", 1400);
                }
                return;
            }

            _options.KeepSourceAlive = true;
            KeepAliveButton.IsChecked = true;
            KeepAliveMenuItem.IsChecked = true;
            _keepAliveTimer.Start();
            UpdateStatusBadge(_captureSource.State);
            if (persistPreference)
            {
                _onKeepAlivePreferenceChanged?.Invoke(true);
            }

            if (showToast)
            {
                ShowToast(persistPreference ? "已开启后台保活（已记住此应用）" : "已开启后台保活 · 双击画面可唤醒", 1200);
            }
        }
        else
        {
            _keepAliveTimer.Stop();
            _sourceKeepAlive.Disable();
            _options.KeepSourceAlive = false;
            KeepAliveButton.IsChecked = false;
            KeepAliveMenuItem.IsChecked = false;
            UpdateStatusBadge(_captureSource.State);
            if (persistPreference)
            {
                _onKeepAlivePreferenceChanged?.Invoke(false);
            }

            if (showToast)
            {
                ShowToast(persistPreference ? "已关闭后台保活（已记住此应用）" : "已恢复源窗口", 900);
            }
        }
    }

    private void OnTitleDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ToggleWakeOrRestash();
        e.Handled = true;
    }

    private void OnStatusBadgeTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_captureSource.State == SourceState.Minimized || _sourceKeepAlive.IsEnabled || _isTemporarilyWoken)
        {
            ToggleWakeOrRestash();
            e.Handled = true;
        }
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        _options.IsPaused = PauseButton.IsChecked == true;
        _captureSource.IsPaused = _options.IsPaused || _isSuspendedByVisibility;
        UpdatePauseVisual();
        UpdateStatusBadge(_captureSource.State);
    }

    private void OnFpsSelected(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag } && int.TryParse(tag, out int fps))
        {
            ApplyFps(fps);
        }
    }

    private void OnOpacitySliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_renderer is null)
        {
            return;
        }

        ApplyContentOpacity((float)(e.NewValue / 100.0), showToast: false);
    }

    private void OnTopMostClick(object sender, RoutedEventArgs e)
    {
        bool isTopMost = TopMostButton.IsChecked == true;
        _options.IsAlwaysOnTop = isTopMost;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = isTopMost;
        }

        Win32WindowHelper.SetAlwaysOnTop(_hwnd, isTopMost);
    }

    private void OnAllDesktopsClick(object sender, RoutedEventArgs e)
    {
        bool showOnAll = AllDesktopsButton.IsChecked == true;
        _options.ShowOnAllDesktops = showOnAll;
        Win32WindowHelper.SetShowOnAllDesktops(_hwnd, showOnAll);
        if (_options.IsAlwaysOnTop)
        {
            Win32WindowHelper.SetAlwaysOnTop(_hwnd, true);
        }
    }

    private void OnKeepAliveClick(object sender, RoutedEventArgs e)
    {
        _isTemporarilyWoken = false;
        SetKeepSourceAlive(KeepAliveButton.IsChecked == true, showToast: true, persistPreference: true);
    }

    private void OnKeepAliveMenuClick(object sender, RoutedEventArgs e)
    {
        _isTemporarilyWoken = false;
        SetKeepSourceAlive(KeepAliveMenuItem.IsChecked, showToast: true, persistPreference: true);
    }

    private void OnJumpToSourceClick(object sender, RoutedEventArgs e)
    {
        JumpToSource();
    }

    private void OnResetSizeClick(object sender, RoutedEventArgs e)
    {
        int w = Math.Max(160, _selection.InitialPhysicalWidth);
        int h = Math.Max(90, _selection.InitialPhysicalHeight);
        AppWindow.Resize(new SizeInt32(w, h));
    }

    private void OnCornerRadiusSelected(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string tag } && int.TryParse(tag, out int radius))
        {
            _options.CornerRadius = radius;
            Win32WindowHelper.SetCornerPreference(_hwnd, radius);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnCloseAllClick(object sender, RoutedEventArgs e)
    {
        _onCloseAllRequested?.Invoke();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _hoverShowTimer.Stop();
        _hoverHideTimer.Stop();
        _toastHideTimer.Stop();
        _keepAliveTimer.Stop();
        _sourceKeepAlive.Dispose();

        _messageMonitor.WindowMessageReceived -= OnWindowMessageReceived;
        _messageMonitor.Dispose();

        _captureSource.FrameReady -= OnFrameReady;
        _captureSource.StateChanged -= OnSourceStateChanged;
        _captureSource.Dispose();
        _renderer.Dispose();
        _canvasDevice.Dispose();
    }
}
