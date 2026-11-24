using LlamaChatApp.ViewModels;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public interface IRagService
{
    List<string> ChunkText(string text, int chunkSizeWords = 150, int overlapWords = 20);
    List<string> Tokenize(string text);
    Task<string> ExtractDocumentTextAsync(string filePath);
    Task<(string ContextText, List<RagSnippet> Snippets)> RetrieveRelevantContextAsync(
        string prompt, 
        IEnumerable<AttachedDocument> documents, 
        int chunkSizeWords = 150, 
        int overlapWords = 20, 
        int maxCharacters = 2000);
}
