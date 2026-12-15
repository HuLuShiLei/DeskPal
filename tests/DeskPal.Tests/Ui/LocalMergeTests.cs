using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Localization;
using DeskPal.Client.Core.Personal;
using DeskPal.Client.Core.Ui;
using DeskPal.Client.Core.Usage;
using DeskPal.Client.Services;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskPal.Tests.Ui;

/// <summary>The first sign-in on a computer used without signing in asks once whether to merge those records.</summary>
public sealed class LocalMergeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(8));
    private static readonly DateTimeOffset Earlier = Start.AddDays(-30);

    private readonly string _directory = Directory.CreateTempSubdirectory("deskpal-merge-").FullName;
    private readonly Guid _account = Guid.NewGuid();
    private readonly AppSettings _settings;

    public LocalMergeTests()
    {
        _settings = new AppSettings { UserId = _account, DeviceId = Guid.NewGuid(), DisplayName = "Alice", ServerUrl = "https://deskpal.example.com" };
    }

    private SettingsStore Store => new(Path.Combine(_directory, "settings.json"));

    private ServiceProvider Services(Func<Uri, HttpResponseMessage>? respond = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_settings);
        services.AddSingleton(Store);
        services.AddSingleton(new ApiClient(_settings, new FakeHandler(respond ?? (_ => throw new HttpRequestException("offline")))));
        services.AddSingleton(new PersonalDataStore(Path.Combine(_directory, "personal")));
        services.AddSingleton(new BuiltinRuleCache(_directory));
        services.AddSingleton<LayeredClassifier>();
        services.AddSingleton<UnclassifiedUsage>();
        services.AddSingleton<PersonalRules>();
        services.AddSingleton<PersonalDataService>();
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<UsageService>(sp, _directory));
        services.AddSingleton<LocalMergeService>();
        return services.BuildServiceProvider();
    }

    /// <summary>What local mode left: two days of usage, two personal rules and one no-title rule.</summary>
    private void SeedLocal()
    {
        using (var db = new SqliteUsageStore(Path.Combine(_directory, "usage", $"{AppSettings.LocalUserId:N}.db"), _settings.DeviceId))
        {
            db.Add(new UsageSegment(Start, Start.AddMinutes(30), PresenceState.Working, ActivityCategory.Work, "Cursor", "a.md"));
            db.Add(new UsageSegment(Start.AddDays(1), Start.AddDays(1).AddMinutes(20), PresenceState.Slacking, ActivityCategory.Video, "哔哩哔哩", null));
        }

        new PersonalDataStore(Path.Combine(_directory, "personal")).Save(AppSettings.LocalUserId, new PersonalData(
            [
                new UserRuleDto(RuleKind.Process, "wechat", ActivityCategory.Work, "微信", Start),
                new UserRuleDto(RuleKind.Domain, "bilibili.com", ActivityCategory.Video, null, Start),
            ],
            [new NoTitleRuleDto(NoTitleKind.App, "招商银行", Start)],
            [new PersonalTombstone(PersonalData.Key(RuleKind.Process, "qq"), Start)]));
    }

    private static async Task<string?> QuestionAsync(LocalMergeService merge)
    {
        for (var i = 0; i < 100 && merge.Question is null; i++)
        {
            await Task.Delay(20);
        }

        return merge.Question;
    }

    [Fact]
    public void The_question_lists_only_what_there_is()
    {
        Assert.Null(LocalMergeService.Text(new LocalMergeService.LocalRecords(0, 0, 0), "Alice"));

        var text = LocalMergeService.Text(new LocalMergeService.LocalRecords(12, 0, 2), "Alice")!;
        Assert.Contains(UiLanguage.Format(Strings.LocalMerge_Stats, "12 天"), text);
        Assert.Contains(UiLanguage.Format(Strings.LocalMerge_NoTitle, 2), text);
        Assert.DoesNotContain("个人分类", text);
        Assert.Contains("「Alice」", text);
    }

    [Fact]
    public void Only_a_signed_in_account_not_asked_yet_is_asked()
    {
        Assert.True(LocalMergeService.ShouldLook(new AppSettings { UserId = Guid.NewGuid() }));
        Assert.False(LocalMergeService.ShouldLook(new AppSettings { UserId = AppSettings.LocalUserId, LocalMode = true }));
        Assert.False(LocalMergeService.ShouldLook(new AppSettings()));
        var asked = Guid.NewGuid();
        Assert.False(LocalMergeService.ShouldLook(new AppSettings { UserId = asked, LocalMergeAsked = [asked] }));
    }

    [Fact]
    public async Task Nothing_is_asked_without_local_records()
    {
        await using var services = Services();
        var merge = services.GetRequiredService<LocalMergeService>();
        Assert.True(merge.Count().Empty);
        await Task.Delay(200);
        Assert.Null(merge.Question);
        // Done counting, so the page shows its other dialogs.
        Assert.False(merge.Counting);
    }

    [Fact]
    public void The_page_holds_its_other_dialogs_while_the_records_are_counted()
    {
        Assert.True(PanelStateBuilder.Build(PanelSamples.Default() with { LocalMergeCounting = true }).LocalMergeCounting);
        Assert.False(PanelStateBuilder.Build(PanelSamples.Default()).LocalMergeCounting);
        Assert.False(PanelStateBuilder.Build(PanelSamples.Local() with { LocalMergeCounting = true }).LocalMergeCounting);
    }

    [Fact]
    public async Task Merging_adds_the_local_records_once_and_keeps_them()
    {
        SeedLocal();
        await using var services = Services();
        var rules = services.GetRequiredService<PersonalRules>();
        rules.Load();
        await rules.SetAsync(RuleKind.Process, "qq", ActivityCategory.Communication, "QQ");
        await rules.SetAsync(RuleKind.Process, "wechat", ActivityCategory.Communication, "微信");
        var merge = services.GetRequiredService<LocalMergeService>();

        Assert.Equal(new LocalMergeService.LocalRecords(2, 2, 1), merge.Count());
        var question = await QuestionAsync(merge);
        Assert.NotNull(question);
        Assert.Contains("2 天", question);
        Assert.Equal(question, PanelStateBuilder.Build(PanelSamples.Default() with { LocalMerge = question }).LocalMerge);

        Assert.Null(await merge.MergeAsync());

        Assert.Null(merge.Question);
        var usage = services.GetRequiredService<UsageService>();
        Assert.Equal(2, usage.Store.Segments(Start.AddDays(-1), Start.AddDays(2)).Count);
        // The account's own change is newer than the local one; the local deletion of qq does not remove the account's rule.
        Assert.Equal(ActivityCategory.Communication, rules.Rules.Single(r => r.Pattern == "wechat").Category);
        Assert.Contains(rules.Rules, r => r.Pattern == "qq");
        Assert.Contains(rules.Rules, r => r.Pattern == "bilibili.com");
        Assert.Single(rules.NoTitleItems);
        Assert.Contains(_account, Store.Load().LocalMergeAsked);

        // Merging again (e.g. by importing an export) does not count twice; the local records are still there.
        Assert.Null(await merge.MergeAsync());
        Assert.Equal(2, usage.Store.Segments(Start.AddDays(-1), Start.AddDays(2)).Count);
        Assert.Equal(new LocalMergeService.LocalRecords(2, 2, 1), merge.Count());
    }

    [Fact]
    public async Task Not_merging_changes_nothing_and_is_not_asked_again()
    {
        SeedLocal();
        await using (var services = Services())
        {
            var merge = services.GetRequiredService<LocalMergeService>();
            Assert.NotNull(await QuestionAsync(merge));
            merge.Skip();
            Assert.Null(merge.Question);
            services.GetRequiredService<PersonalRules>().Load();
            Assert.Empty(services.GetRequiredService<PersonalRules>().Rules);
            Assert.Empty(services.GetRequiredService<UsageService>().Store.Dates());
        }

        Assert.Contains(_account, _settings.LocalMergeAsked);
        Assert.Contains(_account, Store.Load().LocalMergeAsked);
        await using (var again = Services())
        {
            await Task.Delay(200);
            Assert.Null(again.GetRequiredService<LocalMergeService>().Question);
        }
    }

    [Fact]
    public async Task A_failed_merge_is_asked_again_next_time()
    {
        SeedLocal();
        _settings.PersonalSync = true;
        await using var services = Services(_ => new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"code":"rule.invalid"}""", System.Text.Encoding.UTF8, "application/json"),
        });
        var merge = services.GetRequiredService<LocalMergeService>();
        services.GetRequiredService<PersonalRules>().Load();

        var error = await merge.MergeAsync();

        Assert.NotNull(error);
        Assert.StartsWith(Strings.LocalMerge_Failed[..Strings.LocalMerge_Failed.IndexOf('{')], error);
        Assert.DoesNotContain(_account, _settings.LocalMergeAsked);
        Assert.True(LocalMergeService.ShouldLook(_settings));
    }

    [Fact]
    public async Task Merging_while_the_server_cannot_be_reached_waits_to_upload()
    {
        SeedLocal();
        _settings.PersonalSync = true;
        await using var services = Services(_ => throw new HttpRequestException("offline"));
        var merge = services.GetRequiredService<LocalMergeService>();
        var rules = services.GetRequiredService<PersonalRules>();
        rules.Load();

        Assert.Null(await merge.MergeAsync());

        Assert.Equal(2, rules.Rules.Count);
        Assert.Single(rules.NoTitleItems);
        Assert.Equal(3, rules.PendingCount);
        Assert.Contains(_account, _settings.LocalMergeAsked);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class FakeHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }
}
