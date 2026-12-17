using Microsoft.Graphics.Canvas;
using Windows.Graphics;
using WinFloat.Core.Models;

namespace WinFloat.Core.Abstractions;

/// <summary>Unified capture source contract for window, region, or display capture backends.</summary>
public interface ICaptureSource : IDisposable
{
    nint TargetHwnd { get; }
    string SourceTitle { get; }
    int TargetFps { get; set; }
    bool IsPaused { get; set; }
    NormalizedRect CropRect { get; set; }
    SourceState State { get; }
    long TotalFramesArrived { get; }
    long LastFrameArrivalTicks { get; }

    /// <summary>
    /// Raised on the capture background thread. The bitmap is only valid during synchronous callback execution.
    /// </summary>
    event Action<CanvasBitmap, SizeInt32>? FrameReady;
    event Action<SourceState>? StateChanged;

    void Start();
    void Stop();
    void Restart();
}
