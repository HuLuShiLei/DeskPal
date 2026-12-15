using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Diagnostics;
using DeskPal.Client.Core.Personal;
using DeskPal.Client.Core.Pipeline;
using DeskPal.Client.Platform;
using DeskPal.Client.Services;
using DeskPal.Client.Ui;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskPal.Tests.Presence;

public class ClientRefreshTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("deskpal-refresh-").FullName;
    private readonly AppSettings _settings = CreateSettings();

    // Already asked about merging local records: otherwise LocalMergeService counts them on a background
    // thread and raises Changed at an arbitrary moment, which races the tests that count Changed.
    private static AppSettings CreateSettings()
    {
        var userId = Guid.NewGuid();
        return new AppSettings { UserId = userId, DeviceId = Guid.NewGuid(), LocalMergeAsked = [userId] };
    }

    private ServiceCollection ClientServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDeskPalClient(_settings, new SettingsStore(), new ApiClient(_settings), new ClientLogFiles(_directory), new Platform());
        return services;
    }

    private ServiceProvider BuildServices()
    {
        var services = ClientServices();
        services.AddSingleton(new PersonalDataStore(_directory));
        services.AddSingleton(new BuiltinRuleCache(_directory));
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<UsageService>(sp, _directory));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task Default_client_registrations_resolve_stores_without_a_directory_service()
    {
        // UsageService opens SQLite immediately. This fixture owns a fresh user and device ID.
        var database = Path.Combine(SettingsStore.Directory, "usage", $"{_settings.UserId:N}.db");
        try
        {
            await using var services = ClientServices().BuildServiceProvider();
            Assert.NotNull(services.GetRequiredService<BuiltinRuleCache>());
            Assert.NotNull(services.GetRequiredService<UsageService>());
            Assert.True(File.Exists(database));
            var hosted = services.GetRequiredService<IEnumerable<IHostedService>>();
            Assert.Single(hosted.OfType<UnclassifiedUsageStore>());
        }
        finally
        {
            File.Delete(database);
            File.Delete(database + "-wal");
            File.Delete(database + "-shm");
        }
    }

    [Fact]
    public async Task Stable_ticks_extend_usage_and_commit_throttled_detail_once()
    {
        await using var services = BuildServices();
        var presence = services.GetRequiredService<PresenceCoordinator>();
        var usage = services.GetRequiredService<UsageService>();
        var changes = 0;
        presence.LocalChanged += () => changes++;
        var start = new DateTimeOffset(DateTime.Today.AddHours(12));
        presence.Evaluate(TestData.App("editor", "first").Foreground, start);
        presence.Evaluate(TestData.App("editor", "second").Foreground, start.AddSeconds(1));
        var classification = presence.Classification;
        presence.Evaluate(at: start.AddSeconds(5));
        Assert.Equal("first", presence.Committed!.Presence.Detail);
        Assert.Equal(2, changes);
        presence.Evaluate(at: start.AddSeconds(10));
        Assert.Equal("second", presence.Committed.Presence.Detail);
        for (var seconds = 15; seconds <= 65; seconds += 5)
        {
            presence.Evaluate(at: start.AddSeconds(seconds));
        }

        Assert.Same(classification, presence.Classification);
        presence.Evaluate(TestData.App("editor", "(3) second").Foreground, start.AddSeconds(65));
        Assert.Equal(3, changes);
        usage.Recorder.Flush();
        Assert.Equal(65, usage.Store.Segments(start, start.AddMinutes(2)).Sum(s => s.Seconds));
        var app = Assert.Single(services.GetRequiredService<UnclassifiedUsage>().Export().Apps);
        Assert.Equal(TimeSpan.FromSeconds(65), app.Today);
    }

    [Fact]
    public async Task Paused_ticks_keep_actual_usage_and_expire_a_pending_browser_domain()
    {
        _settings.Paused = true;
        await using var services = BuildServices();
        var presence = services.GetRequiredService<PresenceCoordinator>();
        var usage = services.GetRequiredService<UsageService>();
        var start = new DateTimeOffset(DateTime.Today.AddHours(12));
        presence.Evaluate(TestData.Browser(null, "first").Foreground, start);
        presence.Evaluate(new BrowserDomainSignal("example.com"), start);
        presence.Evaluate(TestData.Browser(null, "second").Foreground, start.AddSeconds(5));
        presence.Evaluate(at: start.AddSeconds(10));
        presence.Evaluate(at: start.AddSeconds(15));
        Assert.Equal(PresenceState.Paused, presence.Local!.State);
        usage.Recorder.Flush();
        var rows = usage.Store.Segments(start, start.AddMinutes(1));
        Assert.All(rows, row => Assert.True(row.Paused));
        Assert.Equal([("first", 10L), ("second", 5L)], rows.Select(row => (row.Title, row.Seconds)));
    }

    [Fact]
    public async Task Unclassified_panel_refreshes_at_threshold_and_whole_minutes()
    {
        await using var services = BuildServices();
        var presence = services.GetRequiredService<PresenceCoordinator>();
        var changes = 0;
        presence.LocalChanged += () => changes++;
        var start = new DateTimeOffset(DateTime.Today.AddHours(12));
        presence.Evaluate(TestData.App("editor").Foreground, start);
        for (var seconds = 5; seconds <= 360; seconds += 5)
        {
            presence.Evaluate(at: start.AddSeconds(seconds));
            Assert.Equal(seconds < 300 ? 1 : seconds < 360 ? 2 : 3, changes);
        }
    }

    [Fact]
    public async Task Rules_invalidate_the_cached_snapshot_and_preserve_target_priority()
    {
        await using var services = BuildServices();
        var presence = services.GetRequiredService<PresenceCoordinator>();
        presence.Evaluate(TestData.App("editor").Foreground);
        RuleDto[] rules =
        [
            new(RuleKind.Process, "editor", ActivityCategory.Work, "Editor"),
            new(RuleKind.Process, "fallback", ActivityCategory.Work, "Legacy"),
        ];
        services.GetRequiredService<BuiltinRuleCache>().Save(new RuleSetDto(1, rules));
        services.GetRequiredService<LayeredClassifier>().SetBuiltin(new RuleSet(rules));
        presence.Reevaluate();
        Assert.Equal(ActivityCategory.Work, presence.Local!.Category);
        var personal = services.GetRequiredService<PersonalRules>();
        await personal.SetAsync(RuleKind.Process, "editor", ActivityCategory.Game, "Game");
        Assert.Equal(ActivityCategory.Game, presence.Local.Category);
        await personal.SetAsync(RuleKind.Process, "preferred", ActivityCategory.Work, "Legacy");
        var usage = services.GetRequiredService<UsageService>();
        var targets = usage.RuleTargets();
        Assert.Equal("preferred", usage.RuleTarget("Legacy")!.Pattern);
        foreach (var app in new[] { "Editor", "editor", "Legacy", "legacy", "example.com", "IP 地址" })
        {
            Assert.Equal(targets(app), usage.RuleTarget(app));
        }
    }

    [Fact]
    public async Task Read_only_panel_commands_do_not_push_state()
    {
        await using var services = BuildServices();
        var panel = services.GetRequiredService<PanelBridge>();
        var changes = 0;
        panel.Changed += () => changes++;
        foreach (var command in new[] { "stats.query", "stats.app", "stats.export", "personal.export", "stats.folder.choose", "signupInvites.copy" })
        {
            var request = WebCommand.Parse($$"""{"type":"{{command}}","scale":"Day","rankBy":"App","app":"Editor","code":"test"}""");
            var result = await panel.HandleAsync(request!);
            Assert.True(result.Ok, result.Error);
            Assert.Equal(0, changes);
        }

        await panel.HandleAsync(WebCommand.Parse("""{"type":"member.unpin","userId":"00000000-0000-0000-0000-000000000001"}""")!);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Builtin_rules_are_loaded_once_and_replaced_after_save()
    {
        var cache = new BuiltinRuleCache(_directory);
        cache.Save(new RuleSetDto(1, []));
        var reader = new BuiltinRuleCache(_directory);
        var loaded = reader.Load();
        Assert.Equal(1, loaded.Version);
        File.Delete(Path.Combine(_directory, "builtin-rules.json"));
        Assert.Same(loaded, reader.Load());
        reader.Save(new RuleSetDto(2, []));
        Assert.Equal(2, reader.Load().Version);
        Assert.Equal(2, new BuiltinRuleCache(_directory).Load().Version);
    }

    [Fact]
    public async Task Restored_unchanged_usage_is_not_rewritten_on_exit()
    {
        var usage = new UnclassifiedUsage();
        usage.Record(null, DateTimeOffset.Now);
        using var writer = new UnclassifiedUsageStore(_settings, usage, NullLogger<UnclassifiedUsageStore>.Instance, _directory);
        await writer.StartAsync(default);
        await writer.StopAsync(default);
        var file = Assert.Single(Directory.GetFiles(_directory));
        File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch.AddYears(40));
        var stamp = File.GetLastWriteTimeUtc(file);
        var restored = new UnclassifiedUsage();
        using var reader = new UnclassifiedUsageStore(_settings, restored, NullLogger<UnclassifiedUsageStore>.Instance, _directory);
        await reader.StartAsync(default);
        Assert.Equal(usage.Export().Day, restored.Export().Day);
        await reader.StopAsync(default);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class Platform : IClientPlatform, IUserPrompt
    {
        public string Name => "linux";
        public bool AutoStartEnabled => false;
        public IUserPrompt FallbackPrompt => this;
        public void SetAutoStart(bool enabled) => throw new NotSupportedException();
        public void CopyText(string text) { }
        public Task<string?> PickSaveFileAsync(string title, string fileName) => Task.FromResult<string?>(null);
        public Task<string?> PickOpenFileAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public void OpenExternal(string target) => throw new NotSupportedException();
        public Task<bool> AskAsync(PromptKind kind, string message) => throw new NotSupportedException();
    }
}
