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
    void InvalidateConversationCache(string conversationId);
    void PruneOldCacheFiles(int retentionDays = 7);
    void DeleteDocumentOffload(string documentId);
}
