using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public interface ISettingsService
{
    AppSettings CurrentSettings { get; }
    Task<AppSettings> LoadSettingsAsync(string? customPath = null);
    Task SaveSettingsAsync(AppSettings settings, string? customPath = null);
    AppSettings ResetToDefaults(AppSettings? current = null);
    bool AddCustomPreset(string name, string prompt);
    bool DeleteCustomPreset(string name);
}
