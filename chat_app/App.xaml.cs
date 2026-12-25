using LlamaChatApp.Services;
using LlamaChatApp.Services.Agent;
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

        // Last-resort hook: an unhandled UI-thread exception shows a dialog instead
        // of killing the process, while guarding against re-entrant / repeated dialog loops.
        bool isShowingErrorDialog = false;
        string? lastErrorMessage = null;
        DateTime lastErrorUtc = DateTime.MinValue;
        DispatcherUnhandledException += (_, e) =>
        {
            System.Diagnostics.Debug.WriteLine($"Unhandled UI exception: {e.Exception}");
            e.Handled = true;

            var now = DateTime.UtcNow;
            bool isDuplicateBurst =
                string.Equals(lastErrorMessage, e.Exception.Message, StringComparison.Ordinal) &&
                (now - lastErrorUtc).TotalSeconds < 5;
            if (isShowingErrorDialog || isDuplicateBurst)
            {
                return;
            }

            isShowingErrorDialog = true;
            lastErrorMessage = e.Exception.Message;
            lastErrorUtc = now;
            try
            {
                MessageBox.Show(
                    $"An unexpected error occurred:\n\n{e.Exception.Message}",
                    "Unexpected Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch { }
            finally
            {
                isShowingErrorDialog = false;
            }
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
        services.AddSingleton<IAgentToolExecutor, AgentToolExecutor>();
        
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
