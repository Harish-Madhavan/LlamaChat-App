using LlamaChatApp.ViewModels;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class RagService : IRagService
{
    private readonly IPdfService _pdfService;
    private readonly ILogger<RagService> _logger;
    private readonly IAppPaths _appPaths;

    private static readonly HashSet<string> StopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "and", "or", "but", "if", "then", "else", "when", "at", "by", "from", "for", 
        "in", "out", "of", "on", "to", "with", "is", "was", "were", "are", "be", "been", "have", "has", 
        "had", "this", "that", "these", "those"
    };

    private static readonly HashSet<string> TechnicalShortTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ai", "ml", "ui", "ux", "io", "os", "db", "id", "js", "ts", "go", "py", "cs",
        "c#", "vr", "ar", "ci", "cd", "ip", "qr", "qa", "gc", "kv", "pr"
    };

    private static readonly string[] DocumentIntentKeywords = new[]
    {
        "document", "pdf", "file", "attach", "summar", "about", "read", "overview", "contents", "explain", "what is", "what does", "tell me"
    };

    public RagService(IPdfService pdfService, ILogger<RagService> logger, IAppPaths? appPaths = null)
    {
        _pdfService = pdfService;
        _logger = logger;
        _appPaths = appPaths ?? new AppPaths();
    }

    private const long MaxPlainTextBytes = 10 * 1024 * 1024; // 10 MB safety limit
    private const int MaxCachedDocumentEntries = 64;
    private readonly Dictionary<string, List<CachedChunk>> _chunkCache = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _chunkCacheOrder = new();
    private readonly object _chunkCacheLock = new();

    private static readonly char[] TokenSeparators = new[] { ' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '-', '_', '"', '\'', '/' };

    /// <summary>
    /// Computes a safe character budget for injected RAG context based on the active
    /// model's context window, reserved generation tokens, and tokens already used.
    /// </summary>
    public static int CalculateContextCharBudget(int contextSize, int maxTokens, int usedTokens)
    {
        int effectiveContext = contextSize > 0 ? contextSize : AppConstants.DEFAULT_CONTEXT_SIZE;
        int remainingTokens = Math.Max(0, effectiveContext - Math.Max(0, maxTokens) - Math.Max(0, usedTokens) - 100);
        int ragTokenBudget = (int)(remainingTokens * 0.35);
        int estimatedChars = ragTokenBudget * 4;
        return Math.Clamp(estimatedChars, 400, 4000);
    }

    public List<string> Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries)
                   .Select(t => t.ToLowerInvariant().Trim())
                   .Where(t => !StopWords.Contains(t) && (t.Length > 2 || TechnicalShortTokens.Contains(t)))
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
            int count = Math.Min(chunkSizeWords, words.Length - i);
            if (count <= 0) break;
            chunks.Add(string.Join(" ", words, i, count));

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

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length > MaxPlainTextBytes)
        {
            throw new InvalidOperationException($"File '{fileInfo.Name}' exceeds the {MaxPlainTextBytes / (1024 * 1024)} MB plain-text attachment limit.");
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
            string filePath = _appPaths.GetDocumentOffloadPath(doc.Id);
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

    private sealed class CachedChunk
    {
        public string SourceFileName { get; init; } = string.Empty;
        public string LocationLabel { get; init; } = string.Empty;
        public string Text { get; init; } = string.Empty;
        public Dictionary<string, int> TermFrequencies { get; init; } = new();
    }

    private sealed class ScoredChunk
    {
        public CachedChunk Chunk { get; init; } = null!;
        public double Score { get; set; }
    }

    private List<CachedChunk> GetOrBuildDocumentChunks(AttachedDocument doc, string fullText, int chunkSizeWords, int overlapWords)
    {
        string contentHash = ComputeContentHashPrefix(fullText);
        string cacheKey = $"{doc.Id}:{chunkSizeWords}:{overlapWords}:{contentHash}";
        lock (_chunkCacheLock)
        {
            if (_chunkCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var built = new List<CachedChunk>();
        var chunks = ChunkText(fullText, chunkSizeWords, overlapWords);
        for (int idx = 0; idx < chunks.Count; idx++)
        {
            var cleanP = chunks[idx].Trim();
            if (string.IsNullOrWhiteSpace(cleanP)) continue;

            var terms = Tokenize(cleanP);
            if (terms.Count == 0) continue;

            var tf = new Dictionary<string, int>();
            foreach (var term in terms)
            {
                tf[term] = tf.TryGetValue(term, out int val) ? val + 1 : 1;
            }

            built.Add(new CachedChunk
            {
                SourceFileName = doc.FileName,
                LocationLabel = $"Chunk {idx + 1}",
                Text = cleanP,
                TermFrequencies = tf
            });
        }

        lock (_chunkCacheLock)
        {
            if (!_chunkCache.ContainsKey(cacheKey))
            {
                while (_chunkCache.Count >= MaxCachedDocumentEntries && _chunkCacheOrder.First != null)
                {
                    var oldest = _chunkCacheOrder.First.Value;
                    _chunkCacheOrder.RemoveFirst();
                    _chunkCache.Remove(oldest);
                }
                _chunkCacheOrder.AddLast(cacheKey);
            }
            _chunkCache[cacheKey] = built;
        }

        return built;
    }

    private static string ComputeContentHashPrefix(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash, 0, 8);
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

        // 1. Gather all cached/tokenized chunks across all attached documents
        var scoredChunks = new List<ScoredChunk>();
        foreach (var doc in docList)
        {
            string fullText = await GetDocumentTextAsync(doc).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(fullText)) continue;

            foreach (var chunk in GetOrBuildDocumentChunks(doc, fullText, chunkSizeWords, overlapWords))
            {
                scoredChunks.Add(new ScoredChunk { Chunk = chunk });
            }
        }

        int n = scoredChunks.Count;
        if (n == 0)
        {
            return (string.Empty, new List<RagSnippet>());
        }

        // 2. Compute Document Frequencies (DF)
        var df = new Dictionary<string, int>();
        foreach (var sc in scoredChunks)
        {
            foreach (var term in sc.Chunk.TermFrequencies.Keys)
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

        // 5. Score chunks using Cosine Similarity
        foreach (var sc in scoredChunks)
        {
            double dotProduct = 0;
            double docNormSquared = 0;

            foreach (var kvp in sc.Chunk.TermFrequencies)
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
                sc.Score = dotProduct / (queryNorm * docNorm);
            }
            else
            {
                sc.Score = 0;
            }
        }

        // 6. Rank chunks by score and take top ones within maxCharacters limit
        var rankedParagraphs = scoredChunks
            .Where(p => p.Score > 0.01)
            .OrderByDescending(p => p.Score)
            .ToList();

        if (rankedParagraphs.Count == 0)
        {
            return await HandleFallbackAsync(prompt, docList, maxCharacters).ConfigureAwait(false);
        }

        var snippets = rankedParagraphs.Select(p => new RagSnippet
        {
            SourceFileName = p.Chunk.SourceFileName,
            LocationLabel = p.Chunk.LocationLabel,
            Text = p.Chunk.Text,
            Score = p.Score
        }).ToList();

        var sb = new StringBuilder();
        foreach (var p in rankedParagraphs)
        {
            string location = string.IsNullOrEmpty(p.Chunk.LocationLabel) ? string.Empty : $" [{p.Chunk.LocationLabel}]";
            if (sb.Length + p.Chunk.Text.Length > maxCharacters)
            {
                if (sb.Length == 0)
                {
                    string truncated = p.Chunk.Text.Length > maxCharacters
                        ? p.Chunk.Text.Substring(0, maxCharacters) + "..."
                        : p.Chunk.Text;
                    sb.AppendLine($"--- Snippet from {p.Chunk.SourceFileName}{location} (Relevance: {p.Score:F2}) ---");
                    sb.AppendLine(truncated);
                    sb.AppendLine();
                }
                break;
            }

            sb.AppendLine($"--- Snippet from {p.Chunk.SourceFileName}{location} (Relevance: {p.Score:F2}) ---");
            sb.AppendLine(p.Chunk.Text);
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
            foreach (var doc in docList)
            {
                string fullText = await GetDocumentTextAsync(doc).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fullText))
                {
                    string fallbackText = fullText.Length > maxCharacters ? fullText.Substring(0, maxCharacters) + "..." : fullText;
                    var snippets = new List<RagSnippet>
                    {
                        new RagSnippet
                        {
                            SourceFileName = doc.FileName,
                            LocationLabel = "Excerpt",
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
