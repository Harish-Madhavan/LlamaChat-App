using Microsoft.Extensions.Logging;
using System;
using System.Linq;
using System.Windows;

namespace LlamaChatApp.Services;

public class ThemeService : IThemeService
{
    private readonly ILogger<ThemeService> _logger;
    private string _currentTheme = "Dark";

    public string CurrentTheme => _currentTheme;

    public ThemeService(ILogger<ThemeService> logger)
    {
        _logger = logger;
    }

    public void ApplyTheme(string themeName)
    {
        string normalized = themeName?.Trim() ?? string.Empty;
        bool isLight = normalized.Equals("Light", StringComparison.OrdinalIgnoreCase);
        bool isDark = normalized.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        if (!isLight && !isDark)
        {
            _logger.LogWarning("Ignoring unknown theme '{Theme}' (expected 'Light' or 'Dark'); keeping '{Current}'", themeName, _currentTheme);
            return;
        }

        string targetTheme = isLight ? "Light" : "Dark";
        string themePath = isLight ? "Themes/LightTheme.xaml" : "Themes/DarkTheme.xaml";

        try
        {
            if (Application.Current == null) return;

            var appResources = Application.Current.Resources;
            var mergedDicts = appResources.MergedDictionaries;
            var existingTheme = mergedDicts.FirstOrDefault(d => d.Source != null && d.Source.ToString().Contains("Themes/", StringComparison.OrdinalIgnoreCase));

            var uriString = $"pack://application:,,,/{themePath}";
            var newTheme = new ResourceDictionary { Source = new Uri(uriString, UriKind.Absolute) };

            void SwapDicts()
            {
                if (existingTheme != null) mergedDicts.Remove(existingTheme);
                mergedDicts.Add(newTheme);
                _currentTheme = targetTheme;
            }

            if (Application.Current.Dispatcher.CheckAccess())
            {
                SwapDicts();
            }
            else
            {
                Application.Current.Dispatcher.Invoke(SwapDicts);
            }

            _logger.LogInformation("Theme switched to {Theme}", _currentTheme);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to apply theme {Theme}", themeName);
        }
    }

    public void SwitchToLightTheme() => ApplyTheme("Light");
    public void SwitchToDarkTheme() => ApplyTheme("Dark");
}
