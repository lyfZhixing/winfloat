using System.Windows.Input;
using H.NotifyIcon;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using WinFloat.App.Views;
using WinFloat.Core.Models;
using WinFloat.Core.Services;
using WinFloat.Interop;

namespace WinFloat.App.Tray;

/// <summary>
/// Full system tray host managing active floating view sessions, stagger layout,
/// global hotkeys, dynamic active-views submenu, startup toggle, and settings.
/// </summary>
public sealed class TrayHost : IDisposable
{
    private readonly FloatingSessionManager _sessionManager;
    private readonly Action _onExit;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly RegionPickerOverlay _pickerOverlay = new();
    private readonly Dictionary<Guid, FloatingViewWindow> _windows = [];

    private GlobalHotkeyService? _hotkeyService;
    private TaskbarIcon? _taskbarIcon;
    private System.Drawing.Icon? _trayIcon;
    private MenuFlyoutItem? _newSelectionItem;
    private MenuFlyoutItem? _toggleVisibilityItem;
    private MenuFlyoutSubItem? _activeViewsSubMenu;
    private ToggleMenuFlyoutItem? _startupItem;
    private SettingsWindow? _settingsWindow;
    private (int X, int Y)? _lastWindowPosition;

    public TrayHost(FloatingSessionManager sessionManager, Action onExit)
    {
        _sessionManager = sessionManager;
        _onExit = onExit;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
    }

    public void Initialize()
    {
        // Recover any source windows left anchored off-screen after an unexpected crash.
        SourceWindowKeepAlive.RestoreOrphanedWindows();

        _newSelectionItem = new MenuFlyoutItem { Command = CreateCommand(StartSelection) };

        _toggleVisibilityItem = new MenuFlyoutItem { Command = CreateCommand(ToggleAllVisibility) };

        _activeViewsSubMenu = new MenuFlyoutSubItem { Text = "当前悬浮视图" };

        var settingsItem = new MenuFlyoutItem { Text = "偏好设置...", Command = CreateCommand(OpenSettings) };
        var checkUpdateItem = new MenuFlyoutItem { Text = "检查更新...", Command = CreateCommand(OpenSettingsAndCheckUpdate) };

        _startupItem = new ToggleMenuFlyoutItem
        {
            Text = "开机自启",
            IsChecked = _sessionManager.Settings.LaunchAtStartup || StartupHelper.IsEnabled(),
            Command = CreateCommand(ToggleStartup)
        };

        var exitItem = new MenuFlyoutItem { Text = "退出 WinFloat", Command = CreateCommand(_onExit) };

        var menu = new MenuFlyout();
        menu.Opening += (_, _) => UpdateMenuState();
        menu.Items.Add(_newSelectionItem);
        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_activeViewsSubMenu);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(checkUpdateItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(exitItem);

        // Register hotkeys first so they always work even if the shell tray icon needs a retry.
        RegisterHotkeys();
        UpdateMenuState();

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (File.Exists(iconPath))
        {
            _trayIcon = new System.Drawing.Icon(iconPath);
        }

        _taskbarIcon = new TaskbarIcon
        {
            ToolTipText = "WinFloat",
            Icon = _trayIcon,
            Id = Guid.NewGuid(),
            ContextMenuMode = ContextMenuMode.PopupMenu,
            ContextFlyout = menu
        };

        TryCreateTrayIcon(attempt: 1);
    }

    private void TryCreateTrayIcon(int attempt)
    {
        if (_taskbarIcon is null)
        {
            return;
        }

        try
        {
            _taskbarIcon.ForceCreate(enablesEfficiencyMode: false);
            AppLog.Info($"TrayIcon ForceCreate succeeded (attempt={attempt}, IsCreated={_taskbarIcon.IsCreated})");
        }
        catch (Exception ex)
        {
            AppLog.Error($"TrayIcon ForceCreate failed (attempt={attempt})", ex);
            if (attempt < 3)
            {
                var retryTimer = _dispatcherQueue.CreateTimer();
                retryTimer.Interval = TimeSpan.FromMilliseconds(500 * attempt);
                retryTimer.IsRepeating = false;
                retryTimer.Tick += (_, _) => TryCreateTrayIcon(attempt + 1);
                retryTimer.Start();
            }
        }
    }

    private void RegisterHotkeys()
    {
        _hotkeyService?.Dispose();
        _hotkeyService = new GlobalHotkeyService();

        var hotkeys = _sessionManager.Settings.Hotkeys;
        bool r1 = _hotkeyService.Register(hotkeys.StartSelection, () => _dispatcherQueue.TryEnqueue(StartSelection));
        bool r2 = _hotkeyService.Register(hotkeys.ToggleAllVisibility, () => _dispatcherQueue.TryEnqueue(ToggleAllVisibility));
        AppLog.Info($"Hotkeys registered: {hotkeys.StartSelection}={r1}, {hotkeys.ToggleAllVisibility}={r2}");
    }

