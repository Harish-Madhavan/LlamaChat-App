using LlamaChatApp;
using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class RagServiceTests
{
    private readonly Mock<IPdfService> _pdfServiceMock;
    private readonly RagService _ragService;

    public RagServiceTests()
    {
        _pdfServiceMock = new Mock<IPdfService>();
        _ragService = new RagService(_pdfServiceMock.Object, NullLogger<RagService>.Instance);
    }

    [Fact]
    public void Tokenize_FiltersStopWordsAndShortTokens()
    {
        string input = "This is a comprehensive test for the advanced LLM architecture in C#.";
        var tokens = _ragService.Tokenize(input);

        Assert.DoesNotContain("this", tokens);
        Assert.DoesNotContain("is", tokens);
        Assert.DoesNotContain("a", tokens);
        Assert.DoesNotContain("for", tokens);
        Assert.DoesNotContain("the", tokens);
        Assert.DoesNotContain("in", tokens);

        Assert.Contains("comprehensive", tokens);
        Assert.Contains("test", tokens);
        Assert.Contains("advanced", tokens);
        Assert.Contains("llm", tokens);
        Assert.Contains("architecture", tokens);
    }

    [Fact]
    public void ChunkText_SplitsCorrectlyWithOverlap()
    {
        string text = string.Join(" ", new[] { "word1", "word2", "word3", "word4", "word5", "word6", "word7", "word8", "word9", "word10" });
        var chunks = _ragService.ChunkText(text, chunkSizeWords: 5, overlapWords: 2);

        Assert.True(chunks.Count >= 2);
        Assert.Equal("word1 word2 word3 word4 word5", chunks[0]);
        Assert.Equal("word4 word5 word6 word7 word8", chunks[1]);
    }

    [Fact]
    public async Task RetrieveRelevantContextAsync_ReturnsTopMatchingSnippets()
    {
        var doc1 = new AttachedDocument
        {
            FileName = "quantum_physics.txt",
            ExtractedText = "Quantum entanglement is a phenomenon where quantum particles become inextricably linked regardless of distance."
        };
        var doc2 = new AttachedDocument
        {
            FileName = "culinary_recipes.txt",
            ExtractedText = "To make a delicious chocolate cake, blend dark cocoa powder with flour, organic butter, and raw sugar."
        };

        var docs = new List<AttachedDocument> { doc1, doc2 };
        var (contextText, snippets) = await _ragService.RetrieveRelevantContextAsync("Explain quantum entanglement particles", docs);

        Assert.NotEmpty(snippets);
        Assert.Equal("quantum_physics.txt", snippets[0].SourceFileName);
        Assert.True(snippets[0].Score > 0);
        Assert.Contains("Quantum entanglement", contextText);
    }

    [Fact]
    public async Task RetrieveRelevantContextAsync_ReturnsEmptyWhenNoDocuments()
    {
        var (contextText, snippets) = await _ragService.RetrieveRelevantContextAsync("hello", new List<AttachedDocument>());

        Assert.Empty(contextText);
        Assert.Empty(snippets);
    }
}
