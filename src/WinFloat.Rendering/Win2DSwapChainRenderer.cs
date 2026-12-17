using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Windows.Foundation;
using Windows.Graphics;
using WinFloat.Core.Models;

namespace WinFloat.Rendering;

/// <summary>
/// Renders zero-copy <see cref="CanvasBitmap"/> frames into a WinUI 3 <see cref="CanvasSwapChainPanel"/>
/// with normalized region cropping, high-quality scaling, and pure content opacity.
/// </summary>
public sealed class Win2DSwapChainRenderer : IDisposable
{
    private const float DefaultDpi = 96.0f;

    private readonly object _sync = new();
    private readonly CanvasSwapChainPanel _panel;
    private readonly CanvasDevice? _dedicatedDevice;

    private CanvasSwapChain? _swapChain;
    private CanvasRenderTarget? _lastFrame;
    private SizeInt32 _lastFrameSize;
    private float _panelWidth;
    private float _panelHeight;
    private float _dpi = DefaultDpi;
    private float _contentOpacity = 1.0f;
    private int _pendingOpacityRepaint;
    private NormalizedRect _cropRect = NormalizedRect.Full;
    private int _loggedFirstRender;
    private bool _isDisposed;

    public Win2DSwapChainRenderer(CanvasSwapChainPanel panel, NormalizedRect? cropRect = null, float contentOpacity = 1.0f, CanvasDevice? device = null)
    {
        _panel = panel;
        _dedicatedDevice = device;
        _cropRect = (cropRect ?? NormalizedRect.Full).Clamp();
        _contentOpacity = Math.Clamp(contentOpacity, 0.2f, 1.0f);

        _panel.SizeChanged += OnPanelSizeChanged;
        _panel.CompositionScaleChanged += OnCompositionScaleChanged;
        if (_dedicatedDevice is null)
        {
            SharedGraphicsDevice.Instance.DeviceRecreated += OnDeviceRecreated;
        }

        UpdateMetricsFromPanel();
        EnsureSwapChain();
    }

    /// <summary>Gets or sets the normalized crop region (0.0 to 1.0).</summary>
    public NormalizedRect CropRect
    {
        get
        {
            lock (_sync)
            {
                return _cropRect;
            }
        }
        set
        {
            lock (_sync)
            {
                _cropRect = value.Clamp();
            }
        }
    }

    /// <summary>Gets or sets the pure texture opacity (0.20 to 1.00).</summary>
    public float ContentOpacity
    {
        get => Volatile.Read(ref _contentOpacity);
        set
        {
            float clamped = Math.Clamp(value, 0.2f, 1.0f);
            Volatile.Write(ref _contentOpacity, clamped);

            // Never block the UI thread on _sync / SwapChain.Present (which can deadlock with WGC's
            // background RenderFrame thread during rapid Ctrl+Wheel scrolling). Coalesce and run on
            // the thread pool with non-blocking TryEnter so static/paused views still update immediately.
            if (Interlocked.Exchange(ref _pendingOpacityRepaint, 1) == 0)
            {
                ThreadPool.QueueUserWorkItem(_ => RepaintCachedFrameNonBlocking());
            }
        }
    }

    private void RepaintCachedFrameNonBlocking()
    {
        Interlocked.Exchange(ref _pendingOpacityRepaint, 0);

        // If WGC's RenderFrame already holds _sync, the in-flight frame will pick up the new opacity.
        if (!Monitor.TryEnter(_sync))
        {
            return;
        }

        try
        {
            if (!_isDisposed && _swapChain is not null && _lastFrame is not null && _lastFrameSize.Width > 0 && _lastFrameSize.Height > 0)
            {
                try
                {
                    DrawAndPresentLocked(_lastFrame, _lastFrameSize);
                }
                catch
                {
                    // Ignore transient redraw error.
                }
            }
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>
    /// Draws a frame onto the swap chain using the current crop rectangle and content opacity.
    /// Safe to invoke from the WGC background thread.
    /// </summary>
    public void RenderFrame(CanvasBitmap bitmap, SizeInt32 contentSize)
    {
        if (contentSize.Width <= 0 || contentSize.Height <= 0)
        {
            return;
        }

        lock (_sync)
        {
            if (_isDisposed || _swapChain is null)
            {
                return;
            }

            if (_panelWidth <= 0 || _panelHeight <= 0)
            {
                return;
            }

            try
            {
                CacheLastFrameLocked(bitmap, contentSize);
                DrawAndPresentLocked(bitmap, contentSize);
            }
            catch (Exception ex)
            {
                WinFloat.Core.Services.AppLog.Error("Renderer RenderFrame failed", ex);
            }
        }
    }

    /// <summary>Resizes the swap chain if the panel dimensions or DPI changed.</summary>
    public void UpdateSize(float width, float height, float dpi)
    {
        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            _panelWidth = Math.Max(0, width);
            _panelHeight = Math.Max(0, height);
            _dpi = Math.Max(DefaultDpi * 0.5f, dpi);

            if (_panelWidth <= 0 || _panelHeight <= 0)
            {
                return;
            }

            if (_swapChain is null)
            {
                CreateSwapChainLocked();
            }
            else
            {
                try
                {
                    _swapChain.ResizeBuffers(_panelWidth, _panelHeight, _dpi);
                }
                catch
                {
                    CreateSwapChainLocked();
                }
            }

            // Immediately re-present the cached last frame so resizing static windows never shows black or clipped regions.
            if (_swapChain is not null && _lastFrame is not null && _lastFrameSize.Width > 0 && _lastFrameSize.Height > 0)
            {
                try
                {
                    DrawAndPresentLocked(_lastFrame, _lastFrameSize);
                }
                catch
                {
                    // Ignore transient redraw error during rapid resize.
                }
            }
        }
    }

    public void Dispose()
    {
        CanvasSwapChain? swapChain;
        CanvasRenderTarget? lastFrame;
        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            swapChain = _swapChain;
            _swapChain = null;
            lastFrame = _lastFrame;
            _lastFrame = null;
        }

        _panel.SizeChanged -= OnPanelSizeChanged;
        _panel.CompositionScaleChanged -= OnCompositionScaleChanged;
        if (_dedicatedDevice is null)
        {
            SharedGraphicsDevice.Instance.DeviceRecreated -= OnDeviceRecreated;
        }

        lastFrame?.Dispose();
        swapChain?.Dispose();
    }

