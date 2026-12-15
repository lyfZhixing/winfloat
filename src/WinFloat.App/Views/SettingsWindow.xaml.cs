using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using WinFloat.Core.Models;
using WinFloat.Core.Services;
using WinFloat.Interop;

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

        InitializeComponent();
        ConfigureInitialSizeAndPosition();
        CurrentVersionText.Text = $"当前版本: v{GitHubUpdateService.GetCurrentVersion()}";
        Closed += OnWindowClosed;
        LoadValues();
    }

    private void ConfigureInitialSizeAndPosition()
    {
        var workArea = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        int targetW = Math.Min(540, Math.Max(460, workArea.Width - 64));
        int targetH = Math.Min(860, Math.Max(600, workArea.Height - 48));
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

    /// <summary>Triggers an immediate GitHub Release update check (used by the tray menu).</summary>
    public void TriggerUpdateCheck()
    {
        _ = RunCheckForUpdateAsync();
    }

    private void LoadValues()
    {
        SelectComboByTag(ThemeCombo, _current.Theme);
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
        OpacityLabel.Text = $"默认内容透明度: {(int)Math.Round(opacityPercent)}%";

        TopMostToggle.IsOn = _current.Defaults.IsAlwaysOnTop;
        AllDesktopsToggle.IsOn = _current.Defaults.ShowOnAllDesktops;

        SelectionHotkeyBox.Text = _current.Hotkeys.StartSelection;
        ToggleHotkeyBox.Text = _current.Hotkeys.ToggleAllVisibility;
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
            OpacityLabel.Text = $"默认内容透明度: {(int)Math.Round(e.NewValue)}%";
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string selHotkey = SelectionHotkeyBox.Text.Trim();
        string togHotkey = ToggleHotkeyBox.Text.Trim();

        if (!GlobalHotkeyService.TryParseHotkey(selHotkey, out _, out _) ||
            !GlobalHotkeyService.TryParseHotkey(togHotkey, out _, out _))
        {
            SettingsErrorText.Text = "快捷键格式无效，请使用类似 Ctrl+Shift+F 的组合。";
            SettingsErrorText.Visibility = Visibility.Visible;
            return;
        }

        int targetFps = 15;
        string? fpsTag = (FpsCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (string.Equals(fpsTag, "custom", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(CustomFpsTextBox.Text.Trim(), out int customFps) || customFps < 1 || customFps > 240)
            {
                SettingsErrorText.Text = "自定义帧率必须是 1 ~ 240 之间的整数。";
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
            Theme = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "System",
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
                ToggleAllVisibility = togHotkey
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
        UpdateStatusText.Text = "正在从 Gitee / GitHub 检查最新版本...";
        UpdateStatusText.Visibility = Visibility.Visible;

        try
        {
            var result = await _updateService.CheckForUpdateAsync(_cts.Token);
            UpdateProgressBar.IsIndeterminate = false;
            UpdateProgressBar.Visibility = Visibility.Collapsed;

            if (!result.Succeeded)
            {
                UpdateStatusText.Text = result.ErrorMessage ?? "检查更新失败，请稍后重试。";
                return;
            }

            if (result.HasUpdate)
            {
                _availableUpdate = result;
                double sizeMb = result.AssetSizeBytes > 0 ? result.AssetSizeBytes / (1024.0 * 1024.0) : 0;
                string sizeHint = sizeMb > 0 ? $"（{sizeMb:F1} MB · {result.SourceName}）" : $"（{result.SourceName}）";
                UpdateStatusText.Text = $"发现新版本 v{result.LatestVersion}{sizeHint}，点击右侧按钮下载并替换安装。";
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Text = $"当前已是最新版本 (v{result.CurrentVersion} · 已通过 {result.SourceName} 验证)。";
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
        UpdateStatusText.Text = $"正在下载 {_availableUpdate.AssetName}...";

        try
        {
            var progress = new Progress<double>(p =>
            {
                int pct = (int)Math.Round(p * 100.0);
                UpdateProgressBar.Value = pct;
                UpdateStatusText.Text = pct < 96
                    ? $"正在下载更新包... {pct}%"
                    : "正在解压并准备替换重启...";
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
            UpdateStatusText.Text = $"下载或安装失败：{ex.Message}";
            _isUpdating = false;
            CheckUpdateButton.IsEnabled = true;
            InstallUpdateButton.IsEnabled = true;
        }
    }
}
