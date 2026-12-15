using System.Net;
using System.Text;
using DeskPal.Client.Core.Localization;
using DeskPal.Client.Services;
using DeskPal.Client.Ui;

namespace DeskPal.Tests.Ui;

/// <summary>The login page checks an address with /api/server-info and keeps it only when a DeskPal server answers.</summary>
public sealed class LoginServerTests
{
    private const string Saved = "http://localhost:5180";

    [Fact]
    public async Task Keeps_the_address_once_a_DeskPal_server_answers()
    {
        var (settings, handler) = Setup(_ => Json("""{"product":"DeskPal","requireSignupInvite":false}"""));
        var saves = 0;

        var error = await ClientStartup.UseServerAsync(settings, new ApiClient(settings, handler), " deskpal.example.com/ ", () => saves++);

        Assert.Null(error);
        Assert.Equal("https://deskpal.example.com", settings.ServerUrl);
        Assert.Equal(1, saves);
        Assert.Equal("https://deskpal.example.com/api/server-info", Assert.Single(handler.Requests).ToString());
    }

    [Fact]
    public async Task A_new_install_has_to_enter_an_address()
    {
        var settings = new AppSettings();
        var handler = new FakeHandler(_ => throw new InvalidOperationException("no request expected"));
        var saves = 0;

        Assert.Equal(Strings.Login_ServerRequired, await ClientStartup.UseServerAsync(settings, new ApiClient(settings, handler), null, () => saves++));

        Assert.Empty(handler.Requests);
        Assert.Equal(("", 0), (settings.ServerUrl, saves));
    }

    [Fact]
    public async Task Collapsed_row_checks_the_saved_address()
    {
        var (settings, handler) = Setup(_ => Json("""{"product":"DeskPal","requireSignupInvite":true}"""));
        var saves = 0;

        Assert.Null(await ClientStartup.UseServerAsync(settings, new ApiClient(settings, handler), null, () => saves++));

        Assert.Equal(Saved + "/api/server-info", Assert.Single(handler.Requests).ToString());
        Assert.Equal(0, saves);
    }

    public static TheoryData<string, string> Failures => new()
    {
        { "", nameof(Strings.Login_ServerRequired) },
        { "  ", nameof(Strings.Login_ServerRequired) },
        { "ftp://x", nameof(Strings.Login_ServerInvalid) },
        { "unreachable.example", nameof(Strings.Login_ServerUnreachable) },
        { "timeout.example", nameof(Strings.Login_ServerUnreachable) },
        { "error500.example", nameof(Strings.Login_ServerUnreachable) },
        { "notfound.example", nameof(Strings.Login_ServerNotDeskPal) },
        { "html.example", nameof(Strings.Login_ServerNotDeskPal) },
        { "other.example", nameof(Strings.Login_ServerNotDeskPal) },
        { "http://redirect.example", nameof(Strings.Login_ServerRedirected) },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failed_check_shows_why_and_keeps_the_saved_address(string submitted, string key)
    {
        var expected = Strings.ResourceManager.GetString(key, Strings.Culture);
        var (settings, handler) = Setup(Respond);
        var saves = 0;

        var error = await ClientStartup.UseServerAsync(settings, new ApiClient(settings, handler), submitted, () => saves++);

        Assert.Equal(expected, error);
        Assert.Equal(Saved, settings.ServerUrl);
        Assert.Equal(0, saves);
        if (key is nameof(Strings.Login_ServerRequired) or nameof(Strings.Login_ServerInvalid))
        {
            Assert.Empty(handler.Requests);
        }
    }

    [Fact]
    public async Task The_real_probe_does_not_follow_redirects()
    {
        // A local server that sends everything on to https, like a server that only speaks https.
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            context.Response.StatusCode = 301;
            context.Response.RedirectLocation = $"https://127.0.0.1:{port}/api/server-info";
            context.Response.Close();
        });

        var probe = await new ApiClient(new AppSettings()).ProbeAsync($"http://127.0.0.1:{port}");

