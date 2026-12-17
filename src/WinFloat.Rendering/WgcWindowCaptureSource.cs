using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using WinFloat.Core.Abstractions;
using WinFloat.Core.Models;
using WinFloat.Interop;
using WinRT;

namespace WinFloat.Rendering;

/// <summary>
/// Captures a target window (or a normalized region within it) using Windows.Graphics.Capture
/// and emits zero-copy <see cref="CanvasBitmap"/> frames on a background thread.
/// </summary>
public sealed class WgcWindowCaptureSource : ICaptureSource
{
    private const int DefaultBufferCount = 2;

    private readonly object _sync = new();
    private readonly long _stopwatchFrequency = Stopwatch.Frequency;
    private readonly CanvasDevice? _dedicatedDevice;

    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private Timer? _statePollTimer;

    private SizeInt32 _lastSize;
    private long _lastFrameTimestamp;
    private long _totalFramesArrived;
    private long _lastFrameArrivalTicks;
    private int _targetFps;
    private bool _isPaused;
    private NormalizedRect _cropRect;
    private SourceState _state = SourceState.Active;
    private int _loggedFirstFrame;
    private bool _isStarted;
    private bool _isDisposed;

    public WgcWindowCaptureSource(nint targetHwnd, string? sourceTitle = null, NormalizedRect? cropRect = null, int targetFps = 15, CanvasDevice? device = null)
    {
        TargetHwnd = targetHwnd;
        SourceTitle = string.IsNullOrWhiteSpace(sourceTitle)
            ? NativeMethods.GetWindowTitle(targetHwnd)
            : sourceTitle;
        _cropRect = (cropRect ?? NormalizedRect.Full).Clamp();
        _targetFps = NormalizeTargetFps(targetFps);
        _dedicatedDevice = device;
    }

    public nint TargetHwnd { get; }

    public string SourceTitle { get; }

    public int TargetFps
    {
        get => Volatile.Read(ref _targetFps);
        set => Volatile.Write(ref _targetFps, NormalizeTargetFps(value));
    }

    /// <summary>Normalizes FPS: 0 means 1:1 frame sync with the source window; positive values clamp to 1..240.</summary>
    public static int NormalizeTargetFps(int fps) => fps <= 0 ? 0 : Math.Clamp(fps, 1, 240);

    public bool IsPaused
    {
        get => Volatile.Read(ref _isPaused);
        set => Volatile.Write(ref _isPaused, value);
    }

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

    public SourceState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public long TotalFramesArrived => Interlocked.Read(ref _totalFramesArrived);
    public long LastFrameArrivalTicks => Interlocked.Read(ref _lastFrameArrivalTicks);

    public event Action<CanvasBitmap, SizeInt32>? FrameReady;
    public event Action<SourceState>? StateChanged;

