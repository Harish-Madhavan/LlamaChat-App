using System;
using System.IO;

namespace LlamaChatApp.Services;

public sealed class AppPaths : IAppPaths
{
    public string DataRoot { get; }
    public string SettingsFilePath => Path.Combine(DataRoot, "settings.json");
    public string ConversationsFilePath => Path.Combine(DataRoot, "conversations.json");
    public string AnalyticsFilePath => Path.Combine(DataRoot, "analytics.json");
    public string DocumentsDirectory => Path.Combine(DataRoot, "Documents");
    public string CacheDirectory => Path.Combine(DataRoot, "Cache");

    public AppPaths(string? dataRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(dataRoot))
        {
            DataRoot = Path.GetFullPath(dataRoot);
            return;
        }

        // Portable mode: opt in via a portable.marker file next to the executable
        // or the LLAMACHAT_PORTABLE=1 environment variable.
        bool isPortable =
            string.Equals(Environment.GetEnvironmentVariable("LLAMACHAT_PORTABLE"), "1", StringComparison.Ordinal) ||
            File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.marker"));

        if (isPortable)
        {
            DataRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Data"));
        }
        else
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            DataRoot = !string.IsNullOrWhiteSpace(localAppData)
                ? Path.Combine(localAppData, "LlamaChatApp")
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Data"));
        }
    }

    public string GetDocumentOffloadPath(string documentId) =>
        Path.Combine(DocumentsDirectory, $"{documentId}.txt");

    public string GetConversationCachePath(string conversationId) =>
        Path.Combine(CacheDirectory, $"{conversationId}.bin");

    public string GetConversationCacheManifestPath(string conversationId) =>
        Path.Combine(CacheDirectory, $"{conversationId}.bin.meta.json");
}
