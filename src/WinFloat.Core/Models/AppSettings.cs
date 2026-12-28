namespace WinFloat.Core.Models;

/// <summary>Global persisted application settings stored in %LocalAppData%\WinFloat\settings.json.</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    /// <summary>Selected UI language code (zh-CN, zh-TW, en-US, ja-JP, ko-KR). Null triggers first-run language picker.</summary>
    public string? Language { get; set; }
    public string Theme { get; set; } = "System";
    /// <summary>Preferred release mirror: "Auto" (Gitee first + GitHub fallback), "Gitee", or "GitHub".</summary>
    public string UpdateSource { get; set; } = "Auto";
    public bool LaunchAtStartup { get; set; } = false;
    public FloatingViewOptions Defaults { get; set; } = new();
    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>Per-application (process name) remembered KeepSourceAlive preference.</summary>
    public Dictionary<string, bool> PerAppKeepAlive { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Last saved physical top-left position of the Settings window (null = center on primary monitor).</summary>
    public int? SettingsWindowX { get; set; }
    public int? SettingsWindowY { get; set; }
}

/// <summary>Global hotkey bindings.</summary>
public sealed class HotkeySettings
{
    public string StartSelection { get; set; } = "Ctrl+Shift+F";
    public string ToggleAllVisibility { get; set; } = "Ctrl+Shift+H";
    public string ToggleAllCollapse { get; set; } = "Ctrl+Shift+M";
}
