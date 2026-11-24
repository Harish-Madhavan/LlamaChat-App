using LlamaChatApp;
using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class ConversationStorageServiceTests
{
    [Fact]
    public async Task ExportAndImportConversationJsonAsync_PreservesStructure()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"conv_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new ConversationStorageService(NullLogger<ConversationStorageService>.Instance);
            var conv = new ChatConversation
            {
                Title = "Test Architecture Chat",
                LastUsedModelPath = @"C:\models\llama3.gguf"
            };
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "Explain microservices" });
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = "Microservices are loosely coupled services..." });

            await service.ExportConversationJsonAsync(conv, tempPath);

            var imported = await service.ImportConversationJsonAsync(tempPath);

            Assert.NotNull(imported);
            Assert.Equal("Test Architecture Chat", imported.Title);
            Assert.Equal(@"C:\models\llama3.gguf", imported.LastUsedModelPath);
            Assert.Equal(2, imported.Messages.Count);
            Assert.Equal("Explain microservices", imported.Messages[0].Text);
            Assert.Equal("Microservices are loosely coupled services...", imported.Messages[1].Text);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ExportAndImportConversationJsonAsync_PreservesTimestamps()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"conv_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new ConversationStorageService(NullLogger<ConversationStorageService>.Instance);
            var conv = new ChatConversation { Title = "Timestamp Chat" };
            var sentAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "Hello", Timestamp = sentAt });

            await service.ExportConversationJsonAsync(conv, tempPath);
            var imported = await service.ImportConversationJsonAsync(tempPath);

            Assert.NotNull(imported);
            Assert.Equal(sentAt, imported.Messages[0].Timestamp);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ImportConversationJsonAsync_LegacyFileWithoutTimestamps_DefaultsToNow()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"conv_test_{Guid.NewGuid():N}.json");
        try
        {
            // Pre-timestamp file format: messages carry only Author/Text.
            await File.WriteAllTextAsync(tempPath,
                """{"Id":"abc","Title":"Legacy","LastUsedModelPath":null,"Messages":[{"Author":"User","Text":"Hi"}],"AttachedDocuments":[]}""");

            var service = new ConversationStorageService(NullLogger<ConversationStorageService>.Instance);
            var imported = await service.ImportConversationJsonAsync(tempPath);

            Assert.NotNull(imported);
            Assert.Single(imported.Messages);
            Assert.NotEqual(default, imported.Messages[0].Timestamp);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task LoadConversationsAsync_CorruptFile_ReturnsEmptyAndBacksUp()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"conv_test_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempPath, "{{{ not valid json !!!");

            var service = new ConversationStorageService(NullLogger<ConversationStorageService>.Instance);
            var result = await service.LoadConversationsAsync(tempPath);

            Assert.Empty(result);
            Assert.False(File.Exists(tempPath));
            Assert.Single(Directory.GetFiles(Path.GetTempPath(), $"{Path.GetFileName(tempPath)}.corrupt-*.bak"));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            foreach (var bak in Directory.GetFiles(Path.GetTempPath(), $"{Path.GetFileName(tempPath)}.corrupt-*.bak"))
            {
                File.Delete(bak);
            }
        }
    }

    [Fact]
    public async Task ExportConversationMarkdownAsync_FormatsMarkdownProperly()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"conv_test_{Guid.NewGuid():N}.md");
        try
        {
            var service = new ConversationStorageService(NullLogger<ConversationStorageService>.Instance);
            var conv = new ChatConversation { Title = "Markdown Export Test" };
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "How to write a unit test?" });
            conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = "Use xUnit with Fact attribute." });

            await service.ExportConversationMarkdownAsync(conv, "Llama-3-8B.gguf", tempPath);

            string content = await File.ReadAllTextAsync(tempPath);
            Assert.Contains("# Chat Transcript: Markdown Export Test", content);
            Assert.Contains("**Model:** Llama-3-8B.gguf", content);
            Assert.Contains("### 👤 User", content);
            Assert.Contains("How to write a unit test?", content);
            Assert.Contains("### 🤖 Assistant", content);
            Assert.Contains("Use xUnit with Fact attribute.", content);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
