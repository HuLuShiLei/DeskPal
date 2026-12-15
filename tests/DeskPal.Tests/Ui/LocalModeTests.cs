using System.Net;
using System.Text;
using DeskPal.Client.Core.Localization;
using DeskPal.Client.Core.Ui;
using DeskPal.Client.Platform;
using DeskPal.Client.Services;
using DeskPal.Client.Ui;
using DeskPal.Shared.Api;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskPal.Tests.Ui;

/// <summary>Using DeskPal without signing in (local mode, 「未登录」 on the page): no server, its own records.</summary>
public sealed class LocalModeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("deskpal-local-").FullName;

    public LocalModeTests() => SecretProtection.Current = new PlainProtector();

    private SettingsStore Store => new(Path.Combine(_directory, "settings.json"));

    [Fact]
    public async Task Use_without_signing_in_switches_to_the_local_identity_without_any_request()
    {
        var accountId = Guid.NewGuid();
        var settings = new AppSettings
        {
            ServerUrl = "https://deskpal.example.com",
            UserId = accountId,
            UserName = "alice",
            PersonalSync = true,
            ShareUsage = true,
            IsAdmin = true,
            SignupInvitesEnabled = true,
            PersonalFolder = "/sync",
        };
        var handler = new FakeHandler(_ => throw new InvalidOperationException("no request expected"));
        var command = WebCommand.Parse("""{"type":"auth.useLocal","userName":"typed","password":"ignored"}""")!;

        var result = await ClientStartup.SubmitLoginAsync(settings, Store, new ApiClient(settings, handler), command);

        Assert.True(result.Ok);
        Assert.True(ClientStartup.SignsIn(command, result));
        Assert.Empty(handler.Requests);
        Assert.True(settings.LocalMode);
        Assert.Equal(AppSettings.LocalUserId, settings.UserId);
        Assert.Null(settings.GetToken());
        Assert.False(settings.PersonalSync);
        Assert.Null(settings.ShareUsage);
        Assert.False(settings.IsAdmin);
        Assert.False(settings.SignupInvitesEnabled);
        Assert.Null(settings.PersonalFolder);
        Assert.Equal("alice", settings.UserName);
        Assert.Equal("https://deskpal.example.com", settings.ServerUrl);

        var saved = Store.Load();
        Assert.True(saved.LocalMode);
        Assert.Equal(AppSettings.LocalUserId, saved.UserId);
    }

    [Fact]
    public void Local_mode_starts_in_the_panel_unless_started_to_sign_in()
    {
        var settings = new AppSettings { LocalMode = true };
        Assert.True(ClientStartup.StartsLocal(settings, []));
        Assert.True(ClientStartup.StartsLocal(settings, ["--minimized"]));
        Assert.False(ClientStartup.StartsLocal(settings, [ClientStartup.SignInArg]));
        Assert.False(ClientStartup.StartsLocal(new AppSettings(), []));
    }

    [Fact]
    public async Task Signing_in_from_local_mode_leaves_it_and_is_saved()
    {
        var settings = new AppSettings { ServerUrl = "https://deskpal.example.com" };
        ClientStartup.UseLocal(settings, () => { });
        var accountId = Guid.NewGuid();
        var handler = new FakeHandler(uri => uri.AbsolutePath switch
        {
            "/api/server-info" => Json("""{"product":"DeskPal","requireSignupInvite":false}"""),
            "/api/auth/login" => Json($$"""{"token":"t","userId":"{{accountId}}","userName":"alice","displayName":"Alice"}"""),
            _ => throw new InvalidOperationException(uri.ToString()),
        });

        var result = await ClientStartup.SubmitLoginAsync(settings, Store, new ApiClient(settings, handler), WebCommand.Parse("""{"type":"auth.login","userName":"alice","password":"password123"}""")!);

        Assert.True(result.Ok, result.Error);
        Assert.False(settings.LocalMode);
        Assert.Equal(accountId, settings.UserId);
        Assert.Equal("t", settings.GetToken());
        var saved = Store.Load();
        Assert.False(saved.LocalMode);
        Assert.Equal(accountId, saved.UserId);
    }

    [Fact]
    public async Task Signed_in_requests_are_not_sent_in_local_mode()
    {
        var settings = new AppSettings { ServerUrl = "https://deskpal.example.com", LocalMode = true };
        var handler = new FakeHandler(_ => throw new InvalidOperationException("no request expected"));
        var api = new ApiClient(settings, handler);

        var rooms = await Assert.ThrowsAsync<ApiException>(api.GetRoomsAsync);
        var me = await Assert.ThrowsAsync<ApiException>(api.MeAsync);
        await Assert.ThrowsAsync<ApiException>(() => api.GetBuiltinRulesAsync(0));
        await Assert.ThrowsAsync<ApiException>(() => api.ReportUsageAsync(new UsageReportRequest([], null)));

        Assert.Equal(ApiException.LocalMode, rooms.Status);
        Assert.Equal(ApiException.LocalMode, me.Status);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task The_hub_does_not_connect_in_local_mode()
    {
        var settings = new AppSettings { ServerUrl = "http://127.0.0.1:9", LocalMode = true };
        await using var hub = new HubService(settings, NullLogger<HubService>.Instance);
        var states = 0;
        hub.StateChanged += _ => states++;

        hub.Start();
        await Task.Delay(100);

        Assert.Equal(0, states);
        Assert.Equal(Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected, hub.State);
    }

    [Fact]
    public void The_panel_shows_nothing_that_belongs_to_an_account_or_a_room()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Local());

        Assert.True(state.Local);
        Assert.Equal(Strings.Me_LocalName, state.Me.DisplayName);
        Assert.Empty(state.Rooms);
        Assert.Null(state.SelectedRoomId);
        Assert.Empty(state.Members);
        Assert.Null(state.EmptyHint);
        Assert.Null(state.Privacy);
        Assert.False(state.Me.Paused);
        Assert.Null(state.Me.Pending);
        Assert.Null(state.Me.SeenAs);
        Assert.Null(state.Me.Visible);
        Assert.False(state.SignupInvites);
        Assert.Empty(state.Usage!.Viewers);
        Assert.Null(state.Usage.Sync);
        Assert.NotNull(state.Usage.Folder);
    }

    [Fact]
    public void Paused_and_waiting_from_the_account_do_not_show_in_local_mode()
    {
        var input = PanelSamples.Default() with { LocalMode = true, Paused = true };
        var state = PanelStateBuilder.Build(input);

        Assert.False(state.Me.Paused);
        Assert.Null(state.Me.Pending);
        // The account's sample still waits on an older committed status; local mode shows the current one at once.
        var signedIn = PanelStateBuilder.Build(PanelSamples.Default());
        Assert.NotNull(signedIn.Me.Pending);
        Assert.NotEqual(signedIn.Me.View.Headline, state.Me.View.Headline);
        Assert.Equal(signedIn.Me.Pending!.View.Headline, state.Me.View.Headline);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class PlainProtector : ISecretProtector
    {
        public byte[] Protect(byte[] data) => data;

        public byte[] Unprotect(byte[] data) => data;
    }

    private sealed class FakeHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!));
        }
    }
}
