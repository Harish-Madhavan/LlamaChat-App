using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class AnalyticsService : IAnalyticsService
{
    public const int MaxAnalyticsEntries = 5000;
    private readonly ILogger<AnalyticsService> _logger;
    private readonly IAppPaths _appPaths;
    private readonly object _sync = new();
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly List<GenerationMetricEntry> _analyticsLogs = new List<GenerationMetricEntry>();

    public IReadOnlyList<GenerationMetricEntry> AnalyticsLogs
    {
        get { lock (_sync) { return _analyticsLogs.ToList(); } }
    }
    public IEnumerable<GenerationMetricEntry> RecentAnalyticsLogs
    {
        get { lock (_sync) { return _analyticsLogs.AsEnumerable().Reverse().ToList(); } }
    }

    public int LifetimeTotalTokens { get { lock (_sync) { return _analyticsLogs.Sum(e => e.TokenCount); } } }
    public double LifetimeTotalSeconds { get { lock (_sync) { return _analyticsLogs.Sum(e => e.ElapsedSeconds); } } }
    public double LifetimeAverageTps => LifetimeTotalSeconds > 0 ? LifetimeTotalTokens / LifetimeTotalSeconds : 0;
    public double LifetimeMaxTps { get { lock (_sync) { return _analyticsLogs.Count > 0 ? _analyticsLogs.Max(e => e.TokensPerSecond) : 0; } } }
    public int LifetimeTotalRuns { get { lock (_sync) { return _analyticsLogs.Count; } } }

    public AnalyticsService(ILogger<AnalyticsService> logger, IAppPaths? appPaths = null)
    {
        _logger = logger;
        _appPaths = appPaths ?? new AppPaths();
    }

    public async Task LoadAnalyticsAsync(string? customPath = null)
    {
        string path = customPath ?? _appPaths.AnalyticsFilePath;
        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            if (File.Exists(path))
            {
                var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                var logs = JsonSerializer.Deserialize<List<GenerationMetricEntry>>(json);
                if (logs != null)
                {
                    lock (_sync)
                    {
                        _analyticsLogs.Clear();
                        if (logs.Count > MaxAnalyticsEntries)
                        {
                            _analyticsLogs.AddRange(logs.Skip(logs.Count - MaxAnalyticsEntries));
                        }
                        else
                        {
                            _analyticsLogs.AddRange(logs);
                        }
                    }
                    _logger.LogInformation("Loaded {Count} analytics logs from {Path}", _analyticsLogs.Count, path);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load analytics logs from {Path}", path);
            AtomicFileHelper.BackupCorruptFile(path, _logger);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task SaveAnalyticsAsync(string? customPath = null)
    {
        string path = customPath ?? _appPaths.AnalyticsFilePath;
        await _ioGate.WaitAsync().ConfigureAwait(false);
        try
        {
            List<GenerationMetricEntry> snapshot;
            lock (_sync) { snapshot = _analyticsLogs.ToList(); }
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            await AtomicFileHelper.WriteAllTextAtomicAsync(path, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save analytics logs to {Path}", path);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public void LogGenerationMetric(string modelName, int tokenCount, double elapsedSeconds, double tokensPerSecond)
    {
        var entry = new GenerationMetricEntry
        {
            Timestamp = DateTime.Now,
            ModelName = modelName,
            TokenCount = tokenCount,
            ElapsedSeconds = elapsedSeconds,
            TokensPerSecond = tokensPerSecond
        };

        lock (_sync)
        {
            _analyticsLogs.Add(entry);
            if (_analyticsLogs.Count > MaxAnalyticsEntries)
            {
                _analyticsLogs.RemoveRange(0, _analyticsLogs.Count - MaxAnalyticsEntries);
            }
        }
        _ = SaveAnalyticsAsync();
    }

    public void ClearLogs(string? customPath = null)
    {
        string path = customPath ?? _appPaths.AnalyticsFilePath;
        lock (_sync) { _analyticsLogs.Clear(); }
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete analytics file at {Path}", path);
        }
    }
}
