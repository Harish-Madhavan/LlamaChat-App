using LlamaChatApp.ViewModels;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class RagService : IRagService
{
    private readonly IPdfService _pdfService;
    private readonly ILogger<RagService> _logger;

    private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "but", "if", "then", "else", "when", "at", "by", "from", "for", 
        "in", "out", "of", "on", "to", "with", "is", "was", "were", "are", "be", "been", "have", "has", 
        "had", "this", "that", "these", "those"
    };

    private static readonly string[] DocumentIntentKeywords = new[]
    {
        "document", "pdf", "file", "attach", "summar", "about", "read", "overview", "contents", "explain", "what is", "what does", "tell me"
    };

    public RagService(IPdfService pdfService, ILogger<RagService> logger)
    {
        _pdfService = pdfService;
        _logger = logger;
    }

    private static readonly char[] TokenSeparators = new[] { ' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '-', '_', '"', '\'', '/' };

    public List<string> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries)
                   .Select(t => t.ToLowerInvariant().Trim())
                   .Where(t => t.Length > 2 && !StopWords.Contains(t))
                   .ToList();
    }

    public List<string> ChunkText(string text, int chunkSizeWords = 150, int overlapWords = 20)
    {
        var chunks = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        if (chunkSizeWords <= 0) chunkSizeWords = 150;
        overlapWords = Math.Clamp(overlapWords, 0, chunkSizeWords - 1);

        var words = text.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return chunks;

        int step = chunkSizeWords - overlapWords;
        if (step <= 0) step = chunkSizeWords;

        for (int i = 0; i < words.Length; i += step)
        {
            var chunkWords = words.Skip(i).Take(chunkSizeWords).ToArray();
            if (chunkWords.Length == 0) break;
            chunks.Add(string.Join(" ", chunkWords));
            
            if (i + chunkSizeWords >= words.Length) break;
        }
        return chunks;
    }

    public async Task<string> ExtractDocumentTextAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            _logger.LogWarning("Document file not found: {Path}", filePath);
            return string.Empty;
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".pdf")
        {
            return await _pdfService.ExtractTextAsync(filePath).ConfigureAwait(false);
        }

        // Support plain text, markdown, source code files
        return await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
    }

    public async Task<string> GetDocumentTextAsync(AttachedDocument doc)
    {
        if (!string.IsNullOrEmpty(doc.ExtractedText))
        {
            return doc.ExtractedText;
        }

        try
        {
            string filePath = Path.Combine("Data", "Documents", $"{doc.Id}.txt");
            if (File.Exists(filePath))
            {
                doc.ExtractedText = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
                return doc.ExtractedText;
            }

            // Fallback: If offloaded document text is missing, attempt recovery from doc.FullPath
            if (!string.IsNullOrEmpty(doc.FullPath) && File.Exists(doc.FullPath))
            {
                string text = await ExtractDocumentTextAsync(doc.FullPath).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(text))
                {
                    doc.ExtractedText = text;
                    try
                    {
                        string docDir = Path.Combine("Data", "Documents");
                        Directory.CreateDirectory(docDir);
                        await AtomicFileHelper.WriteAllTextAtomicAsync(filePath, text).ConfigureAwait(false);
                    }
                    catch (Exception writeEx)
                    {
                        _logger.LogWarning(writeEx, "Failed to write recovered offloaded document text");
                    }
                    return text;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load offloaded document text for {FileName}", doc.FileName);
        }

        return string.Empty;
    }

    private class ParagraphInfo
    {
        public string SourceFileName { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public Dictionary<string, int> TermFrequencies { get; set; } = new Dictionary<string, int>();
        public int TotalTermCount { get; set; }
        public double Score { get; set; }
    }

    public async Task<(string ContextText, List<RagSnippet> Snippets)> RetrieveRelevantContextAsync(
        string prompt, 
        IEnumerable<AttachedDocument> documents, 
        int chunkSizeWords = 150, 
        int overlapWords = 20, 
        int maxCharacters = 2000)
    {
        var docList = documents?.ToList();
        if (docList == null || docList.Count == 0 || string.IsNullOrWhiteSpace(prompt))
        {
            return (string.Empty, new List<RagSnippet>());
        }

        // 1. Gather all chunks across all attached documents
        var paragraphInfos = new List<ParagraphInfo>();
        foreach (var doc in docList)
        {
            string fullText = await GetDocumentTextAsync(doc).ConfigureAwait(false);
            var chunks = ChunkText(fullText, chunkSizeWords, overlapWords);
            foreach (var p in chunks)
            {
                var cleanP = p.Trim();
                if (string.IsNullOrWhiteSpace(cleanP)) continue;

                var terms = Tokenize(cleanP);
                if (terms.Count == 0) continue;

                var tf = new Dictionary<string, int>();
                foreach (var term in terms)
                {
                    tf[term] = tf.TryGetValue(term, out int val) ? val + 1 : 1;
                }

                paragraphInfos.Add(new ParagraphInfo
                {
                    SourceFileName = doc.FileName,
                    Text = cleanP,
                    TermFrequencies = tf,
                    TotalTermCount = terms.Count
                });
            }
        }

        int n = paragraphInfos.Count;
        if (n == 0)
        {
            return (string.Empty, new List<RagSnippet>());
        }

        // 2. Compute Document Frequencies (DF)
        var df = new Dictionary<string, int>();
        foreach (var pi in paragraphInfos)
        {
            foreach (var term in pi.TermFrequencies.Keys)
            {
                df[term] = df.TryGetValue(term, out int val) ? val + 1 : 1;
            }
        }

        // 3. Compute Inverse Document Frequencies (IDF)
        var idf = new Dictionary<string, double>();
        foreach (var kvp in df)
        {
            idf[kvp.Key] = Math.Log(1.0 + (double)n / (1.0 + kvp.Value));
        }

        // 4. Tokenize the user prompt
        var queryTerms = Tokenize(prompt);
        if (queryTerms.Count == 0)
        {
            return await HandleFallbackAsync(prompt, docList, maxCharacters).ConfigureAwait(false);
        }

        var queryTf = new Dictionary<string, int>();
        foreach (var qTerm in queryTerms)
        {
            queryTf[qTerm] = queryTf.TryGetValue(qTerm, out int val) ? val + 1 : 1;
        }

        double queryNormSquared = 0;
        foreach (var kvp in queryTf)
        {
            string term = kvp.Key;
            if (idf.TryGetValue(term, out double termIdf))
            {
                double weight = kvp.Value * termIdf;
                queryNormSquared += weight * weight;
            }
        }

        if (queryNormSquared == 0)
        {
            return await HandleFallbackAsync(prompt, docList, maxCharacters).ConfigureAwait(false);
        }

        double queryNorm = Math.Sqrt(queryNormSquared);

        // 5. Score paragraphs using Cosine Similarity
        foreach (var pi in paragraphInfos)
        {
            double dotProduct = 0;
            double docNormSquared = 0;

            foreach (var kvp in pi.TermFrequencies)
            {
                string term = kvp.Key;
                double termIdf = idf.TryGetValue(term, out double val) ? val : 0.0;
                double weight = kvp.Value * termIdf;
                docNormSquared += weight * weight;

                if (queryTf.TryGetValue(term, out int qFreq))
                {
                    double qWeight = qFreq * termIdf;
                    dotProduct += weight * qWeight;
                }
            }

            if (docNormSquared > 0)
            {
                double docNorm = Math.Sqrt(docNormSquared);
                pi.Score = dotProduct / (queryNorm * docNorm);
            }
            else
            {
                pi.Score = 0;
            }
        }

        // 6. Rank paragraphs by score and take top ones within maxCharacters limit
        var rankedParagraphs = paragraphInfos
            .Where(p => p.Score > 0.01)
            .OrderByDescending(p => p.Score)
            .ToList();

        if (rankedParagraphs.Count == 0)
        {
            return await HandleFallbackAsync(prompt, docList, maxCharacters).ConfigureAwait(false);
        }

        var snippets = rankedParagraphs.Select(p => new RagSnippet
        {
            SourceFileName = p.SourceFileName,
            Text = p.Text,
            Score = p.Score
        }).ToList();

        var sb = new StringBuilder();
        foreach (var p in rankedParagraphs)
        {
            if (sb.Length + p.Text.Length > maxCharacters)
            {
                if (sb.Length == 0)
                {
                    string truncated = p.Text.Length > maxCharacters 
                        ? p.Text.Substring(0, maxCharacters) + "..." 
                        : p.Text;
                    sb.AppendLine($"--- Snippet from {p.SourceFileName} (Relevance: {p.Score:F2}) ---");
                    sb.AppendLine(truncated);
                    sb.AppendLine();
                }
                break;
            }

            sb.AppendLine($"--- Snippet from {p.SourceFileName} (Relevance: {p.Score:F2}) ---");
            sb.AppendLine(p.Text);
            sb.AppendLine();
        }

        return (sb.ToString(), snippets);
    }

    private async Task<(string ContextText, List<RagSnippet> Snippets)> HandleFallbackAsync(
        string prompt, 
        List<AttachedDocument> docList, 
        int maxCharacters)
    {
        if (IsQueryAboutDocument(prompt))
        {
            var firstDoc = docList.FirstOrDefault();
            if (firstDoc != null)
            {
                string fullText = await GetDocumentTextAsync(firstDoc).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fullText))
                {
                    string fallbackText = fullText.Length > maxCharacters ? fullText.Substring(0, maxCharacters) + "..." : fullText;
                    var snippets = new List<RagSnippet>
                    {
                        new RagSnippet
                        {
                            SourceFileName = firstDoc.FileName,
                            Text = fallbackText,
                            Score = 1.0
                        }
                    };
                    return (fallbackText, snippets);
                }
            }
        }

        return (string.Empty, new List<RagSnippet>());
    }

    private bool IsQueryAboutDocument(string prompt)
    {
        if (string.IsNullOrEmpty(prompt)) return false;
        var lowerPrompt = prompt.ToLowerInvariant();
        return DocumentIntentKeywords.Any(k => lowerPrompt.Contains(k));
    }
}
