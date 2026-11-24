using LLama;
using LLama.Common;
using LLama.Sampling;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class LlamaService : ILLamaService
{
    private readonly ILogger<LlamaService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly Dictionary<string, int> _tokenCountCache = new(StringComparer.Ordinal);
    private const int MaxTokenCountCacheEntries = 1000;
    private LLamaWeights? _model;
    private LLamaContext? _context;
    private ChatSession? _session;
    private string _modelPath = string.Empty;
    private ModelParams? _modelParams;
    private bool _disposed;

    public bool IsModelLoaded { get { lock (_stateLock) { return _model != null; } } }
    public string ModelName { get { lock (_stateLock) { return !string.IsNullOrEmpty(_modelPath) ? Path.GetFileName(_modelPath) : "No Model Loaded"; } } }
    public string ModelPath { get { lock (_stateLock) { return _modelPath; } } }
    public int ContextSize { get { lock (_stateLock) { return _context != null ? (int)_context.ContextSize : 0; } } }

    public LlamaService(ILogger<LlamaService> logger)
    {
        _logger = logger;
    }

    public async Task LoadModelAsync(string modelPath, ModelParams parameters)
    {
        if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
        {
            _logger.LogError("Model file not found at {Path}", modelPath);
            throw new FileNotFoundException("Model file not found", modelPath);
        }

        _logger.LogInformation("Loading model from {Path} with context size {ContextSize} and {GpuLayers} GPU layers", 
            modelPath, parameters.ContextSize, parameters.GpuLayerCount);

        var sw = Stopwatch.StartNew();
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                lock (_stateLock)
                {
                    UnloadModelLocked();
                    _modelParams = parameters;
                    _model = LLamaWeights.LoadFromFile(parameters);
                    _modelPath = modelPath;
                    _context = _model.CreateContext(parameters);
                }
            }).ConfigureAwait(false);
            sw.Stop();
            _logger.LogInformation("Model loaded successfully in {Elapsed}ms", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load model from {Path}", modelPath);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void UnloadModel()
    {
        _gate.Wait();
        try
        {
            lock (_stateLock)
            {
                UnloadModelLocked();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void UnloadModelLocked()
    {
        bool hadModel = _model != null;
        if (hadModel)
        {
            _logger.LogInformation("Unloading model {ModelName}", ModelName);
        }
        _context?.Dispose();
        _context = null;
        _model?.Dispose();
        _model = null;
        _session = null;
        _modelPath = string.Empty;
        _modelParams = null;
        _tokenCountCache.Clear();

        // Only pay for a full GC when native weights were actually mapped.
        // Callers on the UI thread should prefer Task.Run(UnloadModel) for large models.
        if (hadModel)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    public void InitializeSession(string systemPrompt)
    {
        _gate.Wait();
        try
        {
            lock (_stateLock)
            {
                if (_model == null || _context == null) throw new InvalidOperationException("Model or Context not loaded.");

                _logger.LogDebug("Initializing new session with system prompt");
                var executor = new InteractiveExecutor(_context);
                var history = new ChatHistory();
                if (!string.IsNullOrEmpty(systemPrompt))
                {
                    history.AddMessage(AuthorRole.System, systemPrompt);
                }
                _session = new ChatSession(executor, history);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void RestoreSession(string systemPrompt, IEnumerable<(string Author, string Text)> historyMessages)
    {
        // Materialize once so we don't enumerate user state while holding the gate.
        var historySnapshot = historyMessages?.ToList() ?? new List<(string Author, string Text)>();

        _gate.Wait();
        try
        {
            lock (_stateLock)
            {
                if (_model == null || _modelParams == null) throw new InvalidOperationException("Model not loaded.");

                _logger.LogDebug("Restoring session with {Count} history messages", historySnapshot.Count);
                var sw = Stopwatch.StartNew();

                _context?.Dispose();
                _context = _model.CreateContext(_modelParams);

                var executor = new InteractiveExecutor(_context);
                var history = new ChatHistory();

                if (!string.IsNullOrEmpty(systemPrompt))
                {
                    history.AddMessage(AuthorRole.System, systemPrompt);
                }

                foreach (var msg in historySnapshot)
                {
                    if (msg.Author == "User")
                        history.AddMessage(AuthorRole.User, msg.Text);
                    else if (msg.Author == "Assistant")
                        history.AddMessage(AuthorRole.Assistant, msg.Text);
                    else if (msg.Author == "System" || msg.Author == "Error")
                        history.AddMessage(AuthorRole.System, msg.Text);
                }

                _session = new ChatSession(executor, history);
                sw.Stop();
                _logger.LogDebug("Session restored in {Elapsed}ms", sw.ElapsedMilliseconds);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<string> GenerateResponseAsync(string prompt, InferenceParams inferenceParams, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var (text, _) in GenerateResponseWithMetricsAsync(prompt, inferenceParams, cancellationToken))
        {
            yield return text;
        }
    }

    public async IAsyncEnumerable<(string Text, GenerationMetrics Metrics)> GenerateResponseWithMetricsAsync(string prompt, InferenceParams inferenceParams, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ChatSession? sessionSnapshot;
        lock (_stateLock)
        {
            sessionSnapshot = _session;
        }
        if (sessionSnapshot == null) throw new InvalidOperationException("Session not initialized.");

        // Serialize generations against Load/Restore/Unload so native context
        // is never disposed or replaced mid-stream.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-snapshot under the gate: a restore may have replaced the session
            // while we were waiting.
            lock (_stateLock)
            {
                sessionSnapshot = _session;
            }
            if (sessionSnapshot == null) throw new InvalidOperationException("Session not initialized.");

            _logger.LogInformation("Starting generation for prompt: {PromptPreview}...", prompt.Length > 50 ? prompt[..50] : prompt);

            var userMessage = new ChatHistory.Message(AuthorRole.User, prompt);
            var metrics = new GenerationMetrics();
            var sw = Stopwatch.StartNew();
            int tokenCount = 0;

            await foreach (var text in sessionSnapshot.ChatAsync(userMessage, inferenceParams, cancellationToken).ConfigureAwait(false))
            {
                tokenCount++;
                metrics.TokenCount = tokenCount;
                metrics.ElapsedTime = sw.Elapsed;

                if (sw.Elapsed.TotalSeconds > 0)
                {
                    metrics.TokensPerSecond = tokenCount / sw.Elapsed.TotalSeconds;
                }

                yield return (text, metrics);
            }

            sw.Stop();
            _logger.LogInformation("Generation completed: {TokenCount} tokens in {Elapsed}s ({TPS:F2} t/s)",
                tokenCount, sw.Elapsed.TotalSeconds, metrics.TokensPerSecond);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void SaveState(string filePath)
    {
        LLamaContext? contextSnapshot;
        lock (_stateLock)
        {
            contextSnapshot = _context;
        }
        if (contextSnapshot == null) throw new InvalidOperationException("Context not initialized.");
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _logger.LogInformation("Saving KV cache to {FilePath}", filePath);
        contextSnapshot.SaveState(filePath);
    }

    public void LoadState(string filePath, string systemPrompt, IEnumerable<(string Author, string Text)> historyMessages)
    {
        var historySnapshot = historyMessages?.ToList() ?? new List<(string Author, string Text)>();
        _gate.Wait();
        try
        {
            lock (_stateLock)
            {
                if (_context == null) throw new InvalidOperationException("Context not initialized.");
                if (!File.Exists(filePath)) throw new FileNotFoundException("State file not found.", filePath);
                _logger.LogInformation("Loading KV cache from {FilePath}", filePath);
                _context.LoadState(filePath);

                // Re-initialize session with existing context, executor, and history
                var executor = new InteractiveExecutor(_context);
                var history = new ChatHistory();

                if (!string.IsNullOrEmpty(systemPrompt))
                {
                    history.AddMessage(AuthorRole.System, systemPrompt);
                }

                foreach (var msg in historySnapshot)
                {
                    if (msg.Author == "User")
                        history.AddMessage(AuthorRole.User, msg.Text);
                    else if (msg.Author == "Assistant")
                        history.AddMessage(AuthorRole.Assistant, msg.Text);
                    else if (msg.Author == "System" || msg.Author == "Error")
                        history.AddMessage(AuthorRole.System, msg.Text);
                }

                _session = new ChatSession(executor, history);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public int CountTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        LLamaContext? contextSnapshot;
        lock (_stateLock)
        {
            if (_tokenCountCache.TryGetValue(text, out int cached)) return cached;
            contextSnapshot = _context;
        }
        if (contextSnapshot == null) return 0;
        int count;
        try
        {
            count = contextSnapshot.Tokenize(text).Length;
        }
        catch (Exception ex) when (ex is ObjectDisposedException || ex is InvalidOperationException)
        {
            // Context was replaced/disposed concurrently; fall back to estimation.
            return text.Length / 4;
        }
        catch
        {
            // Fallback to rough estimation (approx 4 chars per token)
            return text.Length / 4;
        }
        lock (_stateLock)
        {
            // Same-model contexts share a tokenizer, so entries survive restores;
            // only model load/unload (see UnloadModelLocked) invalidates them.
            if (_tokenCountCache.Count >= MaxTokenCountCacheEntries) _tokenCountCache.Clear();
            _tokenCountCache[text] = count;
        }
        return count;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            try
            {
                _gate.Wait();
                try
                {
                    lock (_stateLock)
                    {
                        UnloadModelLocked();
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error during LlamaService dispose");
            }
            _gate.Dispose();
        }
        _disposed = true;
    }
}
