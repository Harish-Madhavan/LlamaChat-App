using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace LlamaChatApp.Services;

public class ConversationStorageService : IConversationStorageService
{
    private readonly ILogger<ConversationStorageService> _logger;

    public ConversationStorageService(ILogger<ConversationStorageService> logger)
    {
        _logger = logger;
    }

    private class SavedConversation
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? LastUsedModelPath { get; set; }
        public List<SavedMessage> Messages { get; set; } = new List<SavedMessage>();
        public List<AttachedDocument> AttachedDocuments { get; set; } = new List<AttachedDocument>();
    }

    private class SavedMessage
    {
        public string Author { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; }
    }

    public async Task<List<ChatConversation>> LoadConversationsAsync(string? customPath = null)
    {
        string path = customPath ?? AppConstants.CONVERSATIONS_FILE_PATH;
        var result = new List<ChatConversation>();
        try
        {
            if (File.Exists(path))
            {
                var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                var saved = JsonSerializer.Deserialize<List<SavedConversation>>(json);
                if (saved != null)
                {
                    foreach (var sc in saved)
                    {
                        var conv = MapToChatConversation(sc);
                        result.Add(conv);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load conversations from {Path}", path);
            BackupCorruptFile(path);
        }

        return result;
    }

    /// <summary>
    /// Moves an unreadable conversations file aside so a crash mid-save can never
    /// wipe the user's history without leaving recoverable evidence on disk.
    /// </summary>
    private void BackupCorruptFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            string backupPath = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Move(path, backupPath);
            _logger.LogWarning("Backed up unreadable conversations file to {BackupPath}", backupPath);
        }
        catch (Exception backupEx)
        {
            _logger.LogWarning(backupEx, "Failed to back up corrupt conversations file at {Path}", path);
        }
    }

    public async Task SaveConversationsAsync(IEnumerable<ChatConversation> conversations, string? customPath = null)
    {
        string path = customPath ?? AppConstants.CONVERSATIONS_FILE_PATH;
        try
        {
            var toSave = conversations.Select(c => MapToSavedConversation(c)).ToList();
            var json = JsonSerializer.Serialize(toSave, new JsonSerializerOptions { WriteIndented = true });
            await AtomicFileHelper.WriteAllTextAtomicAsync(path, json).ConfigureAwait(false);
            _logger.LogDebug("Conversations saved successfully to {Path}", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save conversations to {Path}", path);
            throw;
        }
    }

    public async Task ExportConversationJsonAsync(ChatConversation conversation, string filePath)
    {
        var toSave = MapToSavedConversation(conversation);
        var json = JsonSerializer.Serialize(toSave, new JsonSerializerOptions { WriteIndented = true });
        await AtomicFileHelper.WriteAllTextAtomicAsync(filePath, json).ConfigureAwait(false);
    }

    public async Task<ChatConversation?> ImportConversationJsonAsync(string filePath)
    {
        var json = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
        var saved = JsonSerializer.Deserialize<SavedConversation>(json);
        if (saved != null)
        {
            return MapToChatConversation(saved);
        }
        return null;
    }

    public async Task ExportConversationMarkdownAsync(ChatConversation conversation, string? modelName, string filePath)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Chat Transcript: {conversation.Title}");
        sb.AppendLine();
        sb.AppendLine($"**Date Exported:** {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (!string.IsNullOrEmpty(modelName))
        {
            sb.AppendLine($"**Model:** {modelName}");
        }
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();

        foreach (var m in conversation.Messages)
        {
            if (m.Author == AppConstants.ROLE_SYSTEM)
            {
                if (m.Text.StartsWith("[System Context", StringComparison.OrdinalIgnoreCase))
                    continue;

                sb.AppendLine($"**System:** *{m.Text}*");
                sb.AppendLine();
            }
            else if (m.Author == AppConstants.ROLE_USER)
            {
                sb.AppendLine($"### 👤 User");
                sb.AppendLine();
                sb.AppendLine(m.Text);
                sb.AppendLine();
            }
            else if (m.Author == AppConstants.ROLE_ASSISTANT)
            {
                sb.AppendLine($"### 🤖 Assistant");
                sb.AppendLine();
                sb.AppendLine(m.Text);
                sb.AppendLine();
                if (m.HasMetrics)
                {
                    sb.AppendLine($"*Generation metrics: {m.Metrics.TokenCount} tokens | {m.Metrics.ElapsedTime:s\\.fff}s | {m.Metrics.TokensPerSecond:F2} t/s*");
                    sb.AppendLine();
                }
            }
            else if (m.Author == AppConstants.ROLE_ERROR)
            {
                sb.AppendLine($"### ⚠️ Error");
                sb.AppendLine();
                sb.AppendLine($"> {m.Text}");
                sb.AppendLine();
            }
        }

        await AtomicFileHelper.WriteAllTextAtomicAsync(filePath, sb.ToString()).ConfigureAwait(false);
    }

    public void InvalidateConversationCache(string conversationId)
    {
        if (string.IsNullOrEmpty(conversationId)) return;
        try
        {
            string cachePath = Path.Combine("Data", "Cache", $"{conversationId}.bin");
            if (File.Exists(cachePath)) File.Delete(cachePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete cache file for {ConversationId}", conversationId);
        }
    }

    public void PruneOldCacheFiles(int retentionDays = 7)
    {
        try
        {
            string cacheDir = Path.Combine("Data", "Cache");
            if (!Directory.Exists(cacheDir)) return;

            var files = Directory.GetFiles(cacheDir, "*.bin");
            var cutOffDate = DateTime.Now.AddDays(-retentionDays);
            int deletedCount = 0;

            foreach (var file in files)
            {
                try
                {
                    var lastWrite = File.GetLastWriteTime(file);
                    if (lastWrite < cutOffDate)
                    {
                        File.Delete(file);
                        deletedCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to prune cache file {File}", file);
                }
            }

            if (deletedCount > 0)
            {
                _logger.LogInformation("Pruned {Count} expired KV cache files", deletedCount);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cache pruning failed");
        }
    }

    public void DeleteDocumentOffload(string documentId)
    {
        if (string.IsNullOrEmpty(documentId)) return;
        try
        {
            string filePath = Path.Combine("Data", "Documents", $"{documentId}.txt");
            if (File.Exists(filePath)) File.Delete(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete offloaded document file: {Id}", documentId);
        }
    }

    private static SavedConversation MapToSavedConversation(ChatConversation c)
    {
        return new SavedConversation
        {
            Id = c.Id,
            Title = c.Title,
            LastUsedModelPath = c.LastUsedModelPath,
            Messages = c.Messages
                .Where(m => !m.Text.StartsWith("[System Context", StringComparison.OrdinalIgnoreCase))
                .Select(m => new SavedMessage { Author = m.Author, Text = m.Text, Timestamp = m.Timestamp }).ToList(),
            AttachedDocuments = c.AttachedDocuments.ToList()
        };
    }

    private static ChatConversation MapToChatConversation(SavedConversation sc)
    {
        var conv = new ChatConversation
        {
            Id = string.IsNullOrEmpty(sc.Id) ? Guid.NewGuid().ToString("N") : sc.Id,
            Title = sc.Title,
            LastUsedModelPath = sc.LastUsedModelPath
        };

        foreach (var sm in sc.Messages)
        {
            var alignment = sm.Author == AppConstants.ROLE_USER ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            var authorBrush = sm.Author == AppConstants.ROLE_USER ? Brushes.DodgerBlue :
                              sm.Author == AppConstants.ROLE_ASSISTANT ? Brushes.DarkGreen : Brushes.DarkSlateGray;
            var bubbleBg = sm.Author == AppConstants.ROLE_USER
                ? new SolidColorBrush(Color.FromRgb(AppConstants.Colors.USER_R, AppConstants.Colors.USER_G, AppConstants.Colors.USER_B))
                : new SolidColorBrush(Color.FromRgb(AppConstants.Colors.ASSISTANT_R, AppConstants.Colors.ASSISTANT_G, AppConstants.Colors.ASSISTANT_B));
            // Freezable brushes can then be safely shared across threads.
            if (bubbleBg.CanFreeze) bubbleBg.Freeze();

            conv.Messages.Add(new ChatMessage
            {
                Author = sm.Author,
                Text = sm.Text,
                Timestamp = sm.Timestamp == default ? DateTime.Now : sm.Timestamp,
                Alignment = alignment,
                AuthorBrush = authorBrush,
                BubbleBackground = bubbleBg
            });
        }

        if (sc.AttachedDocuments != null)
        {
            foreach (var doc in sc.AttachedDocuments)
            {
                conv.AttachedDocuments.Add(doc);
            }
        }

        return conv;
    }
}
