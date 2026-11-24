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
        DataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.GetFullPath("Data")
            : Path.GetFullPath(dataRoot);
    }

    public string GetDocumentOffloadPath(string documentId) =>
        Path.Combine(DocumentsDirectory, $"{documentId}.txt");

    public string GetConversationCachePath(string conversationId) =>
        Path.Combine(CacheDirectory, $"{conversationId}.bin");
}
