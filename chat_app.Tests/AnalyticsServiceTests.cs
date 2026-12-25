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

    [Fact]
    public async Task LoadAnalyticsAsync_CorruptFile_BacksUpAndStartsEmpty()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"analytics_corrupt_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempPath, "{{{ broken json");
            var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance);

            await service.LoadAnalyticsAsync(tempPath);

            Assert.Equal(0, service.LifetimeTotalRuns);
            Assert.False(File.Exists(tempPath));
            Assert.Single(Directory.GetFiles(Path.GetTempPath(), $"{Path.GetFileName(tempPath)}.corrupt-*.bak"));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            foreach (var bak in Directory.GetFiles(Path.GetTempPath(), $"{Path.GetFileName(tempPath)}.corrupt-*.bak"))
            {
                File.Delete(bak);
            }
        }
    }

    [Fact]
    public async Task LoadAnalyticsAsync_EnforcesRetentionCap()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"analytics_cap_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var paths = new AppPaths(tempDir);
            var entries = new System.Collections.Generic.List<GenerationMetricEntry>();
            for (int i = 0; i < AnalyticsService.MaxAnalyticsEntries + 25; i++)
            {
                entries.Add(new GenerationMetricEntry { ModelName = $"m-{i}", TokenCount = 1, ElapsedSeconds = 1, TokensPerSecond = 1 });
            }
            await File.WriteAllTextAsync(paths.AnalyticsFilePath, System.Text.Json.JsonSerializer.Serialize(entries));

            var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance, paths);
            await service.LoadAnalyticsAsync();

            Assert.Equal(AnalyticsService.MaxAnalyticsEntries, service.LifetimeTotalRuns);
            Assert.Equal("m-25", service.AnalyticsLogs[0].ModelName);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
