using LlamaChatApp.Services;
using LlamaChatApp.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace LlamaChatApp.Tests;

public class InferenceProfileTests
{
    private MainViewModel CreateViewModel()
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

        return new MainViewModel(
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
    }

    [Fact]
    public void ApplyInferenceProfile_CodingAndTechnical_SetsLowTemperatureAndHighPrecision()
    {
        var vm = CreateViewModel();
        vm.ApplyInferenceProfile("Coding & Technical");

        Assert.Equal(0.2, vm.Temperature);
        Assert.Equal(0.8, vm.TopP);
        Assert.Equal(40, vm.TopK);
        Assert.Equal(1.15, vm.RepeatPenalty);
        Assert.Equal(0.0, vm.PresencePenalty);
    }

    [Fact]
    public void ApplyInferenceProfile_CreativeWriting_SetsHighTemperatureAndPenalties()
    {
        var vm = CreateViewModel();
        vm.ApplyInferenceProfile("Creative Writing");

        Assert.Equal(1.0, vm.Temperature);
        Assert.Equal(0.95, vm.TopP);
        Assert.Equal(50, vm.TopK);
        Assert.Equal(1.05, vm.RepeatPenalty);
        Assert.Equal(0.2, vm.PresencePenalty);
        Assert.Equal(0.1, vm.FrequencyPenalty);
    }

    [Fact]
    public void ApplyInferenceProfile_Deterministic_SetsZeroTemperature()
    {
        var vm = CreateViewModel();
        vm.ApplyInferenceProfile("Deterministic / Exact");

        Assert.Equal(0.0, vm.Temperature);
        Assert.Equal(0.1, vm.TopP);
        Assert.Equal(1, vm.TopK);
    }

    [Fact]
    public void ApplyInferenceProfile_UnknownName_IsNoOp()
    {
        var vm = CreateViewModel();
        vm.ApplyInferenceProfile("Balanced / Default");

        vm.ApplyInferenceProfile("No Such Profile");
        Assert.Equal(0.7, vm.Temperature);

        vm.ApplyInferenceProfile("Custom");
        Assert.Equal(0.7, vm.Temperature);
    }

    [Fact]
    public void InferenceProfiles_ExposedByConstants()
    {
        var expected = new[] { "Coding & Technical", "Balanced / Default", "Creative Writing", "Deterministic / Exact" };
        Assert.Equal(expected.OrderBy(k => k), LlamaChatApp.AppConstants.InferenceProfiles.Keys.OrderBy(k => k));
    }
}
