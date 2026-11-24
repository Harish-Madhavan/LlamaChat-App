using LlamaChatApp;
using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class MultiFormatRagTests
{
    [Fact]
    public async Task ExtractDocumentTextAsync_ExtractsPlainTextAndCodeFiles()
    {
        string tempTextFile = Path.Combine(Path.GetTempPath(), $"rag_code_{Guid.NewGuid():N}.cs");
        try
        {
            string codeContent = "public class Calculator { public int Add(int a, int b) => a + b; }";
            await File.WriteAllTextAsync(tempTextFile, codeContent);

            var pdfMock = new Mock<IPdfService>();
            var ragService = new RagService(pdfMock.Object, NullLogger<RagService>.Instance);

            string extracted = await ragService.ExtractDocumentTextAsync(tempTextFile);

            Assert.Equal(codeContent, extracted);
        }
        finally
        {
            if (File.Exists(tempTextFile)) File.Delete(tempTextFile);
        }
    }

    [Fact]
    public async Task RetrieveRelevantContextAsync_MultiDocumentMixedTypes_RanksProperly()
    {
        var pdfMock = new Mock<IPdfService>();
        var ragService = new RagService(pdfMock.Object, NullLogger<RagService>.Instance);

        var doc1 = new AttachedDocument
        {
            FileName = "Architecture.md",
            ExtractedText = "The system uses Microservices architecture with Kafka event bus and CQRS pattern for high scalability."
        };
        var doc2 = new AttachedDocument
        {
            FileName = "Database.sql",
            ExtractedText = "CREATE TABLE Users (Id INT PRIMARY KEY, Username VARCHAR(100), Email VARCHAR(255));"
        };

        var (contextText, snippets) = await ragService.RetrieveRelevantContextAsync(
            "What architecture pattern is used?", 
            new List<AttachedDocument> { doc1, doc2 });

        Assert.NotEmpty(snippets);
        Assert.Equal("Architecture.md", snippets[0].SourceFileName);
        Assert.Contains("Microservices", contextText);
        Assert.Contains("CQRS", contextText);
    }
}
