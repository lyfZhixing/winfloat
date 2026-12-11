using System.Collections.Concurrent;

namespace WinFloat.Interop;

/// <summary>
/// Registers and dispatches system-wide hotkeys using a hidden Win32 message-only window
/// running on a dedicated background message-loop thread.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const string WindowClassName = "WinFloat.HotkeyMessageWindow";
    private const int WM_APP_REGISTER = 0x8001;

    private readonly ConcurrentDictionary<int, Action> _callbacks = new();
    private readonly ConcurrentQueue<(int Id, uint Modifiers, uint VirtualKey, string Hotkey)> _pendingQueue = new();
    private readonly ManualResetEventSlim _windowReady = new(false);
    private readonly object _sync = new();

    private NativeMethods.WndProcDelegate? _wndProcDelegate;
    private Thread? _thread;
    private nint _hwnd;
    private int _nextId = 1;
    private bool _isDisposed;

    public GlobalHotkeyService()
    {
        StartMessageThread();
    }

    /// <summary>Registers a hotkey string such as "Ctrl+Shift+F". Returns true if registration succeeded.</summary>
    public bool Register(string hotkey, Action callback)
    {
        if (!TryParseHotkey(hotkey, out uint modifiers, out uint virtualKey))
        {
            return false;
        }

        lock (_sync)
        {
            if (_isDisposed)
            {
                return false;
            }

            int id = _nextId++;
            _callbacks[id] = callback;
            _pendingQueue.Enqueue((id, modifiers | NativeMethods.MOD_NOREPEAT, virtualKey, hotkey));

            if (_hwnd != 0)
            {
                NativeMethods.PostMessageW(_hwnd, WM_APP_REGISTER, 0, 0);
            }

            return true;
        }
    }

    /// <summary>Parses a human-readable hotkey combination into Win32 modifier and virtual-key codes.</summary>
    public static bool TryParseHotkey(string hotkey, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(hotkey))
        {
            return false;
        }

        var parts = hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in parts)
        {
            string part = raw.ToUpperInvariant();
            switch (part)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= NativeMethods.MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= NativeMethods.MOD_SHIFT;
                    break;
                case "ALT":
                    modifiers |= NativeMethods.MOD_ALT;
                    break;
                case "WIN":
                case "META":
                    modifiers |= NativeMethods.MOD_WIN;
                    break;
                default:
                    if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        virtualKey = part[0];
                    }
                    else if (part.StartsWith('F') && int.TryParse(part[1..], out int fNum) && fNum is >= 1 and <= 24)
                    {
                        virtualKey = (uint)(0x6F + fNum); // VK_F1 = 0x70
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        return virtualKey != 0;
    }

    public void Dispose()
    {
        nint hwnd;
        Thread? thread;

        lock (_sync)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            hwnd = _hwnd;
            thread = _thread;
        }

        if (hwnd != 0)
        {
            NativeMethods.PostMessageW(hwnd, NativeMethods.WM_CLOSE, 0, 0);
        }

        thread?.Join(TimeSpan.FromSeconds(1));
        _windowReady.Dispose();
        _callbacks.Clear();
    }

    private void StartMessageThread()
    {
        _thread = new Thread(MessageLoop)
        {
            Name = "WinFloat.GlobalHotkeyLoop",
            IsBackground = true
        };
        _thread.Start();
        _windowReady.Wait(TimeSpan.FromSeconds(2));
    }

    private void MessageLoop()
    {
        nint hInstance = NativeMethods.GetModuleHandle(null);
        _wndProcDelegate = WndProc;

        var wndClass = new NativeMethods.WNDCLASSEX
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.WNDCLASSEX>(),
            lpfnWndProc = System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = WindowClassName
        };

        NativeMethods.RegisterClassExW(ref wndClass);

        nint hwnd = NativeMethods.CreateWindowExW(
            0,
            WindowClassName,
            "WinFloatHotkeyHost",
            0,
            0,
            0,
            0,
            0,
            NativeMethods.HWND_MESSAGE,
            0,
            hInstance,
            0);

        lock (_sync)
        {
            _hwnd = hwnd;
        }

        DrainPendingRegistrations(hwnd);
        _windowReady.Set();

        if (hwnd == 0)
        {
            return;
        }

        while (NativeMethods.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessageW(ref msg);
        }

        NativeMethods.UnregisterClassW(WindowClassName, hInstance);
    }

    private nint WndProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == WM_APP_REGISTER)
        {
            DrainPendingRegistrations(hWnd);
            return 0;
        }

        if (msg == NativeMethods.WM_CLOSE)
        {
            NativeMethods.DestroyWindow(hWnd);
            return 0;
        }

        if (msg == NativeMethods.WM_DESTROY)
        {
            foreach (var id in _callbacks.Keys)
            {
                NativeMethods.UnregisterHotKey(hWnd, id);
            }

            NativeMethods.PostQuitMessage(0);
            return 0;
        }

        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = (int)wParam;
            if (_callbacks.TryGetValue(id, out var callback))
            {
                callback.Invoke();
            }

            return 0;
        }

        return NativeMethods.DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void DrainPendingRegistrations(nint hwnd)
    {
        if (hwnd == 0)
        {
            return;
        }

        while (_pendingQueue.TryDequeue(out var item))
        {
            bool ok = NativeMethods.RegisterHotKey(hwnd, item.Id, item.Modifiers, item.VirtualKey);
            int err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            WinFloat.Core.Services.AppLog.Info($"RegisterHotKey('{item.Hotkey}') on loop thread -> {ok} (err={err})");
        }
    }
}
