using DeskPal.Client.Core.Ui;
using DeskPal.Client.Services;

namespace DeskPal.Tests.Ui;

public sealed class ServerAddressTests
{
    [Theory]
    [InlineData("example.com:8443", "https://example.com:8443")]
    [InlineData("http://localhost:5180/", "http://localhost:5180")]
    [InlineData("  https://deskpal.example.com/deskpal/  ", "https://deskpal.example.com/deskpal")]
    [InlineData("192.168.1.20:5180", "https://192.168.1.20:5180")]
    [InlineData("HTTP://LocalHost:5180", "http://localhost:5180")]
    public void Normalizes_addresses(string input, string expected) => Assert.Equal(expected, ServerAddress.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("ftp://x")]
    [InlineData("https://")]
    [InlineData("https://a b.com")]
    [InlineData("https://x.com/?a=1")]
    [InlineData("https://user:pw@x.com")]
    public void Rejects_unusable_addresses(string? input) => Assert.Null(ServerAddress.Normalize(input));

    [Theory]
    [InlineData("https://deskpal.hafuhafu.cn:36443", "deskpal.hafuhafu.cn:36443")]
    [InlineData("http://192.168.1.20:5180", "http://192.168.1.20:5180")]
    [InlineData("https://deskpal.example.com/deskpal/", "deskpal.example.com/deskpal")]
    public void Shows_addresses_without_https(string url, string shown) => Assert.Equal(shown, ServerAddress.Shown(url));

    [Fact]
    public void New_settings_have_no_server()
    {
        Assert.Equal("", new AppSettings().ServerUrl);
    }

    [Fact]
    public void Upgraded_settings_keep_their_server()
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("""{"serverUrl":"https://deskpal.hafuhafu.cn:36443"}""", DeskPal.Shared.DeskPalJson.Options)!;
        Assert.Equal("https://deskpal.hafuhafu.cn:36443", settings.ServerUrl);
    }
}
