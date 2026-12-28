using System.Diagnostics;
using System.Runtime.InteropServices;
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
using WinFloat.Core.Services;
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
    private enum CollapseMode
    {
        Expanded,
        EdgeLeft,
        EdgeRight,
        FloatingBall
    }

    private static readonly int[] FpsSteps = [1, 5, 15, 30, 60, 120, 0];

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
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _healthMonitorTimer;

    private int _openFlyoutCount;
    private bool _isPointerInside;
    private bool _isToolbarVisible;
    private bool _isOccludedFreezePromptVisible;
    private long _lastActiveUnoccludedTicks;
    private long _occludedSinceTicks;
    private long _keepAliveEnabledTicks;
    private long _framesAtKeepAliveEnable;
    private bool _wasActiveBeforeKeepAlive;
    private bool _hasCheckedKeepAliveFallback;
    private bool _isPointerDown;
    private bool _isDraggingWindow;
    private bool _isInteractiveMode;
    private bool _isForwardingPointer;
    private bool _isImeComposing;
    private int _imeCompositionLength;
    private bool _suppressInputSinkTextChanged;
    private bool _suppressOpacitySliderChanged;
    private nint _lastForwardedChildHwnd;
    private int _activeResizeEdge;
    private InputSystemCursorShape _currentCursorShape = InputSystemCursorShape.Arrow;
    private bool _isTemporarilyWoken;
    private NativeMethods.POINT _dragStartCursor;
    private NativeMethods.RECT _dragStartRect;
    private CollapseMode _collapseMode = CollapseMode.Expanded;
    private NativeMethods.RECT _savedExpandedRect;
    private bool _morphedDuringDrag;
    private bool _isSuspendedByVisibility;
    private bool _isDisposed;

    public bool IsCollapsed => _collapseMode != CollapseMode.Expanded;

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
        SystemBackdrop = new WinUIEx.TransparentTintBackdrop();

        _hwnd = WindowNative.GetWindowHandle(this);

        // Configure aspect ratio before initial sizing and WM_SIZING hookup.
        _aspectRatioSizer.SetAspectRatioFromSize(
            Math.Max(1, _selection.InitialPhysicalWidth),
            Math.Max(1, _selection.InitialPhysicalHeight));

        // Bind UI controls to options.
        TitleText.Text = string.IsNullOrWhiteSpace(selection.SourceTitle) ? "WinFloat" : selection.SourceTitle;
        _options.TargetFps = WgcWindowCaptureSource.NormalizeTargetFps(_options.TargetFps);
        FpsButton.Content = FormatFpsLabel(_options.TargetFps);
        PauseButton.IsChecked = _options.IsPaused;
        UpdatePauseVisual();
        TopMostButton.IsChecked = _options.IsAlwaysOnTop;
        AllDesktopsButton.IsChecked = _options.ShowOnAllDesktops;
        KeepAliveButton.IsChecked = _options.KeepSourceAlive;
        KeepAliveMenuItem.IsChecked = _options.KeepSourceAlive;

        double opacityPercent = Math.Clamp(_options.ContentOpacity, 0.2f, 1.0f) * 100.0;
        OpacitySlider.Value = opacityPercent;
        OpacityLabel.Text = LocalizationService.Format("Float.Opacity.Label", (int)Math.Round(opacityPercent));

        ApplyLocalization();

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
            if (_openFlyoutCount != 0)
            {
                return;
            }

            if (!_isPointerInside)
            {
                SetToolbarVisible(false);
                return;
            }

            if (_isInteractiveMode &&
                NativeMethods.GetCursorPos(out var curPt) &&
                NativeMethods.GetWindowRect(_hwnd, out var curRect))
            {
                double dpiScale = NativeMethods.GetDpiScaleForWindow(_hwnd);
                double toolbarKeepPx = Math.Max(48.0, (HoverToolbar.ActualHeight > 0 ? HoverToolbar.ActualHeight + 16.0 : 48.0) * dpiScale);
                if (curPt.Y - curRect.Top > toolbarKeepPx)
                {
                    SetToolbarVisible(false);
                }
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
                if (_sourceKeepAlive.Maintain(_hwnd))
                {
                    ScheduleForegroundWake();
                }
            }
        };

        _healthMonitorTimer = DispatcherQueue.CreateTimer();
        _healthMonitorTimer.Interval = TimeSpan.FromMilliseconds(500);
        _healthMonitorTimer.IsRepeating = true;
        _healthMonitorTimer.Tick += OnHealthMonitorTick;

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
        _healthMonitorTimer.Start();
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
        UpdateCapturePauseState();
        NativeMethods.ShowWindow(_hwnd, visible ? NativeMethods.SW_SHOW : NativeMethods.SW_HIDE);
    }

    private void UpdateCapturePauseState()
    {
        _captureSource.IsPaused = _options.IsPaused || _isSuspendedByVisibility || IsCollapsed;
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
            SetKeepSourceAlive(false, showToast: false, persistPreference: false, forActivation: true);
            Win32WindowHelper.ActivateSourceWindow(_selection.TargetHwnd);
            ShowToast(LocalizationService.Get("Float.Toast.TempWoken"), 1400);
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
                ShowToast(LocalizationService.Get("Float.Toast.Restashed"), 1000);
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

    /// <summary>Updates all visible text and tooltips on this floating view to the active UI language.</summary>
    public void ApplyLocalization()
    {
        JumpToSourceMenuItem.Text = LocalizationService.Get("Float.Menu.JumpToSource");
        KeepAliveMenuItem.Text = LocalizationService.Get("Float.Menu.KeepAlive");
        InteractMenuItem.Text = LocalizationService.Get("Float.Menu.Interact");
        UpdateCollapseMenuAndTooltip();
        ResetSizeMenuItem.Text = LocalizationService.Get("Float.Menu.ResetSize");
        CornerRadiusSubItem.Text = LocalizationService.Get("Float.Menu.CornerRadius");
        CornerNoneMenuItem.Text = LocalizationService.Get("Float.Corner.None");
        CornerSmallMenuItem.Text = LocalizationService.Get("Float.Corner.Small");
        CornerMediumMenuItem.Text = LocalizationService.Get("Float.Corner.Medium");
        CornerLargeMenuItem.Text = LocalizationService.Get("Float.Corner.Large");
        CloseCurrentMenuItem.Text = LocalizationService.Get("Float.Menu.CloseCurrent");
        CloseAllMenuItem.Text = LocalizationService.Get("Float.Menu.CloseAll");

        ToolTipService.SetToolTip(TitleText, LocalizationService.Get("Float.Tip.TitleDoubleTap"));
        ToolTipService.SetToolTip(PauseButton, LocalizationService.Get("Float.Tip.Pause"));
        ToolTipService.SetToolTip(FpsButton, LocalizationService.Get("Float.Tip.Fps"));
        ToolTipService.SetToolTip(OpacityButton, LocalizationService.Get("Float.Tip.Opacity"));
        ToolTipService.SetToolTip(TopMostButton, LocalizationService.Get("Float.Tip.TopMost"));
        ToolTipService.SetToolTip(AllDesktopsButton, LocalizationService.Get("Float.Tip.AllDesktops"));
        ToolTipService.SetToolTip(KeepAliveButton, LocalizationService.Get("Float.Tip.KeepAlive"));
        ToolTipService.SetToolTip(InteractButton, LocalizationService.Get("Float.Tip.Interact"));
        ToolTipService.SetToolTip(CollapseButton, LocalizationService.Get("Float.Tip.Collapse"));
        ToolTipService.SetToolTip(CloseButton, LocalizationService.Get("Float.Tip.Close"));
        ToolTipService.SetToolTip(StatusBadgeCloseButton, LocalizationService.Get("Float.Tip.Close"));

        FpsFlyoutTitle.Text = LocalizationService.Get("Float.Fps.Title");
        FpsSyncPresetButton.Content = LocalizationService.Get("Float.Fps.SyncButton");
        CustomFpsBox.PlaceholderText = LocalizationService.Get("Float.Fps.CustomPlaceholder");
        ApplyCustomFpsButton.Content = LocalizationService.Get("Float.Fps.Apply");
        FpsButton.Content = FormatFpsLabel(_options.TargetFps);

        int percent = (int)Math.Round(Math.Clamp(_options.ContentOpacity, 0.2f, 1.0f) * 100.0);
        OpacityLabel.Text = LocalizationService.Format("Float.Opacity.Label", percent);
        AccessDeniedText.Text = LocalizationService.Get("Float.AccessDenied");
        OccludedFreezeText.Text = LocalizationService.Get("Float.Badge.OccludedFreeze");

        if (_captureSource is not null)
        {
            UpdateStatusBadge(_captureSource.State);
        }
    }

    private void OnWindowActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (_isDisposed || args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        if (_options.IsAlwaysOnTop)
        {
            Win32WindowHelper.SetAlwaysOnTop(_hwnd, true);
        }

        if (_isInteractiveMode && !IsCollapsed && _openFlyoutCount == 0)
        {
            InteractiveInputSink.Focus(FocusState.Programmatic);
        }
    }

    private void ConfigureWindowChromeAndStyles()
    {
        Title = string.Empty;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsAlwaysOnTop = _options.IsAlwaysOnTop;
        }

        // Enforce a pure borderless popup style so DWM never paints a 1px top hairline
        // or a non-client caption/border frame behind semi-transparent content.
        nint style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE);
        nint cleanStyle = (style & ~(NativeMethods.WS_CAPTION | NativeMethods.WS_SYSMENU | NativeMethods.WS_THICKFRAME | NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX))
            | unchecked((nint)NativeMethods.WS_POPUP);
        if (cleanStyle != style)
        {
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_STYLE, cleanStyle);
            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }

        int noBorderColor = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(_hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref noBorderColor, sizeof(int));

        // Scale logical min/max initial bounds by the window's DPI so floating views remain
        // appropriately sized and never crush the toolbar on 4K/5K (e.g. 5120x2160) high-DPI monitors.
        double dpiScale = NativeMethods.GetDpiScaleForWindow(_hwnd);
        int minInitialWidth = (int)Math.Round(280 * dpiScale);
        int maxInitialWidth = (int)Math.Round(480 * dpiScale);
        int minInitialHeight = (int)Math.Round(90 * dpiScale);
        _aspectRatioSizer.MinWidth = (int)Math.Round(160 * dpiScale);
        _aspectRatioSizer.MinHeight = minInitialHeight;

        double aspect = _aspectRatioSizer.AspectRatio;
        int initialWidth = (int)Math.Clamp(_selection.InitialPhysicalWidth, minInitialWidth, maxInitialWidth);
        int initialHeight = (int)Math.Max(minInitialHeight, Math.Round(initialWidth / aspect));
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

        if (e.Message.MessageId == NativeMethods.WM_NCPAINT)
        {
            // Prevent Win32 DefWindowProc from painting a classic tool-window titlebar/frame during resize.
            e.Handled = true;
            e.Result = 0;
            return;
        }

        if (e.Message.MessageId == NativeMethods.WM_GETMINMAXINFO && e.Message.LParam != 0)
        {
            if (IsCollapsed)
            {
                var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(e.Message.LParam);
                mmi.ptMinTrackSize.X = 8;
                mmi.ptMinTrackSize.Y = 8;
                Marshal.StructureToPtr(mmi, e.Message.LParam, fDeleteOld: false);
                e.Handled = true;
                e.Result = 0;
                return;
            }
        }

        if (e.Message.MessageId == NativeMethods.WM_SIZING)
        {
            _aspectRatioSizer.Apply((nint)e.Message.WParam, e.Message.LParam);
            e.Handled = true;
            e.Result = 1;
            return;
        }

        if (e.Message.MessageId == NativeMethods.WM_EXITSIZEMOVE)
        {
            _isPointerDown = false;
            _isForwardingPointer = false;
            _isDraggingWindow = false;
            _activeResizeEdge = 0;
            if (_isInteractiveMode)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_isDisposed && _isInteractiveMode)
                    {
                        InteractiveInputSink.Focus(FocusState.Programmatic);
                    }
                });
            }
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
        if (IsCollapsed)
        {
            return;
        }

        AccessDeniedOverlay.Visibility = Visibility.Collapsed;
        StatusBadgeCloseButton.Visibility = Visibility.Collapsed;

        if (state == SourceState.AccessDenied)
        {
            StatusBadge.Visibility = Visibility.Collapsed;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
            SetOccludedFreezePromptVisible(false);
            AccessDeniedOverlay.Visibility = Visibility.Visible;
            return;
        }

        if (_options.IsPaused && state == SourceState.Active)
        {
            StatusBadgeText.Text = LocalizationService.Get("Float.Badge.Paused");
            StatusBadge.Visibility = Visibility.Visible;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
            SetOccludedFreezePromptVisible(false);
            return;
        }

        switch (state)
        {
            case SourceState.Minimized:
                StatusBadgeText.Text = LocalizationService.Get("Float.Badge.Minimized");
                StatusBadge.Visibility = Visibility.Visible;
                KeepAliveHintPill.Visibility = Visibility.Collapsed;
                SetOccludedFreezePromptVisible(false);
                break;
            case SourceState.Closed:
                StatusBadgeText.Text = LocalizationService.Get("Float.Badge.Closed");
                StatusBadgeCloseButton.Visibility = Visibility.Visible;
                StatusBadge.Visibility = Visibility.Visible;
                KeepAliveHintPill.Visibility = Visibility.Collapsed;
                SetOccludedFreezePromptVisible(false);
                break;
            default:
                StatusBadge.Visibility = Visibility.Collapsed;
                UpdateKeepAliveHintPill();
                break;
        }
    }

    private void UpdateKeepAliveHintPill()
    {
        if (_isOccludedFreezePromptVisible)
        {
            KeepAliveHintPill.Opacity = 0.0;
            KeepAliveHintPill.IsHitTestVisible = false;
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
            return;
        }

        if (_isInteractiveMode)
        {
            KeepAliveHintText.Text = _sourceKeepAlive.IsEnabled
                ? LocalizationService.Get("Float.Hint.InteractKeepAlive")
                : (_isTemporarilyWoken
                    ? LocalizationService.Get("Float.Hint.InteractWoken")
                    : LocalizationService.Get("Float.Hint.InteractOnly"));
            KeepAliveHintPill.Visibility = Visibility.Visible;
            KeepAliveHintPill.Opacity = _isToolbarVisible ? 1.0 : 0.0;
            KeepAliveHintPill.IsHitTestVisible = _isToolbarVisible;
        }
        else if (_sourceKeepAlive.IsEnabled)
        {
            KeepAliveHintText.Text = LocalizationService.Get("Float.Hint.KeepAlive");
            KeepAliveHintPill.Visibility = Visibility.Visible;
            KeepAliveHintPill.Opacity = _isToolbarVisible ? 1.0 : 0.0;
            KeepAliveHintPill.IsHitTestVisible = _isToolbarVisible;
        }
        else if (_isTemporarilyWoken)
        {
            KeepAliveHintText.Text = LocalizationService.Get("Float.Hint.Woken");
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
        UpdateTopEdgeHandleVisual();
        if (StatusBadge.Visibility != Visibility.Visible)
        {
            UpdateKeepAliveHintPill();
        }
    }

    private void UpdateTopEdgeHandleVisual()
    {
        TopEdgeRevealHandle.Visibility = _isInteractiveMode && !_isToolbarVisible && !IsCollapsed
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SetOccludedFreezePromptVisible(bool visible)
    {
        if (_isOccludedFreezePromptVisible == visible)
        {
            return;
        }

        _isOccludedFreezePromptVisible = visible;
        OccludedFreezePill.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            KeepAliveHintPill.Visibility = Visibility.Collapsed;
        }
        else if (StatusBadge.Visibility != Visibility.Visible)
        {
            UpdateKeepAliveHintPill();
        }
    }

    private static double SecondsSince(long ticks)
        => ticks <= 0 ? double.PositiveInfinity : (Stopwatch.GetTimestamp() - ticks) / (double)Stopwatch.Frequency;

    private void OnHealthMonitorTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_isDisposed || _isSuspendedByVisibility || IsCollapsed || _options.IsPaused || _captureSource.State != SourceState.Active)
        {
            _occludedSinceTicks = 0;
            SetOccludedFreezePromptVisible(false);
            return;
        }

        // 1. Dynamic fallback: if EdgeAnchor keep-alive stalled an active window (likely unrecognized GDI app),
        // automatically downgrade to InScreenBottom so off-screen clipping stops blocking repaints.
        if (_sourceKeepAlive.IsEnabled)
        {
            _occludedSinceTicks = 0;
            SetOccludedFreezePromptVisible(false);

            if (_wasActiveBeforeKeepAlive &&
                !_hasCheckedKeepAliveFallback &&
                _sourceKeepAlive.ActiveMode == KeepAliveMode.EdgeAnchor &&
                SecondsSince(_keepAliveEnabledTicks) >= 2.0)
            {
                _hasCheckedKeepAliveFallback = true;
                if (_captureSource.TotalFramesArrived == _framesAtKeepAliveEnable &&
                    _sourceKeepAlive.FallbackToInScreenBottom())
                {
                    ShowToast(LocalizationService.Get("Float.Toast.KeepAliveFallback"), 1800);
                }
            }

            return;
        }

        // 2. Occlusion-freeze detection: prompt user to enable Keep-Alive only when a previously active
        // window becomes occluded/cloaked and actually stops emitting frames.
        bool isOccluded = Win32WindowHelper.IsWindowOccludedOrCloaked(_selection.TargetHwnd, ignoreHwnd: _hwnd);
        long now = Stopwatch.GetTimestamp();

        if (!isOccluded)
        {
            _occludedSinceTicks = 0;
            if (_captureSource.TotalFramesArrived >= 3 && SecondsSince(_captureSource.LastFrameArrivalTicks) <= 3.0)
            {
                _lastActiveUnoccludedTicks = now;
            }

            SetOccludedFreezePromptVisible(false);
            return;
        }

        if (_occludedSinceTicks == 0)
        {
            _occludedSinceTicks = now;
        }

        bool wasRecentlyActive = _lastActiveUnoccludedTicks > 0
            && (_occludedSinceTicks - _lastActiveUnoccludedTicks) / (double)Stopwatch.Frequency <= 10.0;
        bool occludedLongEnough = SecondsSince(_occludedSinceTicks) >= 1.8;
        bool framesStalled = SecondsSince(_captureSource.LastFrameArrivalTicks) >= 1.8;

        SetOccludedFreezePromptVisible(wasRecentlyActive && occludedLongEnough && framesStalled);
    }

    private void OnOccludedFreezePillTapped(object sender, TappedRoutedEventArgs e)
    {
        _isTemporarilyWoken = false;
        SetOccludedFreezePromptVisible(false);
        SetKeepSourceAlive(true, showToast: true, persistPreference: true);
        e.Handled = true;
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
            _suppressOpacitySliderChanged = true;
            try
            {
                OpacitySlider.Value = percent;
            }
            finally
            {
                _suppressOpacitySliderChanged = false;
            }
        }

        OpacityLabel.Text = LocalizationService.Format("Float.Opacity.Label", percent);

        if (showToast)
        {
            ShowToast($"{percent}%", 800);
        }
    }

    private void ApplyFps(int fps)
    {
        int normalized = WgcWindowCaptureSource.NormalizeTargetFps(fps);
        _options.TargetFps = normalized;
        _captureSource.TargetFps = normalized;
        FpsButton.Content = FormatFpsLabel(normalized);
    }

    private static string FormatFpsLabel(int fps) => fps <= 0 ? LocalizationService.Get("Float.Fps.SyncShort") : $"{fps}fps";

    private int GetScaledResizeGripPx()
        => Math.Max(8, (int)Math.Round(8 * NativeMethods.GetDpiScaleForWindow(_hwnd)));

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInside = true;
        if (IsCollapsed)
        {
            UpdateCollapsedHoverVisual(isHovered: true);
            return;
        }

        if (_isInteractiveMode)
        {
            if (NativeMethods.GetCursorPos(out var curPt) && NativeMethods.GetWindowRect(_hwnd, out var curRect))
            {
                UpdateInteractiveToolbarByCursor(curPt, curRect);
            }
            return;
        }

        _hoverHideTimer.Stop();
        _hoverShowTimer.Stop();
        _hoverShowTimer.Start();
    }

    private void UpdateInteractiveToolbarByCursor(NativeMethods.POINT cursorPt, NativeMethods.RECT winRect)
    {
        if (!_isInteractiveMode || _isForwardingPointer || _isPointerDown)
        {
            return;
        }

        double dpiScale = NativeMethods.GetDpiScaleForWindow(_hwnd);
        int localY = cursorPt.Y - winRect.Top;
        double topRevealPx = Math.Max(8.0, 8.0 * dpiScale);
        double toolbarKeepPx = Math.Max(48.0, (HoverToolbar.ActualHeight > 0 ? HoverToolbar.ActualHeight + 16.0 : 48.0) * dpiScale);

        if (!_isToolbarVisible)
        {
            if (localY >= 0 && localY <= topRevealPx)
            {
                _hoverHideTimer.Stop();
                if (!_hoverShowTimer.IsRunning)
                {
                    _hoverShowTimer.Start();
                }
            }
            else
            {
                _hoverShowTimer.Stop();
            }
        }
        else
        {
            if (localY > toolbarKeepPx && _openFlyoutCount == 0)
            {
                _hoverShowTimer.Stop();
                if (!_hoverHideTimer.IsRunning)
                {
                    _hoverHideTimer.Start();
                }
            }
            else
            {
                _hoverHideTimer.Stop();
            }
        }
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInside = false;
        if (IsCollapsed)
        {
            UpdateCollapsedHoverVisual(isHovered: false);
            return;
        }

        if (!_isPointerDown)
        {
            UpdateCursorShape(InputSystemCursorShape.Arrow);
        }

        _hoverShowTimer.Stop();
        _hoverHideTimer.Stop();
        _hoverHideTimer.Start();
    }

    private void OnToolbarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        if (e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed &&
            NativeMethods.GetCursorPos(out var cursorPt) &&
            NativeMethods.GetWindowRect(_hwnd, out var winRect))
        {
            // Always allow dragging the floating window by the top toolbar (especially in Interactive Mode).
            _isPointerDown = true;
            _isForwardingPointer = false;
            _isDraggingWindow = false;
            _activeResizeEdge = 0;
            _dragStartCursor = cursorPt;
            _dragStartRect = winRect;
            RootGrid.CapturePointer(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        var props = e.GetCurrentPoint(RootGrid).Properties;
        if (!props.IsLeftButtonPressed)
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out var cursorPt) ||
            !NativeMethods.GetWindowRect(_hwnd, out var winRect))
        {
            return;
        }

        if (IsCollapsed)
        {
            _isPointerDown = true;
            _isForwardingPointer = false;
            _isDraggingWindow = false;
            _morphedDuringDrag = false;
            _activeResizeEdge = 0;
            _dragStartCursor = cursorPt;
            _dragStartRect = winRect;
            RootGrid.CapturePointer(e.Pointer);
            e.Handled = true;
            return;
        }

        int edge = HitTestResizeEdge(cursorPt, winRect);

        // In Interactive Mode, non-edge left clicks forward directly to the target window.
        if (_isInteractiveMode && edge == 0)
        {
            var (nx, ny) = ComputeNormalizedPoint(e);
            if (InputForwarder.ForwardMouseButton(_selection.TargetHwnd, _selection.CropRect, nx, ny, isDown: true, isRightButton: false, out nint childHwnd))
            {
                _lastForwardedChildHwnd = childHwnd;
            }
            _isForwardingPointer = true;
            RootGrid.CapturePointer(e.Pointer);
            InteractiveInputSink.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }

        _isPointerDown = true;
        _isForwardingPointer = false;
        _isDraggingWindow = false;
        _activeResizeEdge = edge;
        _dragStartCursor = cursorPt;
        _dragStartRect = winRect;
        RootGrid.CapturePointer(e.Pointer);
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!NativeMethods.GetCursorPos(out var currentPt))
        {
            return;
        }

        if (_isForwardingPointer)
        {
            var (nx, ny) = ComputeNormalizedPoint(e);
            bool down = e.GetCurrentPoint(RootGrid).Properties.IsLeftButtonPressed;
            InputForwarder.ForwardMouseMove(_selection.TargetHwnd, _selection.CropRect, nx, ny, leftButtonDown: down);
            if (!down)
            {
                _isForwardingPointer = false;
                RootGrid.ReleasePointerCapture(e.Pointer);
            }
            return;
        }

        if (!_isPointerDown)
        {
            if (IsCollapsed)
            {
                UpdateCursorShape(InputSystemCursorShape.Hand);
                return;
            }

            if (NativeMethods.GetWindowRect(_hwnd, out var curRect))
            {
                int hoverEdge = HitTestResizeEdge(currentPt, curRect);
                UpdateCursorShape(GetCursorForResizeEdge(hoverEdge));
                if (_isInteractiveMode)
                {
                    UpdateInteractiveToolbarByCursor(currentPt, curRect);
                }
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

        if (IsCollapsed)
        {
            HandleCollapsedDragMove(currentPt, dx, dy);
            return;
        }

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
            if (Win32WindowHelper.TryGetMonitorBoundsForPoint(currentPt, out var resizeMonitor, out _) &&
                adjusted.Top < resizeMonitor.Top)
            {
                int shift = resizeMonitor.Top - adjusted.Top;
                adjusted.Top += shift;
                adjusted.Bottom += shift;
            }

            AppWindow.MoveAndResize(new RectInt32(
                adjusted.Left,
                adjusted.Top,
                Math.Max(1, adjusted.Width),
                Math.Max(1, adjusted.Height)));
            return;
        }

        if (!_isDraggingWindow && (Math.Abs(dx) >= 4 || Math.Abs(dy) >= 4))
        {
            _isDraggingWindow = true;
        }

        if (_isDraggingWindow)
        {
            var (clampedX, clampedY) = ClampExpandedWindowPosition(
                _dragStartRect.Left + dx,
                _dragStartRect.Top + dy,
                _dragStartRect.Width,
                _dragStartRect.Height,
                currentPt);

            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                clampedX,
                clampedY,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isForwardingPointer)
        {
            var (nx, ny) = ComputeNormalizedPoint(e);
            InputForwarder.ForwardMouseButton(_selection.TargetHwnd, _selection.CropRect, nx, ny, isDown: false, isRightButton: false, out _);
            _isForwardingPointer = false;
            RootGrid.ReleasePointerCapture(e.Pointer);
            InteractiveInputSink.Focus(FocusState.Programmatic);
            e.Handled = true;
            return;
        }

        if (_isPointerDown)
        {
            bool shouldExpand = IsCollapsed && !_isDraggingWindow;
            EndWindowDrag(e.Pointer);
            if (shouldExpand)
            {
                ExpandFromCollapsed();
                e.Handled = true;
            }
        }
    }

    private void OnRootPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _isPointerDown = false;
        _isForwardingPointer = false;
        _isDraggingWindow = false;
        _morphedDuringDrag = false;
        _activeResizeEdge = 0;
    }

    private void EndWindowDrag(Pointer pointer)
    {
        _isPointerDown = false;
        _isForwardingPointer = false;
        _isDraggingWindow = false;
        _morphedDuringDrag = false;
        _activeResizeEdge = 0;
        RootGrid.ReleasePointerCapture(pointer);
        if (_isInteractiveMode && !IsCollapsed)
        {
            InteractiveInputSink.Focus(FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Clamps an expanded floating window's drag position so its top toolbar never clips above
    /// the current monitor's top edge, while allowing free cross-monitor horizontal movement.
    /// </summary>
    private (int X, int Y) ClampExpandedWindowPosition(int x, int y, int width, int height, NativeMethods.POINT cursorPt)
    {
        double dpiScale = NativeMethods.GetDpiScaleForPoint(cursorPt);
        Win32WindowHelper.TryGetMonitorBoundsForPoint(cursorPt, out var monitorRect, out _);
        var virtualRect = Win32WindowHelper.GetVirtualScreenBounds();

        int minVisibleHeight = Math.Min(Math.Max(1, height), Math.Max(36, (int)Math.Round(40 * dpiScale)));
        int minVisibleWidth = Math.Min(Math.Max(1, width), Math.Max(48, (int)Math.Round(64 * dpiScale)));

        int minY = monitorRect.Top;
        int maxY = Math.Max(minY, monitorRect.Bottom - minVisibleHeight);
        int clampedY = Math.Clamp(y, minY, maxY);

        int minX = virtualRect.Left - width + minVisibleWidth;
        int maxX = Math.Max(minX, virtualRect.Right - minVisibleWidth);
        int clampedX = Math.Clamp(x, minX, maxX);

        return (clampedX, clampedY);
    }

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        if (IsCollapsed)
        {
            ExpandFromCollapsed();
        }
        else
        {
            CollapseToNearestEdge();
        }
    }

    private void OnCollapseMenuClick(object sender, RoutedEventArgs e)
    {
        if (IsCollapsed)
        {
            ExpandFromCollapsed();
        }
        else
        {
            CollapseToNearestEdge();
        }
    }

    private void UpdateCollapseMenuAndTooltip()
    {
        if (IsCollapsed)
        {
            CollapseMenuItem.Text = LocalizationService.Get("Float.Menu.Expand");
            CollapseMenuIcon.Glyph = "\uE740";
        }
        else
        {
            CollapseMenuItem.Text = LocalizationService.Get("Float.Menu.Collapse");
            CollapseMenuIcon.Glyph = "\uE921";
        }

        string title = string.IsNullOrWhiteSpace(_selection.SourceTitle) ? "WinFloat" : _selection.SourceTitle;
        ToolTipService.SetToolTip(
            EdgeStripVisual,
            $"{title}\n{LocalizationService.Get("Float.Tip.EdgeStrip")}");
        ToolTipService.SetToolTip(
            FloatingBallVisual,
            $"{title}\n{LocalizationService.Get("Float.Tip.FloatingBall")}");
    }

    public void CollapseToNearestEdge(int? preferredCenterY = null)
    {
        if (IsCollapsed || _isDisposed)
        {
            return;
        }

        if (!NativeMethods.GetWindowRect(_hwnd, out var currentRect) ||
            currentRect.Width <= 0 || currentRect.Height <= 0)
        {
            return;
        }

        _savedExpandedRect = currentRect;
        Win32WindowHelper.TryGetMonitorBounds(_hwnd, out var monitorRect, out _);

        int centerX = currentRect.Left + currentRect.Width / 2;
        int centerY = preferredCenterY ?? (currentRect.Top + currentRect.Height / 2);
        CollapseMode targetMode = (centerX - monitorRect.Left) <= (monitorRect.Right - centerX)
            ? CollapseMode.EdgeLeft
            : CollapseMode.EdgeRight;

        _hoverShowTimer.Stop();
        _hoverHideTimer.Stop();
        SetToolbarVisible(false);
        HoverToolbar.Visibility = Visibility.Collapsed;
        InteractiveInputSink.Visibility = Visibility.Collapsed;
        SetOccludedFreezePromptVisible(false);
        StatusBadge.Visibility = Visibility.Collapsed;
        KeepAliveHintPill.Visibility = Visibility.Collapsed;
        AccessDeniedOverlay.Visibility = Visibility.Collapsed;
        TopEdgeRevealHandle.Visibility = Visibility.Collapsed;
        OpacityToast.Opacity = 0.0;
        VideoPanel.Visibility = Visibility.Collapsed;
        CollapsedOverlay.Visibility = Visibility.Visible;

        _collapseMode = targetMode;
        UpdateCapturePauseState();
        Win32WindowHelper.SetCornerPreference(_hwnd, 0);
        ApplyCollapsedModeGeometry(targetMode, monitorRect, centerX, centerY);
        UpdateCollapseMenuAndTooltip();
        UpdateCollapsedHoverVisual(isHovered: false);

        if (_options.IsAlwaysOnTop)
        {
            Win32WindowHelper.SetAlwaysOnTop(_hwnd, true);
        }
    }

    public void ExpandFromCollapsed()
    {
        if (!IsCollapsed || _isDisposed)
        {
            return;
        }

        _collapseMode = CollapseMode.Expanded;
        CollapsedOverlay.Visibility = Visibility.Collapsed;
        EdgeStripVisual.Visibility = Visibility.Collapsed;
        FloatingBallVisual.Visibility = Visibility.Collapsed;
        HoverToolbar.Visibility = Visibility.Visible;
        InteractiveInputSink.Visibility = Visibility.Visible;
        VideoPanel.Visibility = Visibility.Visible;

        int w = Math.Max(160, _savedExpandedRect.Width);
        int h = Math.Max(90, _savedExpandedRect.Height);
        var anchorPt = new NativeMethods.POINT
        {
            X = _savedExpandedRect.Left + w / 2,
            Y = _savedExpandedRect.Top + h / 2
        };
        var (clampedX, clampedY) = ClampExpandedWindowPosition(_savedExpandedRect.Left, _savedExpandedRect.Top, w, h, anchorPt);

        AppWindow.MoveAndResize(new RectInt32(clampedX, clampedY, w, h));
        Win32WindowHelper.SetCornerPreference(_hwnd, _options.CornerRadius);
        UpdateCapturePauseState();
        UpdateCollapseMenuAndTooltip();
        UpdateStatusBadge(_captureSource.State);
        UpdateTopEdgeHandleVisual();
        UpdateCursorShape(InputSystemCursorShape.Arrow);

        if (_options.IsAlwaysOnTop)
        {
            Win32WindowHelper.SetAlwaysOnTop(_hwnd, true);
        }

        if (_isInteractiveMode)
        {
            InteractiveInputSink.Focus(FocusState.Programmatic);
        }
    }

    private void ApplyCollapsedModeGeometry(CollapseMode mode, NativeMethods.RECT monitorRect, int anchorX, int anchorY)
    {
        double dpiScale = NativeMethods.GetDpiScaleForPoint(new NativeMethods.POINT { X = anchorX, Y = anchorY });
        _collapseMode = mode;

        if (mode == CollapseMode.EdgeLeft || mode == CollapseMode.EdgeRight)
        {
            int stripW = Math.Max(20, (int)Math.Round(22 * dpiScale));
            int stripH = Math.Max(80, (int)Math.Round(96 * dpiScale));
            int edgeMargin = Math.Max(8, (int)Math.Round(12 * dpiScale));

            int x = mode == CollapseMode.EdgeLeft ? monitorRect.Left : monitorRect.Right - stripW;
            int minY = monitorRect.Top + edgeMargin;
            int maxY = Math.Max(minY, monitorRect.Bottom - stripH - edgeMargin);
            int y = Math.Clamp(anchorY - stripH / 2, minY, maxY);

            EdgeStripVisual.HorizontalAlignment = mode == CollapseMode.EdgeLeft
                ? HorizontalAlignment.Left
                : HorizontalAlignment.Right;
            EdgeStripVisual.CornerRadius = mode == CollapseMode.EdgeLeft
                ? new CornerRadius(0, 7, 7, 0)
                : new CornerRadius(7, 0, 0, 7);
            EdgeStripChevron.Glyph = mode == CollapseMode.EdgeLeft ? "\uE76C" : "\uE76B";
            EdgeStripVisual.Visibility = Visibility.Visible;
            FloatingBallVisual.Visibility = Visibility.Collapsed;

            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                x,
                y,
                stripW,
                stripH,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

            // Guard against OS/WinUI minimum-width clamping: keep the docked edge flush with the monitor border.
            if (NativeMethods.GetWindowRect(_hwnd, out var actualRect))
            {
                if (mode == CollapseMode.EdgeRight && actualRect.Right != monitorRect.Right)
                {
                    int fixedX = monitorRect.Right - actualRect.Width;
                    NativeMethods.SetWindowPos(
                        _hwnd,
                        0,
                        fixedX,
                        actualRect.Top,
                        0,
                        0,
                        NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
                }

                AppLog.Info($"Collapsed mode={mode}, req=({x},{y},{stripW}x{stripH}), actual=({actualRect.Left},{actualRect.Top},{actualRect.Width}x{actualRect.Height})");
            }
        }
        else if (mode == CollapseMode.FloatingBall)
        {
            int ballSize = Math.Max(48, (int)Math.Round(52 * dpiScale));
            var virtualRect = Win32WindowHelper.GetVirtualScreenBounds();

            int x = Math.Clamp(anchorX - ballSize / 2, virtualRect.Left, Math.Max(virtualRect.Left, virtualRect.Right - ballSize));
            int y = Math.Clamp(anchorY - ballSize / 2, monitorRect.Top, Math.Max(monitorRect.Top, monitorRect.Bottom - ballSize));

            EdgeStripVisual.Visibility = Visibility.Collapsed;
            FloatingBallVisual.Visibility = Visibility.Visible;

            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                x,
                y,
                ballSize,
                ballSize,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

            if (NativeMethods.GetWindowRect(_hwnd, out var actualRect))
            {
                AppLog.Info($"Collapsed mode={mode}, req=({x},{y},{ballSize}x{ballSize}), actual=({actualRect.Left},{actualRect.Top},{actualRect.Width}x{actualRect.Height})");
            }
        }
    }

    private void HandleCollapsedDragMove(NativeMethods.POINT currentPt, int dx, int dy)
    {
        if (!_isDraggingWindow && (Math.Abs(dx) >= 5 || Math.Abs(dy) >= 5))
        {
            _isDraggingWindow = true;
        }

        if (!_isDraggingWindow)
        {
            return;
        }

        double dpiScale = NativeMethods.GetDpiScaleForPoint(currentPt);
        Win32WindowHelper.TryGetMonitorBoundsForPoint(currentPt, out var monitorRect, out _);

        int detachThreshold = Math.Max(32, (int)Math.Round(40 * dpiScale));
        int snapThreshold = Math.Max(16, (int)Math.Round(20 * dpiScale));

        if (_collapseMode == CollapseMode.EdgeLeft || _collapseMode == CollapseMode.EdgeRight)
        {
            int distFromEdge = _collapseMode == CollapseMode.EdgeLeft
                ? currentPt.X - monitorRect.Left
                : monitorRect.Right - currentPt.X;

            if (distFromEdge > detachThreshold)
            {
                // Pulled away from edge -> seamlessly morph into draggable floating ball centered under cursor.
                _morphedDuringDrag = true;
                ApplyCollapsedModeGeometry(CollapseMode.FloatingBall, monitorRect, currentPt.X, currentPt.Y);
                UpdateCollapsedHoverVisual(isHovered: true);
                return;
            }

            // Slide smoothly along the docked edge using actual window dimensions.
            NativeMethods.GetWindowRect(_hwnd, out var curRect);
            int curW = Math.Max(20, curRect.Width);
            int curH = Math.Max(80, curRect.Height);
            int edgeMargin = Math.Max(8, (int)Math.Round(12 * dpiScale));
            int x = _collapseMode == CollapseMode.EdgeLeft ? monitorRect.Left : monitorRect.Right - curW;
            int minY = monitorRect.Top + edgeMargin;
            int maxY = Math.Max(minY, monitorRect.Bottom - curH - edgeMargin);
            int targetY = _morphedDuringDrag ? currentPt.Y - curH / 2 : _dragStartRect.Top + dy;
            int clampedY = Math.Clamp(targetY, minY, maxY);

            NativeMethods.SetWindowPos(
                _hwnd,
                0,
                x,
                clampedY,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            return;
        }

        // Currently FloatingBall: snap to left/right edge when dragged close to monitor border.
        if (currentPt.X - monitorRect.Left <= snapThreshold)
        {
            _morphedDuringDrag = true;
            ApplyCollapsedModeGeometry(CollapseMode.EdgeLeft, monitorRect, currentPt.X, currentPt.Y);
            UpdateCollapsedHoverVisual(isHovered: true);
            return;
        }

        if (monitorRect.Right - currentPt.X <= snapThreshold)
        {
            _morphedDuringDrag = true;
            ApplyCollapsedModeGeometry(CollapseMode.EdgeRight, monitorRect, currentPt.X, currentPt.Y);
            UpdateCollapsedHoverVisual(isHovered: true);
            return;
        }

        NativeMethods.GetWindowRect(_hwnd, out var ballRect);
        int ballW = Math.Max(48, ballRect.Width);
        int ballH = Math.Max(48, ballRect.Height);
        var virtualRect = Win32WindowHelper.GetVirtualScreenBounds();
        int rawX = _morphedDuringDrag ? currentPt.X - ballW / 2 : _dragStartRect.Left + dx;
        int rawY = _morphedDuringDrag ? currentPt.Y - ballH / 2 : _dragStartRect.Top + dy;
        int clampedBallX = Math.Clamp(rawX, virtualRect.Left, Math.Max(virtualRect.Left, virtualRect.Right - ballW));
        int clampedBallY = Math.Clamp(rawY, monitorRect.Top, Math.Max(monitorRect.Top, monitorRect.Bottom - ballH));

        NativeMethods.SetWindowPos(
            _hwnd,
            0,
            clampedBallX,
            clampedBallY,
            0,
            0,
            NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    private void UpdateCollapsedHoverVisual(bool isHovered)
    {
        if (_collapseMode == CollapseMode.EdgeLeft || _collapseMode == CollapseMode.EdgeRight)
        {
            EdgeStripVisual.Opacity = isHovered ? 1.0 : 0.90;
            EdgeStripVisual.Width = isHovered ? 18 : 14;
        }
        else if (_collapseMode == CollapseMode.FloatingBall)
        {
            FloatingBallVisual.Opacity = isHovered ? 1.0 : 0.94;
        }
    }

    private (double NormX, double NormY) ComputeNormalizedPoint(PointerRoutedEventArgs e)
    {
        // Prefer physical screen coordinates against GetWindowRect(_hwnd) so coordinate mapping
        // stays 100% exact across resizes and High-DPI scaling (125%/150%/200%).
        if (NativeMethods.GetCursorPos(out var cur) &&
            NativeMethods.GetWindowRect(_hwnd, out var wr) &&
            wr.Width > 0 && wr.Height > 0)
        {
            return (
                Math.Clamp((cur.X - wr.Left) / (double)wr.Width, 0.0, 1.0),
                Math.Clamp((cur.Y - wr.Top) / (double)wr.Height, 0.0, 1.0));
        }

        var pt = e.GetCurrentPoint(VideoPanel).Position;
        double w = Math.Max(1.0, VideoPanel.ActualWidth);
        double h = Math.Max(1.0, VideoPanel.ActualHeight);
        return (Math.Clamp(pt.X / w, 0.0, 1.0), Math.Clamp(pt.Y / h, 0.0, 1.0));
    }

    private int HitTestResizeEdge(NativeMethods.POINT pt, NativeMethods.RECT rect)
    {
        if (IsCollapsed)
        {
            return 0;
        }

        int grip = GetScaledResizeGripPx();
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
        // In Interactive Mode or Collapsed Mode, ignore root double-tap.
        if (_isInteractiveMode || IsCollapsed)
        {
            return;
        }

        ToggleWakeOrRestash();
        e.Handled = true;
    }

    private void OnRootPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (IsCollapsed)
        {
            return;
        }

        int delta = e.GetCurrentPoint(RootGrid).Properties.MouseWheelDelta;
        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (ctrlState.HasFlag(CoreVirtualKeyStates.Down))
        {
            float step = delta > 0 ? 0.05f : -0.05f;
            ApplyContentOpacity(_options.ContentOpacity + step, showToast: true);
            e.Handled = true;
            return;
        }

        if (_isInteractiveMode)
        {
            var (nx, ny) = ComputeNormalizedPoint(e);
            InputForwarder.ForwardMouseWheel(_selection.TargetHwnd, _selection.CropRect, nx, ny, delta);
            e.Handled = true;
        }
    }

    private void OnInteractClick(object sender, RoutedEventArgs e)
    {
        SetInteractiveMode(InteractButton.IsChecked == true);
    }

    private void OnInteractMenuClick(object sender, RoutedEventArgs e)
    {
        SetInteractiveMode(InteractMenuItem.IsChecked);
    }

    private void SetInteractiveMode(bool enabled)
    {
        _isInteractiveMode = enabled;
        InteractButton.IsChecked = enabled;
        InteractMenuItem.IsChecked = enabled;
        UpdateKeepAliveHintPill();

        if (enabled)
        {
            _hoverShowTimer.Stop();
            if (_openFlyoutCount == 0)
            {
                SetToolbarVisible(false);
            }
            else
            {
                UpdateTopEdgeHandleVisual();
            }

            InteractiveInputSink.Focus(FocusState.Programmatic);
            ShowToast(LocalizationService.Get("Float.Toast.InteractOn"), 1400);
        }
        else
        {
            UpdateTopEdgeHandleVisual();
            _isImeComposing = false;
            _imeCompositionLength = 0;
            _suppressInputSinkTextChanged = true;
            try
            {
                InteractiveInputSink.Text = string.Empty;
            }
            finally
            {
                _suppressInputSinkTextChanged = false;
            }
            ShowToast(LocalizationService.Get("Float.Toast.InteractOff"), 900);
        }
    }

    private void OnInteractivePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Never intercept keys currently consumed by an IME (including VK_PROCESSKEY = 229 used by
        // TSF IMEs such as WeChat IME in floating composition mode).
        if (!_isInteractiveMode ||
            _isImeComposing ||
            _imeCompositionLength > 0 ||
            (int)e.Key == 229 ||
            (int)e.OriginalKey == 229)
        {
            return;
        }

        var ctrlState = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
        if (ctrlState.HasFlag(CoreVirtualKeyStates.Down))
        {
            switch (e.Key)
            {
                case VirtualKey.C:
                case VirtualKey.V:
                case VirtualKey.X:
                case VirtualKey.A:
                case VirtualKey.Z:
                case VirtualKey.Y:
                    InputForwarder.ForwardCtrlShortcut(_selection.TargetHwnd, (int)e.Key, _lastForwardedChildHwnd);
                    e.Handled = true;
                    return;
            }
        }

        int vk = (int)e.Key;
        switch (e.Key)
        {
            case VirtualKey.Enter:
            case VirtualKey.Back:
            case VirtualKey.Escape:
            case VirtualKey.Tab:
            case VirtualKey.Delete:
            case VirtualKey.Left:
            case VirtualKey.Right:
            case VirtualKey.Up:
            case VirtualKey.Down:
            case VirtualKey.Home:
            case VirtualKey.End:
            case VirtualKey.PageUp:
            case VirtualKey.PageDown:
                InputForwarder.ForwardKeyDown(_selection.TargetHwnd, vk, 1, _lastForwardedChildHwnd);
                InputForwarder.ForwardKeyUp(_selection.TargetHwnd, vk, unchecked((nint)0xC0000001), _lastForwardedChildHwnd);
                e.Handled = true;
                break;
        }
    }

    private void OnInteractiveCompositionStarted(TextBox sender, TextCompositionStartedEventArgs args)
    {
        _isImeComposing = true;
    }

    private void OnInteractiveCompositionChanged(TextBox sender, TextCompositionChangedEventArgs args)
    {
        _imeCompositionLength = args.Length;
        _isImeComposing = args.Length > 0;
        if (args.Length == 0)
        {
            DispatcherQueue.TryEnqueue(FlushInteractiveInputSink);
        }
    }

    private void OnInteractiveCompositionEnded(TextBox sender, TextCompositionEndedEventArgs args)
    {
        _isImeComposing = false;
        _imeCompositionLength = 0;
        DispatcherQueue.TryEnqueue(FlushInteractiveInputSink);
    }

    private void OnInteractiveSinkLostFocus(object sender, RoutedEventArgs e)
    {
        _isImeComposing = false;
        _imeCompositionLength = 0;
    }

    private void OnInteractiveTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInteractiveMode || _suppressInputSinkTextChanged || _isImeComposing || _imeCompositionLength > 0)
        {
            return;
        }

        if (string.IsNullOrEmpty(InteractiveInputSink.Text))
        {
            return;
        }

        DispatcherQueue.TryEnqueue(FlushInteractiveInputSink);
    }

    private void FlushInteractiveInputSink()
    {
        if (!_isInteractiveMode || _suppressInputSinkTextChanged || _isImeComposing || _imeCompositionLength > 0)
        {
            return;
        }

        string text = InteractiveInputSink.Text;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _suppressInputSinkTextChanged = true;
        try
        {
            InteractiveInputSink.Text = string.Empty;
        }
        finally
        {
            _suppressInputSinkTextChanged = false;
        }

        foreach (char ch in text)
        {
            if (ch == ' ')
            {
                // Send WM_KEYDOWN/UP alongside WM_CHAR so video players (play/pause) AND text editors both respond.
                InputForwarder.ForwardKeyDown(_selection.TargetHwnd, (int)VirtualKey.Space, 1, _lastForwardedChildHwnd);
                InputForwarder.ForwardChar(_selection.TargetHwnd, ch, 1, _lastForwardedChildHwnd);
                InputForwarder.ForwardKeyUp(_selection.TargetHwnd, (int)VirtualKey.Space, unchecked((nint)0xC0000001), _lastForwardedChildHwnd);
            }
            else
            {
                InputForwarder.ForwardChar(_selection.TargetHwnd, ch, 1, _lastForwardedChildHwnd);
            }
        }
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
        if (!IsCollapsed)
        {
            SetToolbarVisible(true);
        }
    }

    private void OnFlyoutClosed(object? sender, object e)
    {
        _openFlyoutCount = Math.Max(0, _openFlyoutCount - 1);
        if (!IsCollapsed && !_isPointerInside && _openFlyoutCount == 0)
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

    private void ScheduleForegroundWake()
    {
        // After uncloaking a cross-desktop source window (which may toggle SW_HIDE -> SW_SHOWNOACTIVATE),
        // restart WGC capture so frames resume cleanly, and trigger a lightweight foreground change to
        // the desktop shell window so Chromium's NativeWindowOcclusionTrackerWin recalculates visibility.
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            if (!_isDisposed && _sourceKeepAlive.IsEnabled)
            {
                _captureSource.Restart();
                nint shellHwnd = NativeMethods.GetShellWindow();
                if (shellHwnd != 0)
                {
                    NativeMethods.SetForegroundWindow(shellHwnd);
                }
            }
        };
        timer.Start();
    }

    private void SetKeepSourceAlive(bool enable, bool showToast, bool persistPreference, bool forActivation = false)
    {
        if (enable)
        {
            _wasActiveBeforeKeepAlive = _captureSource.TotalFramesArrived >= 3 && SecondsSince(_captureSource.LastFrameArrivalTicks) <= 3.0;
            _framesAtKeepAliveEnable = _captureSource.TotalFramesArrived;
            _hasCheckedKeepAliveFallback = false;

            bool ok = _sourceKeepAlive.Enable(_hwnd, out bool needsForegroundWake);
            if (!ok)
            {
                _options.KeepSourceAlive = false;
                KeepAliveButton.IsChecked = false;
                KeepAliveMenuItem.IsChecked = false;
                if (showToast)
                {
                    ShowToast(LocalizationService.Get("Float.Toast.KeepAliveDenied"), 1400);
                }
                return;
            }

            if (needsForegroundWake)
            {
                ScheduleForegroundWake();
            }

            _keepAliveEnabledTicks = Stopwatch.GetTimestamp();
            _options.KeepSourceAlive = true;
            KeepAliveButton.IsChecked = true;
            KeepAliveMenuItem.IsChecked = true;
            SetOccludedFreezePromptVisible(false);
            _keepAliveTimer.Start();
            UpdateStatusBadge(_captureSource.State);
            if (persistPreference)
            {
                _onKeepAlivePreferenceChanged?.Invoke(true);
            }

            if (showToast)
            {
                string toastKey = _sourceKeepAlive.ActiveMode == KeepAliveMode.InScreenBottom
                    ? "Float.Toast.KeepAliveInScreen"
                    : (persistPreference ? "Float.Toast.KeepAliveOnSaved" : "Float.Toast.KeepAliveOn");
                ShowToast(LocalizationService.Get(toastKey), 1400);
            }
        }
        else
        {
            _keepAliveTimer.Stop();
            _sourceKeepAlive.Disable(forActivation);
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
                ShowToast(LocalizationService.Get(persistPreference ? "Float.Toast.KeepAliveOffSaved" : "Float.Toast.KeepAliveOff"), 900);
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
        UpdateCapturePauseState();
        UpdatePauseVisual();
        UpdateStatusBadge(_captureSource.State);
    }

    private void OnFpsFlyoutOpened(object? sender, object e)
    {
        OnFlyoutOpened(sender, e);
        CustomFpsBox.Text = _options.TargetFps > 0 ? _options.TargetFps.ToString() : string.Empty;
    }

    private void OnFpsPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int fps))
        {
            ApplyFps(fps);
            FpsFlyout.Hide();
            ShowToast(fps <= 0 ? LocalizationService.Get("Float.Toast.FpsSync") : LocalizationService.Format("Float.Toast.FpsSet", fps), 800);
        }
    }

    private void OnApplyCustomFpsClick(object sender, RoutedEventArgs e)
    {
        TryApplyCustomFpsFromBox();
    }

    private void OnCustomFpsBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            TryApplyCustomFpsFromBox();
            e.Handled = true;
        }
    }

    private void TryApplyCustomFpsFromBox()
    {
        if (int.TryParse(CustomFpsBox.Text.Trim(), out int fps) && fps >= 1 && fps <= 240)
        {
            ApplyFps(fps);
            FpsFlyout.Hide();
            ShowToast(LocalizationService.Format("Float.Toast.FpsSet", fps), 800);
        }
        else
        {
            ShowToast(LocalizationService.Get("Float.Toast.FpsInvalid"), 1000);
        }
    }

    private void OnOpacitySliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_renderer is null || _suppressOpacitySliderChanged)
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
        if (IsCollapsed)
        {
            ExpandFromCollapsed();
        }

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
        _healthMonitorTimer.Stop();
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
