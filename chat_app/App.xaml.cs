using LlamaChatApp.Services;
using LlamaChatApp.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Windows;

namespace LlamaChatApp;

public partial class App : Application
{
    private readonly ServiceProvider _serviceProvider;

    public App()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        // Last-resort hook: an unhandled UI-thread exception (e.g. from a sync
        // RelayCommand or binding) shows a dialog instead of silently killing
        // the process and abandoning in-memory chat state.
        DispatcherUnhandledException += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"Unhandled UI exception: {e.Exception}");
            e.Handled = true;
            try
            {
                MessageBox.Show(
                    $"An unexpected error occurred:\n\n{e.Exception.Message}",
                    "Unexpected Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { }
        };
    }

    private void ConfigureServices(IServiceCollection services)
    {
        // Services
        services.AddSingleton<IAppPaths>(_ => new AppPaths());
        services.AddSingleton<ILLamaService, LlamaService>();
        services.AddSingleton<IPdfService, PdfService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IRagService, RagService>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IConversationStorageService, ConversationStorageService>();
        services.AddSingleton<IAnalyticsService, AnalyticsService>();
        services.AddSingleton<ISpeechService, SpeechService>();
        services.AddSingleton<IThemeService, ThemeService>();
        
        // ViewModels
        services.AddSingleton<MainViewModel>();

        // Windows
        services.AddSingleton<MainWindow>();

        // Logging
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.AddDebug();
        });
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider.Dispose();
        base.OnExit(e);
    }
}