    private void CacheLastFrameLocked(CanvasBitmap bitmap, SizeInt32 contentSize)
    {
        var activeDevice = _dedicatedDevice ?? SharedGraphicsDevice.Instance.Device;
        if (_lastFrame is null || _lastFrameSize.Width != contentSize.Width || _lastFrameSize.Height != contentSize.Height)
        {
            _lastFrame?.Dispose();
            _lastFrame = new CanvasRenderTarget(activeDevice, contentSize.Width, contentSize.Height, DefaultDpi);
            _lastFrameSize = contentSize;
        }

        using var ds = _lastFrame.CreateDrawingSession();
        ds.Clear(Colors.Transparent);
        ds.DrawImage(bitmap);
    }

    private void DrawAndPresentLocked(ICanvasImage image, SizeInt32 contentSize)
    {
        if (_swapChain is null || _panelWidth <= 0 || _panelHeight <= 0)
        {
            return;
        }

        var crop = _cropRect;
        double srcX = crop.X * contentSize.Width;
        double srcY = crop.Y * contentSize.Height;
        double srcW = Math.Max(1.0, crop.Width * contentSize.Width);
        double srcH = Math.Max(1.0, crop.Height * contentSize.Height);

        var srcRect = new Rect(srcX, srcY, srcW, srcH);
        var dstRect = new Rect(0, 0, _panelWidth, _panelHeight);
        float opacity = Volatile.Read(ref _contentOpacity);

        using (var ds = _swapChain.CreateDrawingSession(Colors.Transparent))
        {
            ds.DrawImage(image, dstRect, srcRect, opacity, CanvasImageInterpolation.HighQualityCubic);
        }

        _swapChain.Present(0);
        if (Interlocked.CompareExchange(ref _loggedFirstRender, 1, 0) == 0)
        {
            WinFloat.Core.Services.AppLog.Info($"Renderer first frame presented dst={_panelWidth}x{_panelHeight}, src={srcRect.X:F0},{srcRect.Y:F0},{srcRect.Width:F0}x{srcRect.Height:F0}");
        }
    }

    private void OnPanelSizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
    {
        UpdateSize((float)e.NewSize.Width, (float)e.NewSize.Height, _dpi);
    }

    private void OnCompositionScaleChanged(Microsoft.UI.Xaml.Controls.SwapChainPanel sender, object args)
    {
        float scale = Math.Max(sender.CompositionScaleX, sender.CompositionScaleY);
        UpdateSize(_panelWidth, _panelHeight, scale * DefaultDpi);
    }

    private void OnDeviceRecreated(CanvasDevice newDevice)
    {
        lock (_sync)
        {
            if (_isDisposed || _panelWidth <= 0 || _panelHeight <= 0)
            {
                return;
            }

            CreateSwapChainLocked(newDevice);
        }
    }

    private void UpdateMetricsFromPanel()
    {
        _panelWidth = (float)Math.Max(0, _panel.ActualWidth);
        _panelHeight = (float)Math.Max(0, _panel.ActualHeight);
        float scale = Math.Max(_panel.CompositionScaleX, _panel.CompositionScaleY);
        _dpi = scale > 0 ? scale * DefaultDpi : DefaultDpi;
    }

    private void EnsureSwapChain()
    {
        lock (_sync)
        {
            if (_isDisposed || _panelWidth <= 0 || _panelHeight <= 0 || _swapChain is not null)
            {
                return;
            }

            CreateSwapChainLocked();
        }
    }

    private void CreateSwapChainLocked(CanvasDevice? device = null)
    {
        if (_panelWidth <= 0 || _panelHeight <= 0)
        {
            return;
        }

        var oldSwapChain = _swapChain;
        _swapChain = null;
        oldSwapChain?.Dispose();

        var activeDevice = device ?? _dedicatedDevice ?? SharedGraphicsDevice.Instance.Device;
        _swapChain = new CanvasSwapChain(activeDevice, _panelWidth, _panelHeight, _dpi);
        _panel.SwapChain = _swapChain;
        WinFloat.Core.Services.AppLog.Info($"Renderer created SwapChain {_panelWidth}x{_panelHeight} @ {_dpi} DPI");
    }
}
