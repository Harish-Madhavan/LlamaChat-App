using LlamaChatApp.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LlamaChatApp.Tests;

public class ThemeServiceTests
{
    [Fact]
    public void ApplyTheme_UnknownTheme_KeepsCurrentTheme()
    {
        var service = new ThemeService(NullLogger<ThemeService>.Instance);

        service.ApplyTheme("Blue");

        Assert.Equal("Dark", service.CurrentTheme);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ApplyTheme_NullOrBlank_DoesNotThrowAndKeepsTheme(string? theme)
    {
        var service = new ThemeService(NullLogger<ThemeService>.Instance);

        var ex = Record.Exception(() => service.ApplyTheme(theme!));

        Assert.Null(ex);
        Assert.Equal("Dark", service.CurrentTheme);
    }
}
