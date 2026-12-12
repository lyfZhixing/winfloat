using System.Text.Json;
using WinFloat.Core.Abstractions;
using WinFloat.Core.Models;

namespace WinFloat.Core.Services;

/// <summary>Persists <see cref="AppSettings"/> to %LocalAppData%\WinFloat\settings.json.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;

    public JsonSettingsStore(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            _settingsPath = customPath;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _settingsPath = Path.Combine(localAppData, "WinFloat", "settings.json");
        }
    }

    public string SettingsPath => _settingsPath;

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                var defaults = new AppSettings();
                Save(defaults);
                return defaults;
            }

            var json = File.ReadAllText(_settingsPath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
            {
                var defaults = new AppSettings();
                Save(defaults);
                return defaults;
            }

            loaded.Defaults ??= new FloatingViewOptions();
            loaded.Hotkeys ??= new HotkeySettings();
            loaded.PerAppKeepAlive = new Dictionary<string, bool>(
                loaded.PerAppKeepAlive ?? [],
                StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch
        {
            var defaults = new AppSettings();
            TrySave(defaults);
            return defaults;
        }
    }

    public void Save(AppSettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(_settingsPath, json);
    }

    private void TrySave(AppSettings settings)
    {
        try
        {
            Save(settings);
        }
        catch
        {
            // Ignore write errors during fallback recovery.
        }
    }
}
