using LlamaChatApp.Services;
using Xunit;

namespace LlamaChatApp.Tests;

public class ContextHistoryHelperTests
{
    [Fact]
    public void IsSystemContextMessage_IdentifiesOnlyInjectedRagSystemMessages()
    {
        var ragMsg = new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = "[System Context from Documents]\nhello" };
        var noticeMsg = new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = "Chat cleared." };
        var userMsg = new ChatMessage { Author = AppConstants.ROLE_USER, Text = "[System Context] user quote" };

        Assert.True(ContextHistoryHelper.IsSystemContextMessage(ragMsg));
        Assert.False(ContextHistoryHelper.IsSystemContextMessage(noticeMsg));
        Assert.False(ContextHistoryHelper.IsSystemContextMessage(userMsg));
    }

    [Fact]
    public void PruneHistory_KeepsMostRecentMessagesWithinBudgetAndLatestRagContext()
    {
        var conv = new ChatConversation { Title = "Test" };
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = "[System Context]\nold" });
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = new string('a', 100) });
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = new string('b', 100) });
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_SYSTEM, Text = "[System Context]\nnew" });
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "latest question" });

        // Simple deterministic tokenizer: 1 token per character
        var pruned = ContextHistoryHelper.PruneHistory(
            conv,
            systemPrompt: "sys",
            contextLimit: 500,
            maxTokens: 200,
            newPromptTokens: 0,
            countTokens: s => s.Length);

        Assert.Contains(pruned, m => m.Text == "latest question");
        Assert.Contains(pruned, m => m.Text == "[System Context]\nnew");
        Assert.DoesNotContain(pruned, m => m.Text == "[System Context]\nold");
    }

    [Theory]
    [InlineData(0, 0, ContextUsageLevel.Inactive)]
    [InlineData(500, 2048, ContextUsageLevel.Normal)]
    [InlineData(1500, 2048, ContextUsageLevel.Warning)]
    [InlineData(1900, 2048, ContextUsageLevel.Critical)]
    public void GetUsageLevel_ReturnsExpectedThreshold(int count, int limit, ContextUsageLevel expected)
    {
        Assert.Equal(expected, ContextHistoryHelper.GetUsageLevel(count, limit));
    }
}
