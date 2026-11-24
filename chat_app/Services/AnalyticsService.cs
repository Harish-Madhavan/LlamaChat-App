using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public class AnalyticsService : IAnalyticsService
{
    private readonly ILogger<AnalyticsService> _logger;
    private readonly object _sync = new();
    private readonly List<GenerationMetricEntry> _analyticsLogs = new List<GenerationMetricEntry>();
    private const string DefaultAnalyticsPath = "Data/analytics.json";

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

    public AnalyticsService(ILogger<AnalyticsService> logger)
    {
        _logger = logger;
    }

    public async Task LoadAnalyticsAsync(string? customPath = null)
    {
        string path = customPath ?? DefaultAnalyticsPath;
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
                        _analyticsLogs.AddRange(logs);
                    }
                    _logger.LogInformation("Loaded {Count} analytics logs from {Path}", logs.Count, path);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load analytics logs from {Path}", path);
        }
    }

    public async Task SaveAnalyticsAsync(string? customPath = null)
    {
        string path = customPath ?? DefaultAnalyticsPath;
        List<GenerationMetricEntry> snapshot;
        lock (_sync) { snapshot = _analyticsLogs.ToList(); }
        try
        {
            var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
            await AtomicFileHelper.WriteAllTextAtomicAsync(path, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save analytics logs to {Path}", path);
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

        lock (_sync) { _analyticsLogs.Add(entry); }
        _ = SaveAnalyticsAsync();
    }

    public void ClearLogs(string? customPath = null)
    {
        string path = customPath ?? DefaultAnalyticsPath;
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
