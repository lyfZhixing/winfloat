using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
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
    private MenuFlyoutItem? _toggleCollapseItem;
    private MenuFlyoutSubItem? _activeViewsSubMenu;
    private MenuFlyoutItem? _settingsItem;
    private MenuFlyoutItem? _checkUpdateItem;
    private ToggleMenuFlyoutItem? _startupItem;
    private MenuFlyoutItem? _restartAsAdminItem;
    private MenuFlyoutItem? _exitItem;
    private SettingsWindow? _settingsWindow;
    private LanguagePickerWindow? _languagePickerWindow;
    private (int X, int Y)? _lastWindowPosition;
    private bool _hasShownStartupNotification;
    private bool _deferStartupNotificationUntilLanguagePicked;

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

        // Initialize UI language from saved settings or system culture before building UI controls.
        bool needsFirstRunLanguagePick = string.IsNullOrWhiteSpace(_sessionManager.Settings.Language);
        LocalizationService.SetLanguage(needsFirstRunLanguagePick
            ? LocalizationService.DetectSystemLanguage()
            : _sessionManager.Settings.Language);

        _newSelectionItem = new MenuFlyoutItem { Command = CreateCommand(StartSelection) };

        _toggleVisibilityItem = new MenuFlyoutItem { Command = CreateCommand(ToggleAllVisibility) };

        _toggleCollapseItem = new MenuFlyoutItem { Command = CreateCommand(ToggleAllCollapse) };

        _activeViewsSubMenu = new MenuFlyoutSubItem();

        _settingsItem = new MenuFlyoutItem { Command = CreateCommand(OpenSettings) };
        _checkUpdateItem = new MenuFlyoutItem { Command = CreateCommand(OpenSettingsAndCheckUpdate) };

        _startupItem = new ToggleMenuFlyoutItem
        {
            IsChecked = _sessionManager.Settings.LaunchAtStartup || StartupHelper.IsEnabled(),
            Command = CreateCommand(ToggleStartup)
        };

        _restartAsAdminItem = new MenuFlyoutItem { Command = CreateCommand(RestartAsAdmin) };

        _exitItem = new MenuFlyoutItem { Command = CreateCommand(_onExit) };

        var menu = new MenuFlyout();
        menu.Opening += (_, _) => UpdateMenuState();
        menu.Items.Add(_newSelectionItem);
        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(_toggleCollapseItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_activeViewsSubMenu);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_checkUpdateItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(_restartAsAdminItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(_exitItem);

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

        _deferStartupNotificationUntilLanguagePicked = needsFirstRunLanguagePick;
        TryCreateTrayIcon(attempt: 1);

        if (needsFirstRunLanguagePick)
        {
            ShowFirstRunLanguagePicker();
        }
    }

    private void ShowFirstRunLanguagePicker()
    {
        if (_languagePickerWindow is not null)
        {
            _languagePickerWindow.Activate();
            return;
        }

        _languagePickerWindow = new LanguagePickerWindow(
            _sessionManager.Settings.Theme,
            selectedCode =>
            {
                var settings = _sessionManager.Settings;
                settings.Language = LocalizationService.NormalizeLanguage(selectedCode);
                _sessionManager.SaveSettings(settings);
                LocalizationService.SetLanguage(settings.Language);
                UpdateMenuState();
            });
        _languagePickerWindow.Closed += (_, _) =>
        {
            _languagePickerWindow = null;
            if (_deferStartupNotificationUntilLanguagePicked)
            {
                _deferStartupNotificationUntilLanguagePicked = false;
                ShowStartupTrayNotification();
            }
        };
        _languagePickerWindow.Activate();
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
            if (!_deferStartupNotificationUntilLanguagePicked)
            {
                ShowStartupTrayNotification();
            }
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

    private void ShowStartupTrayNotification()
    {
        if (_hasShownStartupNotification || _taskbarIcon is null || !_taskbarIcon.IsCreated)
        {
            return;
        }

        _hasShownStartupNotification = true;
        try
        {
            string title = LocalizationService.Get("Tray.Started.Title");
            string msg = LocalizationService.Format("Tray.Started.Message", _sessionManager.Settings.Hotkeys.StartSelection);
            _taskbarIcon.ShowNotification(title, msg, NotificationIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Error("ShowStartupTrayNotification failed", ex);
        }
    }

    private static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void RestartAsAdmin()
    {
        if (IsRunningAsAdministrator())
        {
            return;
        }

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            _onExit();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // User cancelled UAC prompt; keep running normally.
            AppLog.Info("RestartAsAdmin cancelled by user (UAC)");
        }
        catch (Exception ex)
        {
            AppLog.Error("RestartAsAdmin failed", ex);
        }
    }

    private void RegisterHotkeys()
    {
        _hotkeyService?.Dispose();
        _hotkeyService = new GlobalHotkeyService();

        var hotkeys = _sessionManager.Settings.Hotkeys;
        string collapseHotkey = string.IsNullOrWhiteSpace(hotkeys.ToggleAllCollapse) ? "Ctrl+Shift+M" : hotkeys.ToggleAllCollapse;
        bool r1 = _hotkeyService.Register(hotkeys.StartSelection, () => _dispatcherQueue.TryEnqueue(StartSelection));
        bool r2 = _hotkeyService.Register(hotkeys.ToggleAllVisibility, () => _dispatcherQueue.TryEnqueue(ToggleAllVisibility));
        bool r3 = _hotkeyService.Register(collapseHotkey, () => _dispatcherQueue.TryEnqueue(ToggleAllCollapse));
        AppLog.Info($"Hotkeys registered: {hotkeys.StartSelection}={r1}, {hotkeys.ToggleAllVisibility}={r2}, {collapseHotkey}={r3}");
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

    private void ToggleAllCollapse()
    {
        if (_windows.Count == 0)
        {
            return;
        }

        // If all views are currently hidden by boss key, unhide them first so edge strips are visible.
        if (_sessionManager.AllHidden)
        {
            _sessionManager.AllHidden = false;
            foreach (var session in _sessionManager.Sessions)
            {
                session.IsVisible = true;
                if (_windows.TryGetValue(session.Id, out var w))
                {
                    w.SetVisibleAndSuspended(true);
                }
            }
        }

        bool anyExpanded = _windows.Values.Any(w => !w.IsCollapsed);
        if (anyExpanded)
        {
            // Collapse all expanded views and stagger vertical slots if multiple dock close together.
            var usedSlots = new List<(bool IsLeft, int CenterY)>();
            foreach (var window in _windows.Values)
            {
                if (window.IsCollapsed)
                {
                    continue;
                }

                int? preferredY = null;
                if (NativeMethods.GetWindowRect(window.WindowHandle, out var rect))
                {
                    Win32WindowHelper.TryGetMonitorBounds(window.WindowHandle, out var mon, out _);
                    double dpi = NativeMethods.GetDpiScaleForWindow(window.WindowHandle);
                    int step = Math.Max(90, (int)Math.Round(104 * dpi));
                    int cx = rect.Left + rect.Width / 2;
                    bool isLeft = (cx - mon.Left) <= (mon.Right - cx);
                    int cy = rect.Top + rect.Height / 2;

                    while (usedSlots.Any(s => s.IsLeft == isLeft && Math.Abs(s.CenterY - cy) < step))
                    {
                        cy += step;
                        if (cy > mon.Bottom - step)
                        {
                            cy = mon.Top + step;
                            break;
                        }
                    }

                    usedSlots.Add((isLeft, cy));
                    preferredY = cy;
                }

                window.CollapseToNearestEdge(preferredY);
            }
        }
        else
        {
            foreach (var window in _windows.Values)
            {
                window.ExpandFromCollapsed();
            }
        }

        UpdateMenuState();
    }

    private void UpdateMenuState()
    {
        var hotkeys = _sessionManager.Settings.Hotkeys;
        string collapseHotkey = string.IsNullOrWhiteSpace(hotkeys.ToggleAllCollapse) ? "Ctrl+Shift+M" : hotkeys.ToggleAllCollapse;

        if (_newSelectionItem is not null)
        {
            _newSelectionItem.Text = LocalizationService.Format("Tray.NewSelection", hotkeys.StartSelection);
        }

        if (_toggleVisibilityItem is not null)
        {
            _toggleVisibilityItem.IsEnabled = _windows.Count > 0;
            _toggleVisibilityItem.Text = _sessionManager.AllHidden
                ? LocalizationService.Format("Tray.ShowAll", hotkeys.ToggleAllVisibility)
                : LocalizationService.Format("Tray.HideAll", hotkeys.ToggleAllVisibility);
        }

        if (_toggleCollapseItem is not null)
        {
            _toggleCollapseItem.IsEnabled = _windows.Count > 0;
            bool allCollapsed = _windows.Count > 0 && _windows.Values.All(w => w.IsCollapsed);
            _toggleCollapseItem.Text = allCollapsed
                ? LocalizationService.Format("Tray.ExpandAll", collapseHotkey)
                : LocalizationService.Format("Tray.CollapseAll", collapseHotkey);
        }

        if (_activeViewsSubMenu is not null)
        {
            _activeViewsSubMenu.Text = LocalizationService.Get("Tray.ActiveViews");
        }

        if (_settingsItem is not null)
        {
            _settingsItem.Text = LocalizationService.Get("Tray.Settings");
        }

        if (_checkUpdateItem is not null)
        {
            _checkUpdateItem.Text = LocalizationService.Get("Tray.CheckUpdate");
        }

        if (_startupItem is not null)
        {
            _startupItem.Text = LocalizationService.Get("Tray.Startup");
            _startupItem.IsChecked = _sessionManager.Settings.LaunchAtStartup || StartupHelper.IsEnabled();
        }

        if (_restartAsAdminItem is not null)
        {
            bool isAdmin = IsRunningAsAdministrator();
            _restartAsAdminItem.Text = LocalizationService.Get(isAdmin ? "Tray.AlreadyAdmin" : "Tray.RestartAsAdmin");
            _restartAsAdminItem.IsEnabled = !isAdmin;
        }

        if (_exitItem is not null)
        {
            _exitItem.Text = LocalizationService.Get("Tray.Exit");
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
            _activeViewsSubMenu.Items.Add(new MenuFlyoutItem { Text = LocalizationService.Get("Tray.NoActiveViews"), IsEnabled = false });
            return;
        }

        foreach (var session in _sessionManager.Sessions)
        {
            var captured = session;
            string title = string.IsNullOrWhiteSpace(captured.Selection.SourceTitle)
                ? LocalizationService.Get("Tray.UntitledWindow")
                : captured.Selection.SourceTitle;
            if (title.Length > 34)
            {
                title = $"{title[..34]}…";
            }

            string badge = captured.SourceState switch
            {
                SourceState.Minimized => LocalizationService.Get("Tray.Badge.Minimized"),
                SourceState.Closed => LocalizationService.Get("Tray.Badge.Closed"),
                SourceState.AccessDenied => LocalizationService.Get("Tray.Badge.AccessDenied"),
                _ when captured.Options.IsPaused => LocalizationService.Get("Tray.Badge.Paused"),
                _ when !captured.IsVisible => LocalizationService.Get("Tray.Badge.Hidden"),
                _ => string.Empty
            };

            var sub = new MenuFlyoutSubItem { Text = $"{title}{badge}" };

            var toggleItem = new MenuFlyoutItem
            {
                Text = captured.IsVisible ? LocalizationService.Get("Tray.Hide") : LocalizationService.Get("Tray.Show"),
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
                Text = LocalizationService.Get("Tray.JumpToSource"),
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
                Text = LocalizationService.Get("Tray.Close"),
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
        LocalizationService.SetLanguage(updated.Language);
        RegisterHotkeys();

        foreach (var window in _windows.Values)
        {
            window.ApplyTheme(updated.Theme);
            window.ApplyLocalization();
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

        _languagePickerWindow?.Close();
        _languagePickerWindow = null;

        CloseAllWindows();
        _taskbarIcon?.Dispose();
        _taskbarIcon = null;
        _trayIcon?.Dispose();
        _trayIcon = null;
    }
}
