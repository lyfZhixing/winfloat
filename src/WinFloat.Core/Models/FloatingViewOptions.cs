namespace WinFloat.Core.Models;

/// <summary>Per-floating-view display and capture options.</summary>
public sealed class FloatingViewOptions
{
    public int TargetFps { get; set; } = 15;             // 1, 5, 15, 30, 60
    public float ContentOpacity { get; set; } = 1.0f;    // 0.20f ~ 1.0f
    public bool IsAlwaysOnTop { get; set; } = true;
    public bool ShowOnAllDesktops { get; set; } = true;
    public bool IsPaused { get; set; } = false;
    public bool KeepSourceAlive { get; set; } = false;
    public int CornerRadius { get; set; } = 10;          // 0 / 6 / 10 / 16
}