    public void Start()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_isStarted)
            {
                return;
            }

            if (!NativeMethods.IsWindow(TargetHwnd))
            {
                UpdateStateLocked(SourceState.Closed);
                return;
            }

            try
            {
                _item = CreateCaptureItemForWindow(TargetHwnd);
            }
            catch (UnauthorizedAccessException)
            {
                UpdateStateLocked(SourceState.AccessDenied);
                return;
            }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x80070005)) // E_ACCESSDENIED
            {
                UpdateStateLocked(SourceState.AccessDenied);
                return;
            }

            if (_item is null || _item.Size.Width <= 0 || _item.Size.Height <= 0)
            {
                UpdateStateLocked(SourceState.Closed);
                return;
            }

            _item.Closed += OnItemClosed;
            _lastSize = _item.Size;
            _lastFrameTimestamp = 0;

            var device = _dedicatedDevice ?? SharedGraphicsDevice.Instance.Device;
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                DefaultBufferCount,
                _lastSize);
            _framePool.FrameArrived += OnFrameArrived;

            _session = _framePool.CreateCaptureSession(_item);

            // Windows 11+: hide the yellow capture border via IGraphicsCaptureSession3 (available since 10.0.20348).
            bool borderPropPresent = ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired");
            WinFloat.Core.Services.AppLog.Info($"WGC IsBorderRequired property present={borderPropPresent}");
            if (borderPropPresent)
            {
                TryDisableCaptureBorder(_session);
            }

            // Hide source cursor so it does not distract observation.
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
            {
                _session.IsCursorCaptureEnabled = false;
            }

            if (_dedicatedDevice is null)
            {
                SharedGraphicsDevice.Instance.DeviceRecreated += OnDeviceRecreated;
            }

            _isStarted = true;
            UpdateStateLocked(NativeMethods.IsIconic(TargetHwnd) ? SourceState.Minimized : SourceState.Active);

            _session.StartCapture();
            WinFloat.Core.Services.AppLog.Info($"WGC StartCapture succeeded hwnd=0x{TargetHwnd:X}, itemSize={_lastSize.Width}x{_lastSize.Height}");

            // Lightweight poll for minimize/restore/close transitions.
            _statePollTimer = new Timer(PollSourceWindowState, null, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(250));
        }
    }

    public void Stop()
    {
        Timer? timer;
        GraphicsCaptureSession? session;
        Direct3D11CaptureFramePool? framePool;
        GraphicsCaptureItem? item;

        lock (_sync)
        {
            if (!_isStarted)
            {
                return;
            }

            _isStarted = false;
            timer = _statePollTimer;
            _statePollTimer = null;

            session = _session;
            _session = null;

            framePool = _framePool;
            _framePool = null;

            item = _item;
            _item = null;
        }

        if (_dedicatedDevice is null)
        {
            SharedGraphicsDevice.Instance.DeviceRecreated -= OnDeviceRecreated;
        }
        timer?.Dispose();

        if (framePool is not null)
        {
            framePool.FrameArrived -= OnFrameArrived;
        }

        if (item is not null)
        {
            item.Closed -= OnItemClosed;
        }

        try
        {
            session?.Dispose();
        }
        catch
        {
            // Ignore teardown races when the source window closes simultaneously.
        }

        try
        {
            framePool?.Dispose();
        }
        catch
        {
            // Ignore teardown races when the source window closes simultaneously.
        }
    }

    public void Restart()
    {
        Stop();
        Start();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
        }

        Stop();
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        // Rule 2: Always retrieve and dispose the frame unconditionally so the WGC 2-frame pool never stalls.
        using var frame = sender.TryGetNextFrame();
        if (frame is null)
        {
            return;
        }

        SizeInt32 contentSize = frame.ContentSize;
        if (contentSize.Width <= 0 || contentSize.Height <= 0)
        {
            return;
        }

        Interlocked.Increment(ref _totalFramesArrived);
        Interlocked.Exchange(ref _lastFrameArrivalTicks, Stopwatch.GetTimestamp());

        CanvasDevice device;
        bool shouldRecreatePool = false;

        lock (_sync)
        {
            if (!_isStarted || _isDisposed || !ReferenceEquals(sender, _framePool))
            {
                return;
            }

            if (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height)
            {
                _lastSize = contentSize;
                shouldRecreatePool = true;
            }

            device = _dedicatedDevice ?? SharedGraphicsDevice.Instance.Device;
        }

        if (shouldRecreatePool)
        {
            try
            {
                sender.Recreate(
                    device,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    DefaultBufferCount,
                    contentSize);
            }
            catch
            {
                return;
            }
        }

        // Skip rendering while paused, minimized, or closed (after releasing the frame above).
        if (IsPaused)
        {
            return;
        }

        SourceState currentState = State;
        if (currentState != SourceState.Active)
        {
            return;
        }

        // Timestamp-based FPS throttling (0 = true 1:1 frame sync with source window updates).
        int fps = TargetFps;
        if (fps > 0)
        {
            long now = Stopwatch.GetTimestamp();
            long minIntervalTicks = _stopwatchFrequency / fps;
            long last = Interlocked.Read(ref _lastFrameTimestamp);
            if (last != 0 && (now - last) < minIntervalTicks)
            {
                return;
            }

            Interlocked.Exchange(ref _lastFrameTimestamp, now);
        }

        try
        {
            using var bitmap = CanvasBitmap.CreateFromDirect3D11Surface(device, frame.Surface);
            if (Interlocked.CompareExchange(ref _loggedFirstFrame, 1, 0) == 0)
            {
                WinFloat.Core.Services.AppLog.Info($"WGC first frame arrived hwnd=0x{TargetHwnd:X}, contentSize={contentSize.Width}x{contentSize.Height}");
            }
            FrameReady?.Invoke(bitmap, contentSize);
        }
        catch (Exception ex)
        {
            WinFloat.Core.Services.AppLog.Error("WGC CreateFromDirect3D11Surface failed", ex);
        }
    }

    private void OnDeviceRecreated(CanvasDevice newDevice)
    {
        Direct3D11CaptureFramePool? framePool;
        SizeInt32 size;

        lock (_sync)
        {
            if (!_isStarted || _isDisposed || _framePool is null)
            {
                return;
            }

            framePool = _framePool;
            size = _lastSize;
        }

        if (size.Width > 0 && size.Height > 0)
        {
            try
            {
                framePool.Recreate(
                    newDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    DefaultBufferCount,
                    size);
            }
            catch
            {
                // Ignore if pool was torn down concurrently.
            }
        }
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            UpdateStateLocked(SourceState.Closed);
        }
    }

    private void PollSourceWindowState(object? state)
    {
        SourceState? newState = null;

        lock (_sync)
        {
            if (!_isStarted || _isDisposed)
            {
                return;
            }

            SourceState observed;
            if (!NativeMethods.IsWindow(TargetHwnd))
            {
                observed = SourceState.Closed;
            }
            else if (NativeMethods.IsIconic(TargetHwnd))
            {
                observed = SourceState.Minimized;
            }
            else
            {
                observed = SourceState.Active;
            }

            if (observed != _state && _state != SourceState.AccessDenied)
            {
                _state = observed;
                newState = observed;
            }
        }

        if (newState.HasValue)
        {
            StateChanged?.Invoke(newState.Value);
        }
    }

    private void UpdateStateLocked(SourceState newState)
    {
        if (_state == newState)
        {
            return;
        }

        _state = newState;
        StateChanged?.Invoke(newState);
    }

    private static unsafe GraphicsCaptureItem? CreateCaptureItemForWindow(nint hwnd)
    {
        const string runtimeClass = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var interopIid = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        var itemIid = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");

        // Create HSTRING for Windows.Graphics.Capture.GraphicsCaptureItem
        fixed (char* classPtr = runtimeClass)
        {
            int hr = WindowsCreateString(classPtr, (uint)runtimeClass.Length, out nint hString);
            if (hr != 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            nint factoryPtr = 0;
            nint itemPtr = 0;
            try
            {
                hr = RoGetActivationFactory(hString, ref interopIid, out factoryPtr);
                if (hr != 0 || factoryPtr == 0)
                {
                    Marshal.ThrowExceptionForHR(hr != 0 ? hr : unchecked((int)0x80004002));
                }

                // IGraphicsCaptureItemInterop::CreateForWindow is vtable slot 3 (after IUnknown QI/AddRef/Release).
                var vtable = *(nint**)factoryPtr;
                var createForWindow = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)vtable[3];
                hr = createForWindow(factoryPtr, hwnd, &itemIid, &itemPtr);
                if (hr != 0 || itemPtr == 0)
                {
                    Marshal.ThrowExceptionForHR(hr != 0 ? hr : unchecked((int)0x80070005));
                }

                return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
            }
            finally
            {
                if (itemPtr != 0)
                {
                    Marshal.Release(itemPtr);
                }

                if (factoryPtr != 0)
                {
                    Marshal.Release(factoryPtr);
                }

                WindowsDeleteString(hString);
            }
        }
    }

    [DllImport("combase.dll")]
    private static extern unsafe int WindowsCreateString(char* sourceString, uint length, out nint hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    private static unsafe void TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        try
        {
            // IGraphicsCaptureSession3::put_IsBorderRequired is vtable slot 7 (after IInspectable 0..5 + get_IsBorderRequired 6).
            var iid3 = new Guid("F2CDD966-22AE-5EA1-9596-3A289344C3BE");
            nint raw = MarshalInspectable<GraphicsCaptureSession>.FromManaged(session);
            try
            {
                if (Marshal.QueryInterface(raw, in iid3, out nint session3Ptr) == 0 && session3Ptr != 0)
                {
                    try
                    {
                        var vtable = *(nint**)session3Ptr;
                        var putIsBorderRequired = (delegate* unmanaged[Stdcall]<nint, byte, int>)vtable[7];
                        int hr = putIsBorderRequired(session3Ptr, 0);
                        WinFloat.Core.Services.AppLog.Info($"IGraphicsCaptureSession3::put_IsBorderRequired(false) hr=0x{hr:X8}");
                    }
                    finally
                    {
                        Marshal.Release(session3Ptr);
                    }
                }
            }
            finally
            {
                Marshal.Release(raw);
            }
        }
        catch (Exception ex)
        {
            WinFloat.Core.Services.AppLog.Error("TryDisableCaptureBorder failed", ex);
        }
    }
}
