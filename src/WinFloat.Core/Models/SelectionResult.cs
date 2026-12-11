namespace WinFloat.Core.Models;

/// <summary>Result returned by the region/window picker overlay.</summary>
public sealed record SelectionResult(
    nint TargetHwnd,
    string SourceTitle,
    CaptureMode Mode,
    NormalizedRect CropRect,
    int InitialPhysicalWidth,
    int InitialPhysicalHeight);
