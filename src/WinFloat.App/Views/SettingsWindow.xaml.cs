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
    private readonly GitHubUpdateService _updateService = new();
    private readonly CancellationTokenSource _cts = new();

    private UpdateCheckResult? _availableUpdate;
    private bool _isUpdating;

    public SettingsWindow(AppSettings current, Action<AppSettings> onSaved, Action onRequestExitForUpdate)
    {
        _current = current;
        _onSaved = onSaved;
        _onRequestExitForUpdate = onRequestExitForUpdate;

        InitializeComponent();
        AppWindow.Resize(new SizeInt32(460, 680));
        CurrentVersionText.Text = $"当前版本: v{GitHubUpdateService.GetCurrentVersion()}";
        Closed += (_, _) => _cts.Cancel();
        LoadValues();
    }

    /// <summary>Triggers an immediate GitHub Release update check (used by the tray menu).</summary>
    public void TriggerUpdateCheck()
    {
        _ = RunCheckForUpdateAsync();
    }

    private void LoadValues()
    {
        SelectComboByTag(ThemeCombo, _current.Theme);
        SelectComboByTag(FpsCombo, _current.Defaults.TargetFps.ToString());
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

        var updated = new AppSettings
        {
            Version = _current.Version,
            Theme = (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "System",
            LaunchAtStartup = StartupToggle.IsOn,
            Defaults = new FloatingViewOptions
            {
                TargetFps = int.TryParse((FpsCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int fps) ? fps : 15,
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
            PerAppKeepAlive = new Dictionary<string, bool>(_current.PerAppKeepAlive, StringComparer.OrdinalIgnoreCase)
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
        UpdateStatusText.Text = "正在从 GitHub Releases 检查最新版本...";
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
                string sizeHint = sizeMb > 0 ? $"（{sizeMb:F1} MB）" : string.Empty;
                UpdateStatusText.Text = $"发现新版本 v{result.LatestVersion}{sizeHint}，点击右侧按钮下载并替换安装。";
                InstallUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                UpdateStatusText.Text = $"当前已是最新版本 (v{result.CurrentVersion})。";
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
