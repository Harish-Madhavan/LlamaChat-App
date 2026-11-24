namespace LlamaChatApp.Services;

public interface IThemeService
{
    string CurrentTheme { get; }
    void ApplyTheme(string themeName);
    void SwitchToLightTheme();
    void SwitchToDarkTheme();
}
