using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class AnalyticsServiceTests
{
    [Fact]
    public void LogGenerationMetric_AccumulatesTotalsAccurately()
    {
        var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance);

        service.LogGenerationMetric("Llama-3-8B.gguf", 100, 5.0, 20.0);
        service.LogGenerationMetric("Llama-3-8B.gguf", 200, 10.0, 20.0);

        Assert.Equal(2, service.LifetimeTotalRuns);
        Assert.Equal(300, service.LifetimeTotalTokens);
        Assert.Equal(15.0, service.LifetimeTotalSeconds);
        Assert.Equal(20.0, service.LifetimeAverageTps);
        Assert.Equal(20.0, service.LifetimeMaxTps);
    }

    [Fact]
    public async Task SaveAndLoadAnalyticsAsync_PersistsCorrectly()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"analytics_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance);
            service.LogGenerationMetric("Mistral-7B.gguf", 150, 6.0, 25.0);
            await service.SaveAnalyticsAsync(tempPath);

            var service2 = new AnalyticsService(NullLogger<AnalyticsService>.Instance);
            await service2.LoadAnalyticsAsync(tempPath);

            Assert.Equal(1, service2.LifetimeTotalRuns);
            Assert.Equal(150, service2.LifetimeTotalTokens);
            Assert.Equal(25.0, service2.LifetimeMaxTps);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void ClearLogs_ResetsComputedMetrics()
    {
        var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance);
        service.LogGenerationMetric("Llama-3-8B.gguf", 100, 5.0, 20.0);
        Assert.Equal(1, service.LifetimeTotalRuns);

        service.ClearLogs();

        Assert.Equal(0, service.LifetimeTotalRuns);
        Assert.Equal(0, service.LifetimeTotalTokens);
        Assert.Equal(0.0, service.LifetimeAverageTps);
    }

    [Fact]
    public void LogGenerationMetric_IsThreadSafe_UnderConcurrentWrites()
    {
        var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance);
        const int writers = 4;
        const int perWriter = 10;

        System.Threading.Tasks.Parallel.For(0, writers, _ =>
        {
            for (int i = 0; i < perWriter; i++)
            {
                service.LogGenerationMetric("model.gguf", 10, 1.0, 10.0);
            }
        });

        Assert.Equal(writers * perWriter, service.LifetimeTotalRuns);
        Assert.Equal(writers * perWriter * 10, service.LifetimeTotalTokens);
    }
}
