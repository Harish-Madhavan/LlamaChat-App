using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class Phase3FeaturesTests
{
    [Theory]
    [InlineData(@"D:\models\gemma-3n-E4B-it-Q4_K_M.gguf", "Gemma", "<end_of_turn>")]
    [InlineData(@"C:\models\Meta-Llama-3-8B-Instruct.gguf", "Llama-3", "<|eot_id|>")]
    [InlineData(@"C:\models\qwen2.5-7b-instruct.gguf", "ChatML", "<|im_end|>")]
    [InlineData(@"C:\models\mistral-7b-instruct.gguf", "Mistral", "</s>")]
    [InlineData(@"C:\models\phi-4-mini.gguf", "Phi", "<|end|>")]
    [InlineData(@"C:\models\custom-model.gguf", "Default", "User:")]
    public void ChatTemplateHelper_DetectsExpectedProfileAndAntiPrompts(string modelPath, string expectedProfile, string expectedStopToken)
    {
        var profile = ChatTemplateHelper.DetectProfile(modelPath);
        Assert.Equal(expectedProfile, profile.Name);
        Assert.Contains(expectedStopToken, profile.AntiPrompts);
    }

    [Fact]
    public void SpeechService_CleanMarkdownForTts_PreservesCodeIdentifiersMathAndCSharp()
    {
        string input = """
            ## Heading Title
            Use **bold** and *italic* with `my_var` and snake_case_name in C#.
            Compute 2 * 3 carefully and see [docs](https://example.com).
            ```csharp
            var hidden = 42;
            ```
            """;

        string cleaned = SpeechService.CleanMarkdownForTts(input);

        Assert.DoesNotContain("##", cleaned);
        Assert.DoesNotContain("hidden = 42", cleaned);
        Assert.DoesNotContain("https://example.com", cleaned);
        Assert.Contains("Heading Title", cleaned);
        Assert.Contains("bold", cleaned);
        Assert.Contains("italic", cleaned);
        Assert.Contains("my_var", cleaned);
        Assert.Contains("snake_case_name", cleaned);
        Assert.Contains("C#", cleaned);
        Assert.Contains("2 * 3", cleaned);
        Assert.Contains("docs", cleaned);
    }

    [Fact]
    public void RagService_Tokenize_PreservesTechnicalShortTokens()
    {
        var rag = new RagService(new Mock<IPdfService>().Object, NullLogger<RagService>.Instance);
        var tokens = rag.Tokenize("We use AI, ML, C#, Go, JS, UI, and KV caching in the app.");

        Assert.Contains("ai", tokens);
        Assert.Contains("ml", tokens);
        Assert.Contains("c#", tokens);
        Assert.Contains("go", tokens);
        Assert.Contains("js", tokens);
        Assert.Contains("ui", tokens);
        Assert.Contains("kv", tokens);
        Assert.DoesNotContain("the", tokens);
        Assert.DoesNotContain("in", tokens);
    }

    [Fact]
    public async Task RagService_PopulatesLocationLabel_AndDetectsSameLengthEdits()
    {
        var rag = new RagService(new Mock<IPdfService>().Object, NullLogger<RagService>.Instance);
        var doc = new AttachedDocument
        {
            Id = "doc-hash-test",
            FileName = "guide.md",
            ExtractedText = "alpha topic documentation text"
        };

        var (ctx1, snippets1) = await rag.RetrieveRelevantContextAsync("alpha topic", new[] { doc });
        Assert.NotEmpty(snippets1);
        Assert.Equal("Chunk 1", snippets1[0].LocationLabel);
        Assert.Contains("[Chunk 1]", ctx1);

        // Same exact length, different content: content-hash cache key must invalidate.
        doc.ExtractedText = "omega topic documentation text";
        Assert.Equal("alpha topic documentation text".Length, doc.ExtractedText.Length);

        var (ctx2, snippets2) = await rag.RetrieveRelevantContextAsync("omega topic", new[] { doc });
        Assert.NotEmpty(snippets2);
        Assert.Contains("omega topic", ctx2);
    }

    [Fact]
    public void RagService_CalculateContextCharBudget_ScalesWithWindowAndClamps()
    {
        int tiny = RagService.CalculateContextCharBudget(contextSize: 512, maxTokens: 400, usedTokens: 200);
        int medium = RagService.CalculateContextCharBudget(contextSize: 2048, maxTokens: 256, usedTokens: 100);
        int huge = RagService.CalculateContextCharBudget(contextSize: 32768, maxTokens: 512, usedTokens: 100);

        Assert.Equal(400, tiny);
        Assert.InRange(medium, 400, 4000);
        Assert.True(medium > tiny);
        Assert.Equal(4000, huge);
    }
}
