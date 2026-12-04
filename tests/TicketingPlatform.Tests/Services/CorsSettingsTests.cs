using ticketing_platform.Services.Security;

namespace TicketingPlatform.Tests.Services;

public class CorsSettingsTests
{
    [Theory]
    [InlineData("https://app.example.com", "https://app.example.com")]
    [InlineData("https://App.Example.com/", "https://app.example.com")]
    [InlineData("https://app.example.com:443", "https://app.example.com")]
    [InlineData("http://localhost:5173", "http://localhost:5173")]
    public void Normalize_ReturnsTheOriginAsTheBrowserSendsIt(string origin, string expected)
    {
        Assert.Equal(expected, CorsSettings.Normalize(origin));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("null")]
    [InlineData("https://*.example.com")]
    [InlineData("https://app.example.com/path")]
    [InlineData("https://app.example.com?x=1")]
    [InlineData("https://user:pass@app.example.com")]
    [InlineData("ftp://app.example.com")]
    [InlineData("app.example.com")]
    [InlineData("")]
    public void Normalize_ReturnsNull_WhenItIsNotAnHttpOrigin(string origin)
    {
        Assert.Null(CorsSettings.Normalize(origin));
    }

    [Fact]
    public void IsValid_IsTrue_WithoutOrigins()
    {
        Assert.True(new CorsSettings().IsValid());
    }

    [Fact]
    public void IsValid_IsFalse_WhenAnyOriginIsInvalid()
    {
        var settings = new CorsSettings { AllowedOrigins = ["https://app.example.com", "*"] };

        Assert.False(settings.IsValid());
    }

    [Fact]
    public void Allows_MatchesTheNormalizedOrigin()
    {
        var settings = new CorsSettings { AllowedOrigins = ["https://App.Example.com/"] };

        Assert.True(settings.Allows("https://app.example.com"));
        Assert.False(settings.Allows("https://evil.example.com"));
        Assert.False(settings.Allows("http://app.example.com"));
    }
}
