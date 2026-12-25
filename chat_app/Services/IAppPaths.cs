namespace LlamaChatApp.Services;

/// <summary>
/// Centralizes all application data directory and file paths so services do not
/// hardcode relative "Data/..." strings and tests can supply isolated roots.
/// </summary>
public interface IAppPaths
{
    string DataRoot { get; }
    string SettingsFilePath { get; }
    string ConversationsFilePath { get; }
    string AnalyticsFilePath { get; }
    string DocumentsDirectory { get; }
    string CacheDirectory { get; }

    string GetDocumentOffloadPath(string documentId);
    string GetConversationCachePath(string conversationId);
    string GetConversationCacheManifestPath(string conversationId);
}
