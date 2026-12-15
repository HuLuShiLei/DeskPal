using System.Net;
using System.Text;
using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Localization;
using DeskPal.Client.Core.Personal;
using DeskPal.Client.Core.Ui;
using DeskPal.Client.Services;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskPal.Tests.Ui;

/// <summary>With account sync on, a change made while the server cannot be reached is saved here and uploaded later.</summary>
public sealed class PersonalPendingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("deskpal-pending-").FullName;
    private readonly AppSettings _settings = new() { UserId = Guid.NewGuid(), ServerUrl = "https://deskpal.example.com", PersonalSync = true };
    private readonly List<string> _sent = [];
    private Func<HttpRequestMessage, HttpResponseMessage> _respond = _ => throw new HttpRequestException("offline");

    private PersonalDataStore Store => new(Path.Combine(_directory, "personal"));

    private PersonalRules Rules()
    {
        var api = new ApiClient(_settings, new FakeHandler(request =>
        {
            _sent.Add($"{request.Method} {Uri.UnescapeDataString(request.RequestUri!.PathAndQuery)}");
            return _respond(request);
        }));
        var rules = new PersonalRules(api, _settings, new SettingsStore(Path.Combine(_directory, "settings.json")), Store, new LayeredClassifier(), new UnclassifiedUsage(), NullLogger<PersonalRules>.Instance);
        rules.Load();
        return rules;
    }

    /// <summary>The server echoes what it is sent; lists are empty.</summary>
    private void Online() => _respond = request =>
    {
        var body = request.Content?.ReadAsStringAsync().Result;
        return request.Method == HttpMethod.Get ? Json("[]")
            : request.Method == HttpMethod.Delete ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : Json(body!);
    };

    [Fact]
    public async Task Offline_changes_are_saved_at_once_and_counted_once_per_rule()
    {
        var rules = Rules();

        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Work, "微信");
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Communication, "微信");
        await rules.AddNoTitleAsync(NoTitleRule.Create(NoTitleKind.App, "向日葵")!);
        await rules.SetAsync(RuleKind.Domain, "bilibili.com", ActivityCategory.Video, null);
        await rules.DeleteAsync(RuleKind.Domain, "bilibili.com");

        Assert.Equal(ActivityCategory.Communication, rules.Rules.Single().Category);
        Assert.Single(rules.NoTitleItems);
        Assert.Equal(3, rules.PendingCount);
        // Only the first change tried the server; the rest wait behind it.
        Assert.Single(_sent);

        // Still waiting after a restart.
        Assert.Equal(3, Rules().PendingCount);
    }

    [Fact]
    public async Task Waiting_changes_upload_with_their_own_time_before_the_server_rules_are_taken()
    {
        var rules = Rules();
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Work, "微信");
        await rules.SetAsync(RuleKind.Domain, "bilibili.com", ActivityCategory.Video, null);
        await rules.DeleteAsync(RuleKind.Domain, "bilibili.com");
        var changedAt = rules.Rules.Single().UpdatedAt;
        var deletedAt = rules.Data.Tombstones.Single(t => t.Key == PersonalData.Key(RuleKind.Domain, "bilibili.com")).DeletedAt;
        _sent.Clear();

        // Server errors keep them waiting.
        _respond = _ => new HttpResponseMessage(HttpStatusCode.BadGateway);
        await rules.RefreshAsync();
        Assert.Equal(2, rules.PendingCount);

        _sent.Clear();
        var bodies = new List<string>();
        Online();
        var echo = _respond;
        _respond = request =>
        {
            if (request.Content is not null)
            {
                bodies.Add(request.Content.ReadAsStringAsync().Result);
            }

            return echo(request);
        };
        await rules.RetryPendingAsync();

        Assert.Equal(0, rules.PendingCount);
        Assert.Contains(_sent, s => s == "PUT /api/me/rules");
        Assert.Contains(_sent, s => s.StartsWith("DELETE /api/me/rules?kind=Domain&pattern=bilibili.com&deletedAt=", StringComparison.Ordinal)
            && DateTimeOffset.Parse(s[(s.IndexOf("deletedAt=", StringComparison.Ordinal) + 10)..]) == deletedAt);
        Assert.Contains(DeskPalJsonDate(changedAt), Assert.Single(bodies));
        // Nothing waits any more, so the server's (empty) rules replace this copy.
        Assert.Equal(["GET /api/me/rules", "GET /api/me/no-title-rules"], _sent[^2..]);
        Assert.Empty(rules.Rules);
        Assert.False(File.Exists(Path.Combine(_directory, "personal", $"{_settings.UserId:N}.pending.json")));
    }

    [Fact]
    public async Task A_change_made_while_its_upload_is_on_the_way_is_uploaded_too()
    {
        var rules = Rules();
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Work, "微信");
        Assert.Equal(1, rules.PendingCount);

        // A tiny server keeping the last rule it was sent.
        string? stored = null;
        var puts = 0;
        _respond = request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                stored = request.Content!.ReadAsStringAsync().Result;
                if (++puts == 1)
                {
                    // The user changes the same rule while the first upload is still on its way.
                    rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Communication, "微信").GetAwaiter().GetResult();
                }

                return Json(stored);
            }

            return Json(request.RequestUri!.AbsolutePath == "/api/me/rules" && stored is not null ? $"[{stored}]" : "[]");
        };

        await rules.RefreshAsync();

        Assert.Equal(2, puts);
        var onServer = System.Text.Json.JsonSerializer.Deserialize<UpsertUserRuleRequest>(stored!, DeskPal.Shared.DeskPalJson.Options)!;
        Assert.Equal(ActivityCategory.Communication, onServer.Category);
        Assert.Equal(0, rules.PendingCount);
        Assert.Equal(ActivityCategory.Communication, rules.Rules.Single().Category);
    }

    [Fact]
    public void Turning_sync_off_removes_a_waiting_list_that_was_never_loaded()
    {
        Store.SavePending(_settings.UserId, [PersonalData.Key(RuleKind.Process, "wechat")]);
        _settings.PersonalSync = false;
        var rules = Rules();

        rules.ForgetPending();

        _settings.PersonalSync = true;
        Assert.Equal(0, Rules().PendingCount);
    }

    [Fact]
    public async Task A_rejected_change_stays_here_and_sync_turned_off_forgets_the_rest()
    {
        var rules = Rules();
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Work, "微信");
        await rules.AddNoTitleAsync(NoTitleRule.Create(NoTitleKind.App, "向日葵")!);

        _respond = request => request.RequestUri!.AbsolutePath == "/api/me/rules" && request.Method == HttpMethod.Put
            ? Json("""{"code":"rule.invalid"}""", HttpStatusCode.BadRequest)
            : Json("""{"code":"personal.syncOff"}""", HttpStatusCode.Forbidden);
        await rules.RefreshAsync();

        Assert.Equal(0, rules.PendingCount);
        Assert.False(_settings.PersonalSync);
        Assert.Single(rules.Rules);
        Assert.Single(rules.NoTitleItems);
        Assert.Equal(0, Rules().PendingCount);
    }

    [Fact]
    public async Task Turning_sync_off_forgets_the_waiting_changes()
    {
        var rules = Rules();
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Work, "微信");
        Assert.Equal(1, rules.PendingCount);

        rules.ForgetPending();
        _settings.PersonalSync = false;

        Assert.Equal(0, rules.PendingCount);
        Assert.Single(rules.Rules);
        _settings.PersonalSync = true;
        Assert.Equal(0, Rules().PendingCount);
    }

    [Fact]
    public void The_settings_row_shows_the_count_only_with_account_sync_on()
    {
        Assert.Null(PersonalView.PendingText(accountSync: true, 0));
        Assert.Null(PersonalView.PendingText(accountSync: false, 3));
        Assert.Equal(Strings.Personal_PendingUploadOne, PersonalView.PendingText(accountSync: true, 1));
        Assert.Equal(UiLanguage.Format(Strings.Personal_PendingUpload, 3), PersonalView.PendingText(accountSync: true, 3));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string DeskPalJsonDate(DateTimeOffset at) =>
        System.Text.Json.JsonSerializer.Serialize(at, DeskPal.Shared.DeskPalJson.Options).Trim('"');

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