        await serve;
        Assert.Equal(ServerProbe.Redirected, probe);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Server_info_tells_the_register_form_whether_to_ask_for_an_invite(bool required)
    {
        var (settings, handler) = Setup(_ => Json($$"""{"product":"DeskPal","requireSignupInvite":{{(required ? "true" : "false")}}}"""));
        var command = Command("""{"type":"server.info","serverUrl":"https://other.example"}""");

        var result = await ClientStartup.SubmitLoginAsync(settings, new SettingsStore(), new ApiClient(settings, handler), command);

        Assert.True(result.Ok);
        Assert.Equal(required, RequireSignupInvite(result));
        Assert.False(ClientStartup.SignsIn(command, result));
        Assert.Equal("https://other.example/api/server-info", Assert.Single(handler.Requests).ToString());
        Assert.Equal(Saved, settings.ServerUrl);
    }

    [Fact]
    public async Task Server_info_fails_quietly_when_the_address_does_not_answer()
    {
        var (settings, handler) = Setup(Respond);

        var result = await ClientStartup.SubmitLoginAsync(settings, new SettingsStore(), new ApiClient(settings, handler), Command("""{"type":"server.info","serverUrl":"https://notfound.example"}"""));

        Assert.False(result.Ok);
        Assert.Null(result.Data);
    }

    [Fact]
    public async Task Register_without_an_invite_on_a_server_that_requires_one_is_not_sent()
    {
        var (settings, handler) = Setup(_ => Json("""{"product":"DeskPal","requireSignupInvite":true}"""));
        var command = Command("""{"type":"auth.register","userName":"carol","password":"password123","displayName":"Carol","signupCode":"  "}""");

        var result = await ClientStartup.SubmitLoginAsync(settings, new SettingsStore(), new ApiClient(settings, handler), command);

        Assert.False(result.Ok);
        Assert.Equal(Strings.ApiError_auth_signupCodeRequired, result.Error);
        Assert.True(RequireSignupInvite(result));
        Assert.Equal(Saved + "/api/server-info", Assert.Single(handler.Requests).ToString());
    }

    [Fact]
    public async Task Register_failure_still_reports_whether_an_invite_is_required()
    {
        var (settings, handler) = Setup(uri => uri.AbsolutePath == "/api/server-info"
            ? Json("""{"product":"DeskPal","requireSignupInvite":false}""")
            : new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent("""{"code":"auth.userNameTaken"}""", Encoding.UTF8, "application/json") });
        var command = Command("""{"type":"auth.register","userName":"carol","password":"password123","displayName":"Carol","signupCode":""}""");

        var result = await ClientStartup.SubmitLoginAsync(settings, new SettingsStore(), new ApiClient(settings, handler), command);

        Assert.False(result.Ok);
        Assert.Equal(Strings.ApiError_auth_userNameTaken, result.Error);
        Assert.False(RequireSignupInvite(result));
        Assert.Equal(["/api/server-info", "/api/auth/register"], handler.Requests.Select(u => u.AbsolutePath));
    }

    private static WebCommand Command(string json) => WebCommand.Parse(json)!;

    private static bool RequireSignupInvite(CommandResult result) =>
        System.Text.Json.JsonSerializer.SerializeToElement(result.Data).GetProperty("requireSignupInvite").GetBoolean();

    private static int FreePort()
    {
        var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        return port;
    }

    private static HttpResponseMessage Respond(Uri uri) => uri.Host switch
    {
        "timeout.example" => throw new TaskCanceledException(),
        "error500.example" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        "notfound.example" => new HttpResponseMessage(HttpStatusCode.NotFound),
        "html.example" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>", Encoding.UTF8, "text/html") },
        "redirect.example" => new HttpResponseMessage(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri("https://redirect.example/api/server-info") } },
        "other.example" => Json("""{"product":"Other","requireSignupInvite":false}"""),
        _ => throw new HttpRequestException("No such host"),
    };

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (AppSettings Settings, FakeHandler Handler) Setup(Func<Uri, HttpResponseMessage> respond) =>
        (new AppSettings { ServerUrl = Saved }, new FakeHandler(respond));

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
