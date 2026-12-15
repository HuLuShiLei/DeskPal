using System.IO;
using System.Text.Json;
using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Ui;
using DeskPal.Client.Core.Usage;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using DeskPal.Shared.Stats;
using Microsoft.Extensions.Logging;

namespace DeskPal.Client.Services;

/// <summary>My usage history on this computer: recording, queries, import and export. One database file per account.</summary>
public sealed class UsageService : IDisposable
{
    private static readonly TimeSpan PruneEvery = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions ExportOptions = new(DeskPalJson.Options) { WriteIndented = true };

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly ILogger<UsageService> _logger;
    private readonly SqliteUsageStore _db;
    private readonly Timer _prune;
    private readonly string _directory;
    private IReadOnlyList<StatsViewRecord> _views = [];
    private readonly PersonalRules _personalRules;
    private readonly BuiltinRuleCache _builtinRules;
    private volatile UsageReclassifier _reclassifier = UsageReclassifier.None;

    public UsageService(AppSettings settings, SettingsStore store, PersonalRules personalRules, BuiltinRuleCache builtinRules, ILogger<UsageService> logger, string? directory = null)
    {
        _settings = settings;
        _store = store;
        _logger = logger;
        _personalRules = personalRules;
        _builtinRules = builtinRules;
        _reclassifier = new UsageReclassifier(personalRules.Rules);
        personalRules.Changed += () => _reclassifier = new UsageReclassifier(personalRules.Rules);
        if (settings.DeviceId == Guid.Empty)
        {
            settings.DeviceId = Guid.NewGuid();
            store.Save(settings);
        }

        _directory = directory ?? SettingsStore.Directory;
        _db = new SqliteUsageStore(PathFor(settings.UserId), settings.DeviceId);
        Recorder = new UsageRecorder(_db);
        _prune = new Timer(_ => PruneViews(), null, TimeSpan.FromSeconds(30), PruneEvery);
        LoadViews();
    }

    /// <summary>Raised when the view records change.</summary>
    public event Action? Changed;

    /// <summary>Raised when past days may have changed: import, clearing.</summary>
    public event Action? DaysChanged;

    public UsageRecorder Recorder { get; }

    public SqliteUsageStore Store => _db;

    /// <summary>Who viewed my stats in the last 7 days, latest first.</summary>
    public IReadOnlyList<StatsViewRecord> RecentViews => _views;

    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    /// <summary>This computer's UTC offset now, in minutes.</summary>
    public static int Offset => (int)TimeZoneInfo.Local.GetUtcOffset(DateTimeOffset.UtcNow).TotalMinutes;

    /// <param name="previous">Range whose usage is compared with; null skips the comparison.</param>
    /// <param name="hidePaused">Time recorded while sharing was paused counts as paused, without what was done.</param>
    /// <param name="hours">Hours of the day the totals and ranking are limited to; nothing is compared then.</param>
    public UsageReport Report(DateOnly from, DateOnly to, (DateOnly From, DateOnly To)? previous = null, bool hidePaused = false, IReadOnlyCollection<int>? hours = null)
    {
        Recorder.Flush();
        var report = Build(from, to, hidePaused, hours) with { Today = Today, Offset = Offset };
        return previous is { } p && hours is null ? report with { Previous = UsageAggregator.Totals(Build(p.From, p.To, hidePaused)) } : report;
    }

    /// <summary>Nothing to show for days outside what is shared, with the date and offset to show other days by.</summary>
    public static UsageReport Empty(DateOnly from, DateOnly to) => new(from, to, [], [], [], [], [], Today: Today, Offset: Offset);

    /// <param name="title">Only this title of the app; null for the whole app.</param>
    public UsageAppDetail AppDetail(DateOnly from, DateOnly to, string app, string? title)
    {
        Recorder.Flush();
        var reclassifier = _reclassifier;
        var window = UsageAggregator.Window(from, to);
        return UsageAppDetail.Build(
            _db.Segments(window.From, window.To).Select(reclassifier.Apply),
            _db.Rollups(from, to).Select(reclassifier.Apply),
            app,
            title,
            from,
            to);
    }


    public void Export(string path)
    {
        Recorder.Flush();
        using var file = File.Create(path);
        JsonSerializer.Serialize(file, _db.Export(DateTimeOffset.UtcNow), ExportOptions);
    }

    /// <exception cref="InvalidDataException">The file is not a usage export.</exception>
    public ImportResult Import(string path)
    {
        UsageExport? data;
        try
        {
            using var file = File.OpenRead(path);
            data = JsonSerializer.Deserialize<UsageExport>(file, DeskPalJson.Options);
        }
        catch (JsonException)
        {
            throw new InvalidDataException(Strings.Import_NotExport);
        }

        return Import(data ?? throw new InvalidDataException(Strings.Import_Empty));
    }

    /// <summary>Adds what is not here yet (matched by computer and start time), e.g. the records kept while not signed in.</summary>
    /// <exception cref="InvalidDataException">Not a supported export.</exception>
    public ImportResult Import(UsageExport data)
    {
        var result = _db.Import(data);
        DaysChanged?.Invoke();
        return result;
    }

    /// <summary>The database file of <paramref name="userId"/> on this computer, whether it exists or not.</summary>
    public string PathFor(Guid userId) => Path.Combine(_directory, "usage", $"{userId:N}.db");

    public void Clear()
    {
        Recorder.Flush();
        _db.Clear();
        LoadViews();
        DaysChanged?.Invoke();
    }

    public void AddView(StatsViewRecord view)
    {
        _db.AddView(view);
        LoadViews();
    }

    public void Dispose()
    {
        _prune.Dispose();
        Recorder.Flush();
        _db.Dispose();
    }

    /// <summary>The personal rule a ranking row would be saved against: the domain for sites, the process for apps.</summary>
    public StatsRuleTarget? RuleTarget(string app)
    {
        var process = _db.ProcessForApp(app);
        var named = process is null && app.Length > 0
            ? TargetRules().FirstOrDefault(rule => rule.Kind == RuleKind.Process && rule.Name == app)?.Pattern
            : null;
        return UsageRuleTargets.Resolve(app, process, named);
    }

    public Func<string, StatsRuleTarget?> RuleTargets() => UsageRuleTargets.Create(_db.ProcessesByApp(), TargetRules());

    private IEnumerable<RuleDto> TargetRules()
    {
        var personal = _personalRules.Rules.OrderByDescending(r => r.UpdatedAt).Select(r => new RuleDto(r.Kind, r.Pattern, r.Category, r.Name));
        return personal.Concat(_builtinRules.Load().Rules);
    }

    private UsageReport Build(DateOnly from, DateOnly to, bool hidePaused = false, IReadOnlyCollection<int>? hours = null)
    {
        var reclassifier = _reclassifier;
        var window = UsageAggregator.Window(from, to, UsageAggregator.DayStartHour);
        var segments = _db.Segments(window.From, window.To).Select(reclassifier.Apply);
        var rollups = _db.Rollups(from, to).Select(reclassifier.Apply);
        if (hidePaused)
        {
            segments = segments.Select(UsageStates.HidePaused);
            rollups = rollups.Select(UsageStates.HidePaused);
        }

        return UsageAggregator.Build(segments, rollups, from, to, hours);
    }

    private void PruneViews()
    {
        try
        {
            _db.PruneViews(DateTimeOffset.UtcNow);
            LoadViews();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pruning stats views failed");
        }
    }

    private void LoadViews()
    {
        _views = _db.Views(DateTimeOffset.UtcNow - SqliteUsageStore.ViewsKeptFor);
        Changed?.Invoke();
    }
}