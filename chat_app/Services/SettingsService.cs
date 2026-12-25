using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class SettingsService : ISettingsService
{
    private readonly ILogger<SettingsService> _logger;
    private readonly IAppPaths _appPaths;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private AppSettings _currentSettings = new AppSettings();

    public AppSettings CurrentSettings => _currentSettings;

    public SettingsService(ILogger<SettingsService> logger, IAppPaths? appPaths = null)
    {
        _logger = logger;
        _appPaths = appPaths ?? new AppPaths();
    }

    public async Task<AppSettings> LoadSettingsAsync(string? customPath = null)
    {
        string path = customPath ?? _appPaths.SettingsFilePath;
        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(path))
            {
                var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null)
                {
                    loaded.ValidateAndNormalize();
                    _currentSettings = loaded;
                    return _currentSettings;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings from {Path}", path);
            AtomicFileHelper.BackupCorruptFile(path, _logger);
        }
        finally
        {
            _ioGate.Release();
        }

        _currentSettings = new AppSettings();
        return _currentSettings;
    }

    public async Task SaveSettingsAsync(AppSettings settings, string? customPath = null)
    {
        string path = customPath ?? _appPaths.SettingsFilePath;
        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            settings.ValidateAndNormalize();
            _currentSettings = settings;

            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            await AtomicFileHelper.WriteAllTextAtomicAsync(path, json).ConfigureAwait(false);
            _logger.LogInformation("Settings saved successfully to {Path}", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings to {Path}", path);
            throw;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public AppSettings ResetToDefaults(AppSettings? current = null)
    {
        var existing = current ?? _currentSettings;
        var reset = new AppSettings
        {
            LastModelPath = existing.LastModelPath,
            // A reset targets sampling/generation parameters; the user's chosen
            // theme is a preference, not a tunable, so it survives the reset.
            Theme = existing.Theme,
            // Deep copy: never share the dictionary reference with the old instance.
            CustomSystemPrompts = new System.Collections.Generic.Dictionary<string, string>(
                existing.CustomSystemPrompts ?? new System.Collections.Generic.Dictionary<string, string>())
        };
        reset.ValidateAndNormalize();
        _currentSettings = reset;
        return reset;
    }

    public bool AddCustomPreset(string name, string prompt)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(prompt)) return false;
        if (AppConstants.SystemPromptPresets.ContainsKey(name)) return false;

        _currentSettings.CustomSystemPrompts[name] = prompt;
        return true;
    }

    public bool DeleteCustomPreset(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (AppConstants.SystemPromptPresets.ContainsKey(name)) return false;

        return _currentSettings.CustomSystemPrompts.Remove(name);
    }
}
