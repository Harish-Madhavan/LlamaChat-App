using System.Collections.Generic;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public interface IConversationStorageService
{
    Task<List<ChatConversation>> LoadConversationsAsync(string? customPath = null);
    Task SaveConversationsAsync(IEnumerable<ChatConversation> conversations, string? customPath = null);
    Task ExportConversationJsonAsync(ChatConversation conversation, string filePath);
    Task<ChatConversation?> ImportConversationJsonAsync(string filePath);
    Task ExportConversationMarkdownAsync(ChatConversation conversation, string? modelName, string filePath);
    string GetConversationCachePath(string conversationId);
    void SaveCacheManifest(string conversationId, string modelPath, int contextSize, string systemPrompt);
    bool IsCacheManifestValid(string conversationId, string modelPath, int contextSize, string systemPrompt);
    void InvalidateConversationCache(string conversationId);
    void PruneOldCacheFiles(int retentionDays = 7);
    Task SaveDocumentOffloadAsync(string documentId, string text);
    void CloneDocumentOffload(string sourceDocumentId, string targetDocumentId, string? fallbackText = null);
    void DeleteDocumentOffload(string documentId);
}
