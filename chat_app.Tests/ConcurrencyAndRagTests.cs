using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using LlamaChatApp.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class ConcurrencyAndRagTests : IDisposable
{
    private readonly string _tempDir;

    public ConcurrencyAndRagTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LlamaChatTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public async Task SettingsService_ConcurrentSaves_SerializeCleanly()
    {
        var paths = new AppPaths(_tempDir);
        var service = new SettingsService(NullLogger<SettingsService>.Instance, paths);

        var tasks = Enumerable.Range(0, 10).Select(i =>
        {
            var settings = new AppSettings { MaxTokens = 100 + i };
            return service.SaveSettingsAsync(settings);
        });

        await Task.WhenAll(tasks);

        var loaded = await service.LoadSettingsAsync();
        Assert.InRange(loaded.MaxTokens, 100, 109);
    }

    [Fact]
    public async Task AnalyticsService_ConcurrentSaves_SerializeCleanly()
    {
        var paths = new AppPaths(_tempDir);
        var service = new AnalyticsService(NullLogger<AnalyticsService>.Instance, paths);

        for (int i = 0; i < 5; i++)
        {
            service.LogGenerationMetric($"model-{i}", 50 + i, 1.0, 50.0);
        }

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.SaveAnalyticsAsync()));

        var reloaded = new AnalyticsService(NullLogger<AnalyticsService>.Instance, paths);
        await reloaded.LoadAnalyticsAsync();
        Assert.Equal(5, reloaded.LifetimeTotalRuns);
    }

    [Fact]
    public async Task RagService_RepeatedQueries_UseChunkCacheAndReturnConsistentResults()
    {
        var pdfMock = new Mock<IPdfService>();
        var paths = new AppPaths(_tempDir);
        var ragService = new RagService(pdfMock.Object, NullLogger<RagService>.Instance, paths);

        var docs = new[]
        {
            new AttachedDocument
            {
                FileName = "notes.md",
                ExtractedText = "Quantum entanglement links particles across distance. Classical mechanics describes macroscopic motion."
            }
        };

        var (ctx1, snippets1) = await ragService.RetrieveRelevantContextAsync("quantum entanglement", docs);
        var (ctx2, snippets2) = await ragService.RetrieveRelevantContextAsync("quantum entanglement", docs);

        Assert.NotEmpty(ctx1);
        Assert.Equal(ctx1, ctx2);
        Assert.Equal(snippets1.Count, snippets2.Count);
        Assert.Equal(snippets1[0].Score, snippets2[0].Score, precision: 6);
    }

    [Fact]
    public void MainViewModel_LoadingModelState_DoesNotEnableStopGeneration()
    {
        var llamaMock = new Mock<ILLamaService>();
        var pdfMock = new Mock<IPdfService>();
        var dialogMock = new Mock<IDialogService>();
        var ragMock = new Mock<IRagService>();
        var settingsMock = new Mock<ISettingsService>();
        var storageMock = new Mock<IConversationStorageService>();
        var analyticsMock = new Mock<IAnalyticsService>();
        var speechMock = new Mock<ISpeechService>();
        var themeMock = new Mock<IThemeService>();

        settingsMock.Setup(s => s.CurrentSettings).Returns(new AppSettings());

        var vm = new MainViewModel(
            llamaMock.Object, pdfMock.Object, dialogMock.Object, ragMock.Object,
            settingsMock.Object, storageMock.Object, analyticsMock.Object,
            speechMock.Object, themeMock.Object);

        vm.LoadingState = AppLoadingState.LoadingModel;

        Assert.True(vm.IsBusy);
        Assert.False(vm.IsGenerating);
        Assert.False(vm.StopGenerationCommand.CanExecute(null));
        Assert.False(vm.LoadModelCommand.CanExecute(null));
    }

    [Fact]
    public async Task MainViewModel_RegenerateWithRagContext_RestoresContextOnlyOnce()
    {
        var llamaMock = new Mock<ILLamaService>();
        var pdfMock = new Mock<IPdfService>();
        var dialogMock = new Mock<IDialogService>();
        var ragMock = new Mock<IRagService>();
        var settingsMock = new Mock<ISettingsService>();
        var storageMock = new Mock<IConversationStorageService>();
        var analyticsMock = new Mock<IAnalyticsService>();
        var speechMock = new Mock<ISpeechService>();
        var themeMock = new Mock<IThemeService>();

        settingsMock.Setup(s => s.CurrentSettings).Returns(new AppSettings());
        llamaMock.Setup(l => l.IsModelLoaded).Returns(true);
        llamaMock.Setup(l => l.ContextSize).Returns(512);
        ragMock.Setup(r => r.RetrieveRelevantContextAsync(
                It.IsAny<string>(), It.IsAny<IEnumerable<AttachedDocument>>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync(("Relevant snippet", new List<RagSnippet>
            {
                new RagSnippet { SourceFileName = "doc.txt", Text = "Relevant snippet", Score = 0.9 }
            }));
        llamaMock.Setup(l => l.GenerateResponseWithMetricsAsync(
                It.IsAny<string>(), It.IsAny<LLama.Common.InferenceParams>(),
                It.IsAny<CancellationToken>()))
            .Returns(System.Linq.AsyncEnumerable.Empty<(string, GenerationMetrics)>());

        var vm = new MainViewModel(
            llamaMock.Object, pdfMock.Object, dialogMock.Object, ragMock.Object,
            settingsMock.Object, storageMock.Object, analyticsMock.Object,
            speechMock.Object, themeMock.Object);

        vm.IsModelLoaded = true;
        var conv = vm.CurrentConversation!;
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "question" });
        var oldAnswer = new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = "old answer" };
        conv.Messages.Add(oldAnswer);

        await ((AsyncRelayCommand)vm.RegenerateResponseCommand).ExecuteAsync(oldAnswer);

        llamaMock.Verify(
            l => l.RestoreSession(It.IsAny<string>(), It.IsAny<IEnumerable<(string, string)>>()),
            Times.Once);
    }
}
