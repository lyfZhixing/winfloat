namespace WinFloat.Core.Models;

/// <summary>Global persisted application settings stored in %LocalAppData%\WinFloat\settings.json.</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public string Theme { get; set; } = "System";
    public bool LaunchAtStartup { get; set; } = false;
    public FloatingViewOptions Defaults { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();
}

/// <summary>Global hotkey bindings.</summary>
public sealed class HotkeySettings
{
    public string StartSelection { get; set; } = "Ctrl+Shift+F";
    public string ToggleAllVisibility { get; set; } = "Ctrl+Shift+H";
}