    private async void StartSelection()
    {
        AppLog.Info("StartSelection triggered");
        try
        {
            var result = await _pickerOverlay.PickAsync();
            AppLog.Info(result is null
                ? "Selection cancelled or null"
                : $"Selection returned hwnd=0x{result.TargetHwnd:X}, mode={result.Mode}, size={result.InitialPhysicalWidth}x{result.InitialPhysicalHeight}");

            if (result is null)
            {
                return;
            }

            _dispatcherQueue.TryEnqueue(() => OpenFloatingView(result));
        }
        catch (Exception ex)
        {
            AppLog.Error("StartSelection failed", ex);
        }
    }

    private void OpenFloatingView(SelectionResult selection)
    {
        AppLog.Info($"OpenFloatingView start hwnd=0x{selection.TargetHwnd:X}");
        try
        {
            string? appKey = Win32WindowHelper.TryGetProcessKey(selection.TargetHwnd);
            var session = _sessionManager.CreateSession(selection, appKey);
            var window = new FloatingViewWindow(
                selection,
                session.Options,
                onCloseAllRequested: CloseAllWindows,
                onKeepAlivePreferenceChanged: enabled => _sessionManager.SetAppKeepAlivePreference(appKey, enabled));
            window.ApplyTheme(_sessionManager.Settings.Theme);

            // Tile new floating window into a non-overlapping slot inside the primary work area.
            var workArea = DisplayArea.Primary?.WorkArea ?? new Windows.Graphics.RectInt32(0, 0, 1920, 1080);
            int winW = Math.Clamp(selection.InitialPhysicalWidth, 240, 480);
            double aspect = Math.Max(1, selection.InitialPhysicalWidth) / (double)Math.Max(1, selection.InitialPhysicalHeight);
            int winH = (int)Math.Max(90, Math.Round(winW / aspect));

            var occupied = new List<(int Left, int Top, int Right, int Bottom)>(_windows.Count);
            foreach (var existing in _windows.Values)
            {
                try
                {
                    var p = existing.AppWindow.Position;
                    var s = existing.AppWindow.Size;
                    if (s.Width > 0 && s.Height > 0)
                    {
                        occupied.Add((p.X, p.Y, p.X + s.Width, p.Y + s.Height));
                    }
                }
                catch
                {
                    // Ignore closing windows.
                }
            }

            var pos = FloatingSessionManager.ComputeNextTilePosition(
                occupied,
                winW,
                winH,
                workArea.X,
                workArea.Y,
                workArea.X + workArea.Width,
                workArea.Y + workArea.Height);

            _lastWindowPosition = pos;
            window.MoveTo(pos.X, pos.Y);

            _windows[session.Id] = window;
            window.SourceStateUpdated += state =>
            {
                session.SourceState = state;
                _dispatcherQueue.TryEnqueue(UpdateMenuState);
            };
            window.Closed += (_, _) =>
            {
                _windows.Remove(session.Id);
                _sessionManager.RemoveSession(session.Id);
                if (_windows.Count == 0)
                {
                    _lastWindowPosition = null;
                }

                UpdateMenuState();
            };

            window.Activate();
            if (session.Options.IsAlwaysOnTop)
            {
                Win32WindowHelper.SetAlwaysOnTop(window.WindowHandle, true);
            }

            UpdateMenuState();

            var exStyle = NativeMethods.GetWindowLongPtr(window.WindowHandle, NativeMethods.GWL_EXSTYLE);
            bool hasTopMost = (exStyle & NativeMethods.WS_EX_TOPMOST) != 0;
            bool hasToolWin = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
            AppLog.Info($"OpenFloatingView activated hwnd=0x{window.WindowHandle:X}, topMost={hasTopMost}, toolWin={hasToolWin}");
        }
        catch (Exception ex)
        {
            AppLog.Error("OpenFloatingView failed", ex);
        }
    }

    private void ToggleAllVisibility()
    {
        if (_windows.Count == 0)
        {
            return;
        }

        _sessionManager.AllHidden = !_sessionManager.AllHidden;
        bool visible = !_sessionManager.AllHidden;

        foreach (var session in _sessionManager.Sessions)
        {
            session.IsVisible = visible;
            if (_windows.TryGetValue(session.Id, out var window))
            {
                window.SetVisibleAndSuspended(visible);
            }
        }

        UpdateMenuState();
    }

