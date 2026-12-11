using WinFloat.Core.Models;

namespace WinFloat.Core.Abstractions;

/// <summary>Loads and persists application settings.</summary>
public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
