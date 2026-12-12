using WinFloat.Core.Abstractions;
using WinFloat.Core.Models;

namespace WinFloat.Core.Services;

/// <summary>
/// Coordinates multiple active floating view sessions, computes stagger positions,
/// manages Boss-Key visibility toggling, and owns loaded application settings.
/// </summary>
public sealed class FloatingSessionManager
{
    private const int StaggerOffsetPx = 28;

    private readonly ISettingsStore _settingsStore;
    private readonly List<FloatingSession> _sessions = [];

    public FloatingSessionManager(ISettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        Settings = _settingsStore.Load();
    }

    public AppSettings Settings { get; private set; }
    public IReadOnlyList<FloatingSession> Sessions => _sessions;
    public bool AllHidden { get; set; }

    public FloatingSession CreateSession(SelectionResult selection, string? appKey = null)
    {
        var defaults = Settings.Defaults;
        var options = new FloatingViewOptions
        {
            TargetFps = defaults.TargetFps,
            ContentOpacity = defaults.ContentOpacity,
            IsAlwaysOnTop = defaults.IsAlwaysOnTop,
            ShowOnAllDesktops = defaults.ShowOnAllDesktops,
            KeepSourceAlive = ResolveKeepSourceAlive(appKey),
            CornerRadius = defaults.CornerRadius,
            IsPaused = false
        };

        var session = new FloatingSession(selection, options);
        _sessions.Add(session);
        return session;
    }

    public bool ResolveKeepSourceAlive(string? appKey)
    {
        if (!string.IsNullOrWhiteSpace(appKey) &&
            Settings.PerAppKeepAlive.TryGetValue(appKey, out bool remembered))
        {
            return remembered;
        }

        return Settings.Defaults.KeepSourceAlive;
    }

    public void SetAppKeepAlivePreference(string? appKey, bool keepAlive)
    {
        if (string.IsNullOrWhiteSpace(appKey))
        {
            return;
        }

        Settings.PerAppKeepAlive[appKey] = keepAlive;
        _settingsStore.Save(Settings);
        AppLog.Info($"PerAppKeepAlive saved: {appKey}={keepAlive}");
    }

    public void RemoveSession(Guid sessionId)
    {
        _sessions.RemoveAll(s => s.Id == sessionId);
        if (_sessions.Count == 0)
        {
            AllHidden = false;
        }
    }

    public void ClearSessions()
    {
        _sessions.Clear();
        AllHidden = false;
    }

    /// <summary>
    /// Computes the next staggered window top-left coordinate offset by (+28, +28) from the last position,
    /// wrapping back to the work area safe origin if it would overflow.
    /// </summary>
    public static (int X, int Y) ComputeNextPosition(
        (int X, int Y)? lastPosition,
        int windowWidth,
        int windowHeight,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        int safeLeft = workLeft + 24;
        int safeTop = workTop + 24;

        if (!lastPosition.HasValue)
        {
            return (safeLeft, safeTop);
        }

        int nextX = lastPosition.Value.X + StaggerOffsetPx;
        int nextY = lastPosition.Value.Y + StaggerOffsetPx;

        if (nextX + windowWidth > workRight - 16 || nextY + windowHeight > workBottom - 16)
        {
            return (safeLeft, safeTop);
        }

        return (nextX, nextY);
    }

    public void SaveSettings(AppSettings updated)
    {
        Settings = updated;
        _settingsStore.Save(updated);
    }
}
