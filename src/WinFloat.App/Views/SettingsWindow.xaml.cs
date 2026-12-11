using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using WinFloat.Core.Models;
using WinFloat.Interop;

namespace WinFloat.App.Views;

/// <summary>Lightweight Fluent settings window for WinFloat.</summary>
public sealed partial class SettingsWindow : Window
{
    private readonly AppSettings _current;
    private readonly Action<AppSettings> _onSaved;

    public SettingsWindow(AppSettings current, Action<AppSettings> onSaved)
    {
        _current = current;
        _onSaved = onSaved;

        InitializeComponent();
        AppWindow.Resize(new SizeInt32(460, 620));
        LoadValues();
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
            }
        };

        StartupHelper.SetEnabled(updated.LaunchAtStartup);
        _onSaved(updated);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
