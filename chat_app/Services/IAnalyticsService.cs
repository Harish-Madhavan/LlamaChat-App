using System.Collections.Generic;
using System.Threading.Tasks;

namespace LlamaChatApp.Services;

public interface IAnalyticsService
{
    IReadOnlyList<GenerationMetricEntry> AnalyticsLogs { get; }
    IEnumerable<GenerationMetricEntry> RecentAnalyticsLogs { get; }
    int LifetimeTotalTokens { get; }
    double LifetimeTotalSeconds { get; }
    double LifetimeAverageTps { get; }
    double LifetimeMaxTps { get; }
    int LifetimeTotalRuns { get; }

    Task LoadAnalyticsAsync(string? customPath = null);
    Task SaveAnalyticsAsync(string? customPath = null);
    void LogGenerationMetric(string modelName, int tokenCount, double elapsedSeconds, double tokensPerSecond);
    void ClearLogs(string? customPath = null);
}
