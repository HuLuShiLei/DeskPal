using System.Net;
using System.Net.Http.Json;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace DeskPal.Tests.Server;

public sealed class ServerInfoTests : IClassFixture<ServerInfoTests.ServerFactory>
{
    private readonly ServerFactory _factory;

    public ServerInfoTests(ServerFactory factory) => _factory = factory;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Server_info_is_anonymous_and_follows_the_invite_switch(bool requireInvite)
    {
        var http = _factory.WithWebHostBuilder(b => b.UseSetting("Auth:RequireSignupInvite", requireInvite ? "true" : "false")).CreateClient();

        using var response = await http.GetAsync(ServerInfoDto.Path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var info = await response.Content.ReadFromJsonAsync<ServerInfoDto>(DeskPalJson.Options);
        Assert.Equal(new ServerInfoDto(ServerInfoDto.ProductName, requireInvite), info);
    }

    public sealed class ServerFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"deskpal-test-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            File.Delete(_dbPath);
        }
    }
}
