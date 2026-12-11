using Microsoft.Graphics.Canvas;

namespace WinFloat.Rendering;

/// <summary>
/// Manages a process-wide shared Win2D <see cref="CanvasDevice"/> singleton so WGC capture
/// sources and swap-chain renderers share a single Direct3D 11 device with zero-copy textures.
/// </summary>
public sealed class SharedGraphicsDevice
{
    private static readonly Lazy<SharedGraphicsDevice> LazyInstance = new(() => new SharedGraphicsDevice());

    private readonly object _sync = new();
    private CanvasDevice? _device;

    public static SharedGraphicsDevice Instance => LazyInstance.Value;

    /// <summary>Raised after the underlying device is lost and recreated.</summary>
    public event Action<CanvasDevice>? DeviceRecreated;

    private SharedGraphicsDevice()
    {
        CreateOrRecreateDevice();
    }

    /// <summary>Gets the active shared <see cref="CanvasDevice"/>.</summary>
    public CanvasDevice Device
    {
        get
        {
            lock (_sync)
            {
                if (_device is null)
                {
                    CreateOrRecreateDevice();
                }

                return _device!;
            }
        }
    }

    private void CreateOrRecreateDevice()
    {
        if (_device is not null)
        {
            _device.DeviceLost -= OnDeviceLost;
            _device.Dispose();
            _device = null;
        }

        _device = CanvasDevice.GetSharedDevice(forceSoftwareRenderer: false);
        _device.DeviceLost += OnDeviceLost;
    }

    private void OnDeviceLost(CanvasDevice sender, object args)
    {
        CanvasDevice recreated;
        lock (_sync)
        {
            if (!ReferenceEquals(sender, _device))
            {
                return;
            }

            CreateOrRecreateDevice();
            recreated = _device!;
        }

        DeviceRecreated?.Invoke(recreated);
    }
}
