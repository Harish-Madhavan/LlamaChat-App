using LlamaChatApp;
using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace LlamaChatApp.Tests;

public class SettingsServiceTests
{
    [Fact]
    public void AddCustomPreset_AddsValidPreset()
    {
        var service = new SettingsService(NullLogger<SettingsService>.Instance);
        bool added = service.AddCustomPreset("Code Auditor", "You are a senior security code auditor.");

        Assert.True(added);
        Assert.True(service.CurrentSettings.CustomSystemPrompts.ContainsKey("Code Auditor"));
        Assert.Equal("You are a senior security code auditor.", service.CurrentSettings.CustomSystemPrompts["Code Auditor"]);
    }

    [Fact]
    public void AddCustomPreset_RejectsDefaultPresetOverride()
    {
        var service = new SettingsService(NullLogger<SettingsService>.Instance);
        bool added = service.AddCustomPreset("Default Assistant", "New prompt");

        Assert.False(added);
    }

    [Fact]
    public void DeleteCustomPreset_DeletesCustomOnly()
    {
        var service = new SettingsService(NullLogger<SettingsService>.Instance);
        service.AddCustomPreset("My Custom Prompt", "Custom text");

        bool deleted = service.DeleteCustomPreset("My Custom Prompt");
        Assert.True(deleted);
        Assert.False(service.CurrentSettings.CustomSystemPrompts.ContainsKey("My Custom Prompt"));

        bool deletedDefault = service.DeleteCustomPreset("Default Assistant");
        Assert.False(deletedDefault);
    }

    [Fact]
    public async Task SaveAndLoadSettingsAsync_PersistsThemeAndParameters()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new SettingsService(NullLogger<SettingsService>.Instance);
            var settings = new AppSettings
            {
                Temperature = 0.85,
                TopP = 0.95,
                MaxTokens = 512,
                Theme = "Light"
            };

            await service.SaveSettingsAsync(settings, tempPath);

            var service2 = new SettingsService(NullLogger<SettingsService>.Instance);
            var loaded = await service2.LoadSettingsAsync(tempPath);

            Assert.Equal(0.85, loaded.Temperature);
            Assert.Equal(0.95, loaded.TopP);
            Assert.Equal(512, loaded.MaxTokens);
            Assert.Equal("Light", loaded.Theme);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task LoadSettingsAsync_NormalizesOutOfRangeValues()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(tempPath,
                """{"Temperature":-5,"TopP":99,"MaxTokens":-10,"GpuLayerCount":-3,"ContextSize":0,"SystemPrompt":"","Theme":"Blue","RagChunkSize":5,"RagOverlap":50,"SpeechRate":99}""");

            var service = new SettingsService(NullLogger<SettingsService>.Instance);
            var loaded = await service.LoadSettingsAsync(tempPath);

            Assert.Equal(0.0, loaded.Temperature);
            Assert.Equal(1.0, loaded.TopP);
            Assert.Equal(AppConstants.DEFAULT_MAX_TOKENS, loaded.MaxTokens);
            Assert.Equal(AppConstants.DEFAULT_GPU_LAYERS, loaded.GpuLayerCount);
            Assert.Equal(AppConstants.DEFAULT_CONTEXT_SIZE, loaded.ContextSize);
            Assert.Equal(AppConstants.DEFAULT_SYSTEM_PROMPT, loaded.SystemPrompt);
            Assert.Equal("Dark", loaded.Theme);
            Assert.Equal(150, loaded.RagChunkSize);
            Assert.True(loaded.RagOverlap < loaded.RagChunkSize);
            Assert.Equal(10.0, loaded.SpeechRate);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task SaveSettingsAsync_NormalizesBeforePersisting()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var service = new SettingsService(NullLogger<SettingsService>.Instance);
            await service.SaveSettingsAsync(new AppSettings { Temperature = 5.0, ContextSize = -1 }, tempPath);

            var reloaded = await new SettingsService(NullLogger<SettingsService>.Instance).LoadSettingsAsync(tempPath);

            Assert.Equal(2.0, reloaded.Temperature);
            Assert.Equal(AppConstants.DEFAULT_CONTEXT_SIZE, reloaded.ContextSize);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void ResetToDefaults_PreservesThemeAndCustomPrompts()
    {
        var service = new SettingsService(NullLogger<SettingsService>.Instance);
        service.CurrentSettings.Theme = "Light";
        service.AddCustomPreset("Mine", "custom prompt");

        var reset = service.ResetToDefaults();

        Assert.Equal("Light", reset.Theme);
        Assert.True(reset.CustomSystemPrompts.ContainsKey("Mine"));
        Assert.Equal(0.7, reset.Temperature);
    }
}
