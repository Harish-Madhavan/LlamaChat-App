using LlamaChatApp;
using LlamaChatApp.Commands;
using LlamaChatApp.Services;
using LlamaChatApp.ViewModels;
using Moq;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class ConversationWorkflowTests
{
    private (MainViewModel vm, Mock<IDialogService> dialogMock, Mock<ILLamaService> llamaMock) CreateViewModel()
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
        settingsMock.Setup(s => s.LoadSettingsAsync(It.IsAny<string?>())).ReturnsAsync(new AppSettings());

        var vm = new MainViewModel(
            llamaMock.Object,
            pdfMock.Object,
            dialogMock.Object,
            ragMock.Object,
            settingsMock.Object,
            storageMock.Object,
            analyticsMock.Object,
            speechMock.Object,
            themeMock.Object
        );

        return (vm, dialogMock, llamaMock);
    }

    [Fact]
    public void CloneConversation_DuplicatesAllMessagesAndDocuments()
    {
        var (vm, _, _) = CreateViewModel();
        var conv = vm.CurrentConversation;
        Assert.NotNull(conv);

        conv.Title = "Source Discussion";
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "Step 1" });
        conv.AttachedDocuments.Add(new AttachedDocument { FileName = "Doc1.pdf", ExtractedText = "Content" });

        vm.CloneConversationCommand.Execute(conv);

        Assert.Equal(2, vm.Conversations.Count);
        var cloned = vm.CurrentConversation;
        Assert.NotNull(cloned);
        Assert.Equal("Source Discussion (Copy)", cloned.Title);
        Assert.Equal(conv.Messages.Count, cloned.Messages.Count);
        Assert.Single(cloned.AttachedDocuments);
        Assert.Equal("Doc1.pdf", cloned.AttachedDocuments[0].FileName);
    }

    [Fact]
    public void RenameConversation_UpdatesTitleWhenDialogReturnsValue()
    {
        var (vm, dialogMock, _) = CreateViewModel();
        var conv = vm.CurrentConversation;
        Assert.NotNull(conv);

        dialogMock.Setup(d => d.ShowPromptInputDialog("Rename Conversation", It.IsAny<string>()))
                  .Returns("My New Project Chat");

        vm.RenameConversationCommand.Execute(conv);

        Assert.Equal("My New Project Chat", conv.Title);
    }

    [Fact]
    public void UserInputTokenCount_ReturnsEstimatedCount()
    {
        var (vm, _, llamaMock) = CreateViewModel();
        llamaMock.Setup(l => l.IsModelLoaded).Returns(false);

        vm.UserInputText = "This is a prompt with approximately eight words";
        Assert.True(vm.UserInputTokenCount > 0);

        llamaMock.Setup(l => l.IsModelLoaded).Returns(true);
        llamaMock.Setup(l => l.CountTokens(It.IsAny<string>())).Returns(12);

        Assert.Equal(12, vm.UserInputTokenCount);
    }

    [Fact]
    public void UserInputTokenCount_CachesResultUntilTextChanges()
    {
        var (vm, _, llamaMock) = CreateViewModel();
        llamaMock.Setup(l => l.IsModelLoaded).Returns(true);
        llamaMock.Setup(l => l.CountTokens(It.IsAny<string>())).Returns(12);

        vm.UserInputText = "repeat after me";

        Assert.Equal(12, vm.UserInputTokenCount);
        Assert.Equal(12, vm.UserInputTokenCount);
        llamaMock.Verify(l => l.CountTokens("repeat after me"), Times.Once);

        vm.UserInputText = "something else";
        Assert.Equal(12, vm.UserInputTokenCount);
        llamaMock.Verify(l => l.CountTokens(It.IsAny<string>()), Times.Exactly(2));
    }

    [Fact]
    public void CloneConversation_DoesNotFabricateMetrics()
    {
        var (vm, _, _) = CreateViewModel();
        var conv = vm.CurrentConversation;
        Assert.NotNull(conv);

        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "Plain question" });
        var withMetrics = new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = "Answer" };
        withMetrics.Metrics = new GenerationMetrics { TokenCount = 10 };
        conv.Messages.Add(withMetrics);

        vm.CloneConversationCommand.Execute(conv);

        var cloned = vm.CurrentConversation;
        Assert.NotNull(cloned);
        var clonedUser = cloned.Messages.First(m => m.Author == AppConstants.ROLE_USER);
        Assert.False(clonedUser.HasMetrics);
        var clonedAssistant = cloned.Messages.First(m => m.Author == AppConstants.ROLE_ASSISTANT);
        Assert.True(clonedAssistant.HasMetrics);
        Assert.Equal(10, clonedAssistant.Metrics.TokenCount);
    }

    [Fact]
    public async Task RegenerateResponse_PreservesUserDraft()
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
            .ReturnsAsync((string.Empty, new List<RagSnippet>()));
        llamaMock.Setup(l => l.GenerateResponseWithMetricsAsync(
                It.IsAny<string>(), It.IsAny<LLama.Common.InferenceParams>(),
                It.IsAny<System.Threading.CancellationToken>()))
            .Returns(System.Linq.AsyncEnumerable.Empty<(string, GenerationMetrics)>());

        var vm = new MainViewModel(
            llamaMock.Object, pdfMock.Object, dialogMock.Object, ragMock.Object,
            settingsMock.Object, storageMock.Object, analyticsMock.Object,
            speechMock.Object, themeMock.Object);

        var conv = vm.CurrentConversation;
        Assert.NotNull(conv);
        vm.IsModelLoaded = true;
        conv.Messages.Add(new ChatMessage { Author = AppConstants.ROLE_USER, Text = "original question" });
        var oldAnswer = new ChatMessage { Author = AppConstants.ROLE_ASSISTANT, Text = "old answer" };
        conv.Messages.Add(oldAnswer);

        vm.UserInputText = "my unsent draft";

        await ((AsyncRelayCommand)vm.RegenerateResponseCommand).ExecuteAsync(oldAnswer);

        Assert.Equal("my unsent draft", vm.UserInputText);
        Assert.DoesNotContain(oldAnswer, conv.Messages);
    }

    [Fact]
    public void CloneConversation_ClonesOffloadEvenWhenExtractedTextIsEmpty()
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

        var conv = vm.CurrentConversation!;
        var doc = new AttachedDocument { Id = "source-doc-id", FileName = "loaded.pdf", ExtractedText = string.Empty };
        conv.AttachedDocuments.Add(doc);

        vm.CloneConversationCommand.Execute(conv);

        var cloned = vm.CurrentConversation!;
        Assert.Single(cloned.AttachedDocuments);
        var clonedDoc = cloned.AttachedDocuments[0];
        storageMock.Verify(s => s.CloneDocumentOffload("source-doc-id", clonedDoc.Id, null), Times.Once);
    }

    [Fact]
    public async Task ReloadModel_RejectsContextSizeBelowMinimum()
    {
        var (vm, dialogMock, llamaMock) = CreateViewModel();
        string tempModel = System.IO.Path.GetTempFileName();
        try
        {
            vm.InferenceSettings.Settings.LastModelPath = tempModel;
            vm.ContextSize = 64;

            await ((AsyncRelayCommand)vm.ReloadModelCommand).ExecuteAsync(null);

            dialogMock.Verify(d => d.ShowErrorDialog(It.Is<string>(m => m.Contains("128")), It.IsAny<string>()), Times.Once);
            llamaMock.Verify(l => l.LoadModelAsync(It.IsAny<string>(), It.IsAny<LLama.Common.ModelParams>()), Times.Never);
        }
        finally
        {
            if (System.IO.File.Exists(tempModel)) System.IO.File.Delete(tempModel);
        }
    }

    [Fact]
    public async Task ScheduleConversationSave_DebouncesRapidCalls()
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

        vm.ScheduleConversationSave(System.TimeSpan.FromMilliseconds(50));
        vm.ScheduleConversationSave(System.TimeSpan.FromMilliseconds(50));
        vm.ScheduleConversationSave(System.TimeSpan.FromMilliseconds(50));

        await Task.Delay(180);

        storageMock.Verify(s => s.SaveConversationsAsync(
            It.IsAny<IEnumerable<ChatConversation>>(), It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public async Task SaveAllBeforeCloseAsync_FlushesSettingsConversationsAndAnalytics()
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

        await vm.SaveAllBeforeCloseAsync();

        settingsMock.Verify(s => s.SaveSettingsAsync(It.IsAny<AppSettings>(), It.IsAny<string?>()), Times.Once);
        storageMock.Verify(s => s.SaveConversationsAsync(It.IsAny<IEnumerable<ChatConversation>>(), It.IsAny<string?>()), Times.Once);
        analyticsMock.Verify(a => a.SaveAnalyticsAsync(It.IsAny<string?>()), Times.Once);
    }
}
