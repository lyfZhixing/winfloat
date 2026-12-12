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

    public void SaveSettingsWindowPosition(int x, int y)
    {
        if (Settings.SettingsWindowX == x && Settings.SettingsWindowY == y)
        {
            return;
        }

        Settings.SettingsWindowX = x;
        Settings.SettingsWindowY = y;
        _settingsStore.Save(Settings);
    }

    /// <summary>
    /// Finds a non-overlapping tiled position (left-to-right, top-to-bottom) inside the work area
    /// so multiple floating windows never stack on top of each other.
    /// </summary>
    public static (int X, int Y) ComputeNextTilePosition(
        IReadOnlyList<(int Left, int Top, int Right, int Bottom)> occupiedRects,
        int windowWidth,
        int windowHeight,
        int workLeft,
        int workTop,
        int workRight,
        int workBottom)
    {
        const int margin = 20;
        const int gap = 16;

        int minX = workLeft + margin;
        int minY = workTop + margin;
        int maxX = Math.Max(minX, workRight - margin - windowWidth);
        int maxY = Math.Max(minY, workBottom - margin - windowHeight);

        if (occupiedRects.Count == 0)
        {
            return (minX, minY);
        }

        var candidateYs = new SortedSet<int> { minY };
        var candidateXs = new SortedSet<int> { minX };

        foreach (var r in occupiedRects)
        {
            if (r.Bottom + gap <= maxY)
            {
                candidateYs.Add(Math.Max(minY, r.Bottom + gap));
            }

            if (r.Right + gap <= maxX)
            {
                candidateXs.Add(Math.Max(minX, r.Right + gap));
            }
        }

        foreach (int y in candidateYs)
        {
            if (y > maxY) continue;
            foreach (int x in candidateXs)
            {
                if (x > maxX) continue;
                int right = x + windowWidth;
                int bottom = y + windowHeight;

                bool overlaps = false;
                foreach (var occ in occupiedRects)
                {
                    if (x < occ.Right && right > occ.Left && y < occ.Bottom && bottom > occ.Top)
                    {
                        overlaps = true;
                        break;
                    }
                }

                if (!overlaps)
                {
                    return (x, y);
                }
            }
        }

        // Fallback if the entire screen is packed: cascade neatly from origin.
        int fallbackIdx = occupiedRects.Count;
        int fx = minX + (fallbackIdx * StaggerOffsetPx) % Math.Max(1, maxX - minX + 1);
        int fy = minY + (fallbackIdx * StaggerOffsetPx) % Math.Max(1, maxY - minY + 1);
        return (Math.Clamp(fx, minX, maxX), Math.Clamp(fy, minY, maxY));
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
