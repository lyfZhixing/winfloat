using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using WinFloat.Core.Models;
using WinFloat.Core.Services;
using WinFloat.Interop;
using WinRT.Interop;

namespace WinFloat.App.Views;

/// <summary>Lightweight Fluent settings window for WinFloat.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly AppSettings _current;
    private readonly Action<AppSettings> _onSaved;
    private readonly Action _onRequestExitForUpdate;
    private readonly Action<int, int> _onPositionSaved;
    private readonly GitHubUpdateService _updateService = new();
    private readonly CancellationTokenSource _cts = new();

    private UpdateCheckResult? _availableUpdate;
    private bool _isUpdating;
    private bool _isInitializing;
    private string _previewLanguage;
    private SelectorBarItem _selectedCategoryTab;

    public SettingsWindow(
        AppSettings current,
        Action<AppSettings> onSaved,
        Action onRequestExitForUpdate,
        Action<int, int> onPositionSaved)
    {
        _current = current;
        _onSaved = onSaved;
        _onRequestExitForUpdate = onRequestExitForUpdate;
        _onPositionSaved = onPositionSaved;
        _previewLanguage = LocalizationService.NormalizeLanguage(current.Language ?? LocalizationService.CurrentLanguage);

        InitializeComponent();
        _selectedCategoryTab = TabGeneral;
        ConfigureInitialSizeAndPosition();
        Closed += OnWindowClosed;

        _isInitializing = true;
        LoadValues();
        ApplyLocalization(_previewLanguage);
        SelectCategoryTab(TabGeneral);
        _isInitializing = false;
    }

    private void ConfigureInitialSizeAndPosition()
    {
        var workArea = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        double dpiScale = NativeMethods.GetDpiScaleForWindow(WindowNative.GetWindowHandle(this));
        int desiredW = (int)Math.Round(560 * dpiScale);
        int desiredH = (int)Math.Round(520 * dpiScale);
        int targetW = Math.Min(desiredW, Math.Max(480, workArea.Width - 64));
        int targetH = Math.Min(desiredH, Math.Max(440, workArea.Height - 64));
        AppWindow.Resize(new SizeInt32(targetW, targetH));

        int vx = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int vy = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int vw = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int vh = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);

        if (_current.SettingsWindowX is int savedX &&
            _current.SettingsWindowY is int savedY &&
            savedX >= vx - targetW + 100 && savedX <= vx + vw - 100 &&
            savedY >= vy && savedY <= vy + vh - 100)
        {
            AppWindow.Move(new PointInt32(savedX, savedY));
        }
        else
        {
            int centerX = workArea.X + Math.Max(0, (workArea.Width - targetW) / 2);
            int centerY = workArea.Y + Math.Max(0, (workArea.Height - targetH) / 2);
            AppWindow.Move(new PointInt32(centerX, centerY));
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _cts.Cancel();
        try
        {
            var pos = AppWindow.Position;
            if (pos.X > -30000 && pos.Y > -30000)
            {
                _onPositionSaved(pos.X, pos.Y);
            }
        }
        catch
        {
            // Ignore if AppWindow is already torn down.
        }
    }

    /// <summary>Switches to the Updates tab and triggers an immediate GitHub/Gitee Release update check.</summary>
    public void TriggerUpdateCheck()
    {
        SelectCategoryTab(TabUpdates);
        _ = RunCheckForUpdateAsync();
    }

    private void SelectCategoryTab(SelectorBarItem target)
    {
        _selectedCategoryTab = target;
        if (TabGeneral is not null) TabGeneral.IsSelected = ReferenceEquals(target, TabGeneral);
        if (TabDefaults is not null) TabDefaults.IsSelected = ReferenceEquals(target, TabDefaults);
        if (TabHotkeys is not null) TabHotkeys.IsSelected = ReferenceEquals(target, TabHotkeys);
        if (TabUpdates is not null) TabUpdates.IsSelected = ReferenceEquals(target, TabUpdates);

        if (CategoryTabs is not null)
        {
            CategoryTabs.SelectedItem = target;
        }

        UpdateCategoryPanels(target.Tag?.ToString());
    }

    private void OnCategoryTabsLoaded(object sender, RoutedEventArgs e)
    {
        SelectCategoryTab(_selectedCategoryTab);
    }

    private void OnCategoryTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_isInitializing || sender.SelectedItem is not SelectorBarItem selected)
        {
            return;
        }

        _selectedCategoryTab = selected;
        UpdateCategoryPanels(selected.Tag?.ToString());
    }

    private void UpdateCategoryPanels(string? tag)
    {
        if (GeneralPanel is null || DefaultsPanel is null || HotkeysPanel is null || UpdatesPanel is null)
        {
            return;
        }

        GeneralPanel.Visibility = tag == "general" || string.IsNullOrEmpty(tag) ? Visibility.Visible : Visibility.Collapsed;
        DefaultsPanel.Visibility = tag == "defaults" ? Visibility.Visible : Visibility.Collapsed;
        HotkeysPanel.Visibility = tag == "hotkeys" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPanel.Visibility = tag == "updates" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadValues()
    {
        SelectComboByTag(LanguageCombo, _previewLanguage);
        SelectComboByTag(ThemeCombo, _current.Theme);
        SelectComboByTag(UpdateSourceCombo, GitHubUpdateService.NormalizeUpdateSource(_current.UpdateSource));
        LoadFpsValue(_current.Defaults.TargetFps);
        SelectComboByTag(CornerCombo, _current.Defaults.CornerRadius.ToString());

        RootGrid.RequestedTheme = _current.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        StartupToggle.IsOn = _current.LaunchAtStartup || StartupHelper.IsEnabled();

        double opacityPercent = Math.Clamp(_current.Defaults.ContentOpacity, 0.2f, 1.0f) * 100.0;
        OpacitySlider.Value = opacityPercent;

        TopMostToggle.IsOn = _current.Defaults.IsAlwaysOnTop;
        AllDesktopsToggle.IsOn = _current.Defaults.ShowOnAllDesktops;

        SelectionHotkeyBox.Text = _current.Hotkeys.StartSelection;
        ToggleHotkeyBox.Text = _current.Hotkeys.ToggleAllVisibility;
        CollapseHotkeyBox.Text = string.IsNullOrWhiteSpace(_current.Hotkeys.ToggleAllCollapse)
            ? "Ctrl+Shift+M"
            : _current.Hotkeys.ToggleAllCollapse;
    }

    private void ApplyLocalization(string lang)
    {
        string G(string key) => LocalizationService.Get(key, lang);
        string onText = G("Settings.On");
        string offText = G("Settings.Off");

        Title = G("Settings.WindowTitle");
        HeadingText.Text = G("Settings.Heading");
        TabGeneral.Text = G("Settings.Tab.General");
        TabDefaults.Text = G("Settings.Tab.Defaults");
        TabHotkeys.Text = G("Settings.Tab.Hotkeys");
        TabUpdates.Text = G("Settings.Tab.Updates");

        LanguageLabel.Text = G("Settings.Language");
        ThemeLabel.Text = G("Settings.Theme");
        ThemeSystemItem.Content = G("Settings.Theme.System");
        ThemeLightItem.Content = G("Settings.Theme.Light");
        ThemeDarkItem.Content = G("Settings.Theme.Dark");
        StartupToggle.Header = G("Settings.Startup");
        StartupToggle.OnContent = onText;
        StartupToggle.OffContent = offText;

        DefaultFpsLabel.Text = G("Settings.DefaultFps");
        FpsSyncItem.Content = G("Settings.Fps.Sync");
        FpsCustomItem.Content = G("Settings.Fps.Custom");
        CustomFpsLabel.Text = G("Settings.Fps.CustomLabel");
        CustomFpsTextBox.PlaceholderText = G("Settings.Fps.CustomPlaceholder");

        int opacityPct = (int)Math.Round(OpacitySlider.Value);
        OpacityLabel.Text = string.Format(G("Settings.DefaultOpacity"), opacityPct);

        DefaultCornerLabel.Text = G("Settings.DefaultCorner");
        CornerNoneItem.Content = G("Float.Corner.None");
        CornerSmallItem.Content = G("Float.Corner.Small");
        CornerMediumItem.Content = G("Float.Corner.Medium");
        CornerLargeItem.Content = G("Float.Corner.Large");

        TopMostToggle.Header = G("Settings.DefaultTopMost");
        TopMostToggle.OnContent = onText;
        TopMostToggle.OffContent = offText;
        AllDesktopsToggle.Header = G("Settings.DefaultAllDesktops");
        AllDesktopsToggle.OnContent = onText;
        AllDesktopsToggle.OffContent = offText;

        SelectionHotkeyBox.Header = G("Settings.Hotkey.Selection");
        SelectionHotkeyBox.PlaceholderText = G("Settings.Hotkey.SelectionPlaceholder");
        ToggleHotkeyBox.Header = G("Settings.Hotkey.Toggle");
        ToggleHotkeyBox.PlaceholderText = G("Settings.Hotkey.TogglePlaceholder");
        CollapseHotkeyBox.Header = G("Settings.Hotkey.Collapse");
        CollapseHotkeyBox.PlaceholderText = G("Settings.Hotkey.CollapsePlaceholder");

        CurrentVersionText.Text = string.Format(G("Settings.CurrentVersion"), GitHubUpdateService.GetCurrentVersion());
        UpdateSourceLabel.Text = G("Settings.UpdateSource");
        UpdateSourceAutoItem.Content = G("Settings.UpdateSource.Auto");
        UpdateSourceGiteeItem.Content = G("Settings.UpdateSource.Gitee");
        UpdateSourceGitHubItem.Content = G("Settings.UpdateSource.GitHub");
        CheckUpdateButton.Content = G("Settings.CheckUpdate");
        InstallUpdateButton.Content = G("Settings.InstallUpdate");

        CancelButton.Content = G("Settings.Cancel");
        SaveButton.Content = G("Settings.Save");
    }

    private void OnLanguageComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        string? tag = (LanguageCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (!string.IsNullOrWhiteSpace(tag))
        {
            _previewLanguage = LocalizationService.NormalizeLanguage(tag);
            ApplyLocalization(_previewLanguage);
        }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }

        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private void LoadFpsValue(int targetFps)
    {
        int normalized = targetFps <= 0 ? 0 : Math.Clamp(targetFps, 1, 240);
        string tag = normalized.ToString();
        foreach (var item in FpsCombo.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                FpsCombo.SelectedItem = cbi;
                CustomFpsRow.Visibility = Visibility.Collapsed;
                return;
            }
        }

        SelectComboByTag(FpsCombo, "custom");
        CustomFpsTextBox.Text = normalized.ToString();
        CustomFpsRow.Visibility = Visibility.Visible;
    }

    private void OnFpsComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomFpsRow is null)
        {
            return;
        }

        bool isCustom = string.Equals((FpsCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), "custom", StringComparison.OrdinalIgnoreCase);
        CustomFpsRow.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        if (isCustom && string.IsNullOrWhiteSpace(CustomFpsTextBox.Text))
        {
            CustomFpsTextBox.Text = (_current.Defaults.TargetFps > 0 ? _current.Defaults.TargetFps : 60).ToString();
        }
    }

    private void OnOpacityChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (OpacityLabel is not null)
        {
            OpacityLabel.Text = string.Format(LocalizationService.Get("Settings.DefaultOpacity", _previewLanguage), (int)Math.Round(e.NewValue));
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string selHotkey = SelectionHotkeyBox.Text.Trim();
        string togHotkey = ToggleHotkeyBox.Text.Trim();
        string colHotkey = CollapseHotkeyBox.Text.Trim();

        if (!GlobalHotkeyService.TryParseHotkey(selHotkey, out _, out _) ||
            !GlobalHotkeyService.TryParseHotkey(togHotkey, out _, out _) ||
            !GlobalHotkeyService.TryParseHotkey(colHotkey, out _, out _))
        {
            SelectCategoryTab(TabHotkeys);
            SettingsErrorText.Text = LocalizationService.Get("Settings.Error.InvalidHotkey", _previewLanguage);
            SettingsErrorText.Visibility = Visibility.Visible;
            return;
        }

        int targetFps = 15;
        string? fpsTag = (FpsCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.Equals(fpsTag, "custom", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(CustomFpsTextBox.Text.Trim(), out int customFps) || customFps < 1 || customFps > 240)
            {
                SelectCategoryTab(TabDefaults);
                SettingsErrorText.Text = LocalizationService.Get("Settings.Error.InvalidFps", _previewLanguage);
                SettingsErrorText.Visibility = Visibility.Visible;
                return;
            }

            targetFps = customFps;
        }
        else if (int.TryParse(fpsTag, out int presetFps))
        {
            targetFps = presetFps;
        }

        var updated = new AppSettings
        {
            Version = _current.Version,
            Language = _previewLanguage,
            Theme = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "System",
            UpdateSource = GetSelectedUpdateSource(),
            LaunchAtStartup = StartupToggle.IsOn,
            Defaults = new FloatingViewOptions
            {
                TargetFps = targetFps,
                ContentOpacity = (float)(OpacitySlider.Value / 100.0),
                CornerRadius = int.TryParse((CornerCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int radius) ? radius : 10,
                IsAlwaysOnTop = TopMostToggle.IsOn,
                ShowOnAllDesktops = AllDesktopsToggle.IsOn
            },
            Hotkeys = new HotkeySettings
            {
                StartSelection = selHotkey,
                ToggleAllVisibility = togHotkey,
                ToggleAllCollapse = colHotkey
            },
            PerAppKeepAlive = new Dictionary<string, bool>(_current.PerAppKeepAlive, StringComparer.OrdinalIgnoreCase),
            SettingsWindowX = AppWindow.Position.X,
            SettingsWindowY = AppWindow.Position.Y
        };

        StartupHelper.SetEnabled(updated.LaunchAtStartup);
        _onSaved(updated);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private string GetSelectedUpdateSource()
        => GitHubUpdateService.NormalizeUpdateSource((UpdateSourceCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString());

    private void OnUpdateSourceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing)
        {
            return;
        }

        // Reset stale update result when user switches mirror so the next check uses the chosen source.
        _availableUpdate = null;
        if (!_isUpdating)
        {
            InstallUpdateButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        _ = RunCheckForUpdateAsync();
    }

    private async Task RunCheckForUpdateAsync()
    {
        if (_isUpdating)
        {
            return;
        }

        _isUpdating = true;
        _availableUpdate = null;
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.Visibility = Visibility.Collapsed;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = true;
        UpdateStatusText.Text = LocalizationService.Get("Update.Checking", _previewLanguage);
        UpdateStatusText.Visibility = Visibility.Visible;

        try
        {
            var result = await _updateService.CheckForUpdateAsync(GetSelectedUpdateSource(), _cts.Token);
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Visibility = Visibility.Collapsed;

            if (!result.Succeeded)
            {
                UpdateStatusText.Text = result.ErrorMessage ?? LocalizationService.Get("Update.CheckFailed", _previewLanguage);
                return;
            }

            if (result.HasUpdate)
            {
                _availableUpdate = result;
                double sizeMb = result.AssetSizeBytes > 0 ? result.AssetSizeBytes / (1024.0 * 1024.0) : 0;
                string sizeHint = sizeMb > 0 ? $" ({sizeMb:F1} MB · {result.SourceName})" : $" ({result.SourceName})";
                UpdateStatusText.Text = string.Format(LocalizationService.Get("Update.Found", _previewLanguage), result.LatestVersion, sizeHint);
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Text = string.Format(LocalizationService.Get("Update.UpToDate", _previewLanguage), result.CurrentVersion, result.SourceName);
            }
        }
        catch (OperationCanceledException)
        {
            // Window closed.
        }
        finally
        {
            _isUpdating = false;
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_isUpdating || _availableUpdate is null)
        {
            return;
        }

        _isUpdating = true;
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressBar.IsIndeterminate = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateStatusText.Text = string.Format(LocalizationService.Get("Update.DownloadingAsset", _previewLanguage), _availableUpdate.AssetName);

        try
        {
            var progress = new Progress<double>(p =>
            {
                int pct = (int)Math.Round(p * 100.0);
                UpdateProgressBar.Value = pct;
                UpdateStatusText.Text = pct < 96
                    ? string.Format(LocalizationService.Get("Update.DownloadingPercent", _previewLanguage), pct)
                    : LocalizationService.Get("Update.Extracting", _previewLanguage);
            });

            await _updateService.DownloadAndInstallAsync(
                _availableUpdate,
                progress,
                () => DispatcherQueue.TryEnqueue(() => _onRequestExitForUpdate()),
                _cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelled.
        }
        catch (Exception ex)
        {
            AppLog.Error("Install update failed", ex);
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = string.Format(LocalizationService.Get("Update.InstallFailed", _previewLanguage), ex.Message);
            _isUpdating = false;
            CheckUpdateButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = true;
        }
    }
}
