using System;
using System.Collections.Generic;
using System.Linq;

namespace LlamaChatApp.Services;

/// <summary>
/// Pure helpers for identifying injected RAG system-context messages,
/// computing context token usage, and pruning history to fit the model window.
/// </summary>
public static class ContextHistoryHelper
{
    public const string SystemContextPrefix = "[System Context";

    public static bool IsSystemContextText(string? text) =>
        !string.IsNullOrEmpty(text) && text.StartsWith(SystemContextPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsSystemContextMessage(ChatMessage? message) =>
        message != null &&
        message.Author == AppConstants.ROLE_SYSTEM &&
        IsSystemContextText(message.Text);

    public static int EstimateTotalTokens(
        IEnumerable<ChatMessage>? messages,
        string? systemPrompt,
        Func<string, int> countTokens)
    {
        int total = countTokens(systemPrompt ?? string.Empty);
        if (messages == null) return total;

        foreach (var m in messages)
        {
            if (m.Author == AppConstants.ROLE_USER ||
                m.Author == AppConstants.ROLE_ASSISTANT ||
                IsSystemContextMessage(m))
            {
                total += countTokens(m.Text);
            }
        }
        return total;
    }

    public static List<(string Author, string Text)> PruneHistory(
        ChatConversation? conversation,
        string? systemPrompt,
        int contextLimit,
        int maxTokens,
        int newPromptTokens,
        Func<string, int> countTokens)
    {
        var history = new List<(string Author, string Text)>();
        if (conversation == null) return history;

        int limit = contextLimit > 0 ? contextLimit : AppConstants.DEFAULT_CONTEXT_SIZE;
        int maxAllowedTokens = Math.Max(150, limit - maxTokens - 200);
        int currentTotal = countTokens(systemPrompt ?? string.Empty) + newPromptTokens;

        var lastRagContextMsg = conversation.Messages.LastOrDefault(IsSystemContextMessage);
        var candidates = conversation.Messages
            .Where(m => m.Author == AppConstants.ROLE_USER ||
                        m.Author == AppConstants.ROLE_ASSISTANT ||
                        m == lastRagContextMsg)
            .ToList();

        for (int i = candidates.Count - 1; i >= 0; i--)
        {
            var m = candidates[i];
            int tokens = countTokens(m.Text);
            if (currentTotal + tokens > maxAllowedTokens)
            {
                break;
            }
            history.Insert(0, (m.Author, m.Text));
            currentTotal += tokens;
        }

        return history;
    }

    public static ContextUsageLevel GetUsageLevel(int tokenCount, int contextLimit)
    {
        if (contextLimit <= 0) return ContextUsageLevel.Inactive;
        if (tokenCount > contextLimit * 0.9) return ContextUsageLevel.Critical;
        if (tokenCount > contextLimit * 0.7) return ContextUsageLevel.Warning;
        return ContextUsageLevel.Normal;
    }
}