    private void UpdateMenuState()
    {
        var hotkeys = _sessionManager.Settings.Hotkeys;

        if (_newSelectionItem is not null)
        {
            _newSelectionItem.Text = $"新建悬浮视图... ({hotkeys.StartSelection})";
        }

        if (_toggleVisibilityItem is not null)
        {
            _toggleVisibilityItem.IsEnabled = _windows.Count > 0;
            _toggleVisibilityItem.Text = _sessionManager.AllHidden
                ? $"显示全部悬浮窗 ({hotkeys.ToggleAllVisibility})"
                : $"隐藏全部悬浮窗 ({hotkeys.ToggleAllVisibility})";
        }

        if (_startupItem is not null)
        {
            _startupItem.IsChecked = _sessionManager.Settings.LaunchAtStartup || StartupHelper.IsEnabled();
        }

        PopulateActiveViewsMenu();
    }

    private void PopulateActiveViewsMenu()
    {
        if (_activeViewsSubMenu is null)
        {
            return;
        }

        _activeViewsSubMenu.Items.Clear();

        if (_sessionManager.Sessions.Count == 0)
        {
            _activeViewsSubMenu.Items.Add(new MenuFlyoutItem { Text = "暂无活跃视图", IsEnabled = false });
            return;
        }

        foreach (var session in _sessionManager.Sessions)
        {
            var captured = session;
            string title = string.IsNullOrWhiteSpace(captured.Selection.SourceTitle)
                ? "未命名窗口"
                : captured.Selection.SourceTitle;
            if (title.Length > 34)
            {
                title = $"{title[..34]}…";
            }

            string badge = captured.SourceState switch
            {
                SourceState.Minimized => " [最小化]",
                SourceState.Closed => " [已关闭]",
                SourceState.AccessDenied => " [权限不足]",
                _ when captured.Options.IsPaused => " [已暂停]",
                _ when !captured.IsVisible => " [已隐藏]",
                _ => string.Empty
            };

            var sub = new MenuFlyoutSubItem { Text = $"{title}{badge}" };

            var toggleItem = new MenuFlyoutItem
            {
                Text = captured.IsVisible ? "隐藏" : "显示",
                Command = CreateCommand(() =>
                {
                    captured.IsVisible = !captured.IsVisible;
                    if (_windows.TryGetValue(captured.Id, out var win))
                    {
                        win.SetVisibleAndSuspended(captured.IsVisible);
                    }

                    UpdateMenuState();
                })
            };

            var jumpItem = new MenuFlyoutItem
            {
                Text = "跳回源窗口",
                Command = CreateCommand(() =>
                {
                    if (_windows.TryGetValue(captured.Id, out var win))
                    {
                        win.JumpToSource();
                    }
                    else
                    {
                        Win32WindowHelper.ActivateSourceWindow(captured.Selection.TargetHwnd);
                    }
                })
            };

            var closeItem = new MenuFlyoutItem
            {
                Text = "关闭",
                Command = CreateCommand(() =>
                {
                    if (_windows.TryGetValue(captured.Id, out var win))
                    {
                        win.Close();
                    }
                })
            };

            sub.Items.Add(toggleItem);
            sub.Items.Add(jumpItem);
            sub.Items.Add(closeItem);
            _activeViewsSubMenu.Items.Add(sub);
        }
    }

    private void OpenSettings()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _sessionManager.Settings,
            ApplyUpdatedSettings,
            _onExit,
            _sessionManager.SaveSettingsWindowPosition);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Activate();
    }

    private void OpenSettingsAndCheckUpdate()
    {
        OpenSettings();
        _settingsWindow?.TriggerUpdateCheck();
    }

    private void ApplyUpdatedSettings(AppSettings updated)
    {
        _sessionManager.SaveSettings(updated);
        RegisterHotkeys();

        foreach (var window in _windows.Values)
        {
            window.ApplyTheme(updated.Theme);
        }

        UpdateMenuState();
    }

    private void ToggleStartup()
    {
        if (_startupItem is null)
        {
            return;
        }

        bool currentlyEnabled = _sessionManager.Settings.LaunchAtStartup || StartupHelper.IsEnabled();
        bool enabled = !currentlyEnabled;
        StartupHelper.SetEnabled(enabled);

        var settings = _sessionManager.Settings;
        settings.LaunchAtStartup = enabled;
        _sessionManager.SaveSettings(settings);
        _startupItem.IsChecked = enabled;
    }

    private void CloseAllWindows()
    {
        foreach (var window in _windows.Values.ToArray())
        {
            window.Close();
        }

        _windows.Clear();
        _sessionManager.ClearSessions();
        _lastWindowPosition = null;
        UpdateMenuState();
    }

    private ICommand CreateCommand(Action action) => new DispatcherCommand(_dispatcherQueue, action);

    private sealed class DispatcherCommand(DispatcherQueue dispatcher, Action action) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => dispatcher.TryEnqueue(() => action());
    }

    public void Dispose()
    {
        _hotkeyService?.Dispose();
        _hotkeyService = null;

        _settingsWindow?.Close();
        _settingsWindow = null;

        CloseAllWindows();
        _taskbarIcon?.Dispose();
        _taskbarIcon = null;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
