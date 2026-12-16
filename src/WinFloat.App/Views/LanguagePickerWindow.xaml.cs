using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using WinFloat.Core.Services;
using WinFloat.Interop;
using WinRT.Interop;

namespace WinFloat.App.Views;

/// <summary>
/// Compact first-run language chooser shown on initial launch (and on first launch after upgrading
/// from a version prior to multi-language support).
/// </summary>
public sealed partial class LanguagePickerWindow : Window
{
    private readonly Action<string> _onLanguageSelected;
    private string _selectedCode;
    private bool _committed;

    public LanguagePickerWindow(string? theme, Action<string> onLanguageSelected)
    {
        _onLanguageSelected = onLanguageSelected;
        _selectedCode = LocalizationService.DetectSystemLanguage();

        InitializeComponent();

        RootGrid.RequestedTheme = theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        ConfigureWindowSizeAndPosition();

        LanguageList.ItemsSource = LocalizationService.SupportedLanguages;
        SelectLanguageItem(_selectedCode);
        ApplyPreviewStrings(_selectedCode);

        Closed += OnWindowClosed;
    }

    private void ConfigureWindowSizeAndPosition()
    {
        nint hwnd = WindowNative.GetWindowHandle(this);
        double dpiScale = NativeMethods.GetDpiScaleForWindow(hwnd);
        int width = (int)Math.Round(380 * dpiScale);
        int height = (int)Math.Round(390 * dpiScale);

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        AppWindow.Resize(new SizeInt32(width, height));

        var workArea = DisplayArea.Primary?.WorkArea ?? new RectInt32(0, 0, 1920, 1080);
        int centerX = workArea.X + Math.Max(0, (workArea.Width - width) / 2);
        int centerY = workArea.Y + Math.Max(0, (workArea.Height - height) / 2);
        AppWindow.Move(new PointInt32(centerX, centerY));
    }

    private void SelectLanguageItem(string code)
    {
        foreach (var opt in LocalizationService.SupportedLanguages)
        {
            if (string.Equals(opt.Code, code, StringComparison.OrdinalIgnoreCase))
            {
                LanguageList.SelectedItem = opt;
                return;
            }
        }

        if (LocalizationService.SupportedLanguages.Count > 0)
        {
            LanguageList.SelectedIndex = 0;
        }
    }

    private void ApplyPreviewStrings(string code)
    {
        Title = LocalizationService.Get("LangPicker.WindowTitle", code);
        HeadingText.Text = LocalizationService.Get("LangPicker.Heading", code);
        SubtitleText.Text = LocalizationService.Get("LangPicker.Subtitle", code);
        ConfirmButton.Content = LocalizationService.Get("LangPicker.Confirm", code);
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageList.SelectedItem is LanguageOption opt)
        {
            _selectedCode = opt.Code;
            ApplyPreviewStrings(_selectedCode);
        }
    }

    private void OnLanguageListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        CommitAndClose();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        CommitAndClose();
    }

    private void CommitAndClose()
    {
        if (_committed)
        {
            return;
        }

        _committed = true;
        _onLanguageSelected(_selectedCode);
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (!_committed)
        {
            _committed = true;
            _onLanguageSelected(_selectedCode);
        }
    }
}
