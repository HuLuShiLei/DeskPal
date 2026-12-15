using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Personal;
using DeskPal.Client.Core.Pipeline;
using DeskPal.Client.Core.Presence;
using DeskPal.Shared.Api;
using DeskPal.Shared.Messaging;
using DeskPal.Shared.Presence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DeskPal.Client.Services;

/// <summary>
/// Folds collector signals into a snapshot, classifies it, debounces the result, and publishes it to the
/// room the user is currently in, after applying that room's privacy profile.
/// </summary>
public sealed class PresenceCoordinator : BackgroundService
{
    private readonly LayeredClassifier _classifier;
    private readonly RoomState _rooms;
    private readonly HubService _hub;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly UnclassifiedUsage _unclassified;
    private readonly UsageService _usage;
    private readonly PersonalRules _personalRules;
    private readonly ILogger<PresenceCoordinator> _logger;
    private readonly System.Threading.Channels.ChannelReader<ActivitySignal> _signals;
    private readonly PresenceDebouncer _debouncer;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private readonly HashSet<Guid> _offlined = new();
    private readonly Timer _deadline;
    private string? _loggedPresence;
    private int _rulesVersion;
    private (ActivitySnapshot Snapshot, int RulesVersion, bool Paused)? _inputs;
    private LocalPresence? _actual;
    private CorrectionTarget? _unrecognized;
    private IReadOnlyList<UnclassifiedApp> _top = [];
    private DateTimeOffset? _lastDeadline;

    public PresenceCoordinator(
        ActivityBus bus,
        LayeredClassifier classifier,
        RoomState rooms,
        HubService hub,
        AppSettings settings,
        SettingsStore store,
        PersonalRules personalRules,
        UnclassifiedUsage unclassified,
        UsageService usage,
        ILogger<PresenceCoordinator> logger)
    {
        _classifier = classifier;
        _rooms = rooms;
        _hub = hub;
        _settings = settings;
        _logger = logger;
        _store = store;
        _unclassified = unclassified;
        _usage = usage;
        _personalRules = personalRules;
        _signals = bus.Subscribe();
        var delay = EffectiveDelay(settings, SwitchDelay.Normalize(settings.SwitchDelaySeconds));
        _debouncer = new PresenceDebouncer(TimeSpan.FromSeconds(delay), SwitchDelay.DetailInterval(delay));
        _deadline = new Timer(_ => Evaluate());
        _rooms.RoomsReloaded += OnRoomsChangedAsync;
        _rooms.SelectionChanged += OnRoomsChangedAsync;
        personalRules.Changed += OnRulesChanged;
        _hub.Connected += () => PublishActiveAsync(_debouncer.Current);
    }

    public event Action? LocalChanged;

    /// <summary>Raised after <see cref="Shared"/> changed.</summary>
    public event Action? SharedChanged;

    private volatile SharedPresence? _shared;

    /// <summary>
    /// The last snapshot sent to the room I am in, as its members see it (after <see cref="PrivacyFilter.ForRoom"/>);
    /// null before anything was sent. Plugins that read the room get this as my state. Written inside the publish
    /// gate and read from other threads; one reference, so a reader never sees a room id with another room's state.
    /// </summary>
    public SharedPresence? Shared => _shared;

    public ActivitySnapshot Snapshot { get; private set; } = ActivitySnapshot.Empty;

    public ClassificationResult? Classification { get; private set; }

    public LocalPresence? Local { get; private set; }

    public CommittedPresence? Committed => _debouncer.Current;

    public DateTimeOffset? PendingDeadline
    {
        get
        {
            lock (_lock)
            {
                return _debouncer.PendingDeadline;
            }
        }
    }

    public TimeSpan StableFor => _debouncer.StableFor;

    /// <summary>Pausing only changes what room members see, so local mode records as not paused; the saved switch stays.</summary>
    public bool Paused => _settings.Paused && !_settings.LocalMode;

    public void SetPaused(bool paused)
    {
        _settings.Paused = paused;
        _store.Save(_settings);
        Evaluate();
    }

    public void SetSwitchDelay(int seconds)
    {
        _settings.SwitchDelaySeconds = seconds;
        _store.Save(_settings);
        var delay = EffectiveDelay(_settings, seconds);
        lock (_lock)
        {
            _debouncer.Configure(TimeSpan.FromSeconds(delay), SwitchDelay.DetailInterval(delay));
        }

        Evaluate();
    }

    /// <summary>
    /// The switch delay only decides when room members see a change. Local mode has none, so the status changes at
    /// once and shows no countdown; the saved delay is kept for after signing in.
    /// </summary>
    private static int EffectiveDelay(AppSettings settings, int seconds) => settings.LocalMode ? 0 : seconds;

    private void OnRulesChanged()
    {
        lock (_lock)
        {
            _rulesVersion++;
        }

        Evaluate();
    }

    public void Reevaluate() => Evaluate(force: true);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ticker = TickAsync(stoppingToken);
        await foreach (var signal in _signals.ReadAllAsync(stoppingToken))
        {
            Evaluate(signal);
        }

        await ticker;
    }

    private async Task TickAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            Evaluate();
        }
    }

    internal void Evaluate(ActivitySignal? signal = null, DateTimeOffset? at = null, bool force = false)
    {
        CommittedPresence? committed;
        bool changed;
        lock (_lock)
        {
            if (signal is not null)
            {
                Snapshot = Snapshot.Apply(signal);
            }

            var paused = Paused;
            var inputs = (Snapshot, _rulesVersion, paused);
            var foreground = Snapshot.Foreground;
            changed = force || _inputs?.Paused != paused;
            if (force || _inputs != inputs)
            {
                var classification = _classifier.Classify(Snapshot);
                var domain = foreground?.IsBrowser == true && Snapshot.BrowserDomain is { Length: > 0 } host
                    ? RulePattern.NormalizeHost(host) : null;
                var noTitle = _personalRules.NoTitle;
                var local = TitleFilter.Apply(PresenceResolver.Resolve(Snapshot, classification, paused), noTitle, foreground?.ProcessName, domain);
                // The panel also derives correction fields from the foreground and domain, even while paused.
                changed |= Classification != classification || Local != local || CorrectionChanged(_inputs?.Snapshot, Snapshot);
                Classification = classification;
                Local = local;
                _unrecognized = classification.Layer is RuleLayer.Fallback or RuleLayer.Heuristic && local.Category == classification.Category
                    ? CorrectionTarget.From(Snapshot, classification.AppDisplayName)
                    : null;
                // Pausing only stops sharing; the stats keep what I was actually doing.
                _actual = paused ? TitleFilter.Apply(PresenceResolver.Resolve(Snapshot, classification, paused: false), noTitle, foreground?.ProcessName, domain) : local;
                _inputs = inputs;
            }

            // Even a cache hit must advance detail throttling, browser holds and usage counters.
            var now = at ?? DateTimeOffset.UtcNow;
            var ready = foreground is not null || Local!.State != PresenceState.Other;
            committed = ready ? _debouncer.Offer(Local!, now) : null;
            _unclassified.Record(_unrecognized, now, guessed: Classification!.Layer == RuleLayer.Heuristic ? Classification.Category : null);
            _usage.Recorder.Record(ready ? _actual : null, now, foreground?.ProcessName, Classification.Default, Snapshot.DomainPending, paused);

            var top = _unclassified.Top(TimeSpan.FromMinutes(5), 5);
            var deadline = _debouncer.PendingDeadline;
            changed |= committed is not null || deadline != _lastDeadline || !SameTop(top, _top);
            _top = top;
            _lastDeadline = deadline;
            if (deadline is { } due)
            {
                var delay = due - now + TimeSpan.FromMilliseconds(50);
                _deadline.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
            }
        }

        if (changed)
        {
            LocalChanged?.Invoke();
        }

        if (committed is not null)
        {
            _ = PublishAsync(committed);
        }
    }

    private static bool CorrectionChanged(ActivitySnapshot? previous, ActivitySnapshot current)
    {
        var before = previous?.Foreground;
        var after = current.Foreground;
        if (before?.ProcessName != after?.ProcessName || before?.IsBrowser != after?.IsBrowser
            || previous?.BrowserDomain != current.BrowserDomain)
        {
            return true;
        }

        return after is { IsBrowser: false } && before?.WindowTitle != after.WindowTitle
            && TitleText.Clean(before?.WindowTitle) != TitleText.Clean(after.WindowTitle);
    }

    // The panel displays whole minutes. A new rank or a minute boundary requires a refresh.
    private static bool SameTop(IReadOnlyList<UnclassifiedApp> current, IReadOnlyList<UnclassifiedApp> previous)
    {
        if (current.Count != previous.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = previous[i];
            if (a.Pattern != b.Pattern || a.Kind != b.Kind || a.DisplayName != b.DisplayName
                || (int)a.Today.TotalMinutes != (int)b.Today.TotalMinutes)
            {
                return false;
            }
        }

        return true;
    }

    private async Task OnRoomsChangedAsync()
    {
        Reevaluate();
        await PublishActiveAsync(_debouncer.Current);
    }

    private Task PublishAsync(CommittedPresence committed) => PublishActiveAsync(committed);

    private async Task PublishActiveAsync(CommittedPresence? committed)
    {
        await _publishGate.WaitAsync();
        try
        {
            var selected = _rooms.SelectedRoom?.Id;
            var memberIds = _rooms.Rooms.Select(r => r.Id).ToHashSet();
            _offlined.RemoveWhere(id => !memberIds.Contains(id) || id == selected);
            foreach (var roomId in memberIds)
            {
                if (roomId == selected || !_offlined.Add(roomId))
                {
                    continue;
                }

                if (!await PublishOfflineAsync(roomId))
                {
                    _offlined.Remove(roomId);
                }
            }

            if (selected is null || committed is null)
            {
                return;
            }

            LogPresence(committed);
            var snapshot = PrivacyFilter.ForRoom(committed, _rooms.GetPrivacy(selected.Value)) with { Client = ClientKinds.Current };
            var shared = new SharedPresence(selected.Value, snapshot);
            if (_shared != shared)
            {
                _shared = shared;
                SharedChanged?.Invoke();
            }

            await _hub.TryPublishAsync(Envelope.Create(MessageTypes.PresenceUpdate, selected.Value, snapshot));
        }
        finally
        {
            _publishGate.Release();
        }
    }

    private void LogPresence(CommittedPresence committed)
    {
        string? process;
        RuleLayer? layer;
        lock (_lock)
        {
            process = Snapshot.Foreground?.ProcessName;
            layer = Classification?.Layer;
        }

        var summary = $"{committed.Presence.State}|{committed.Presence.Category}|{layer}|{process}";
        if (summary == _loggedPresence)
        {
            return;
        }

        _loggedPresence = summary;
        _logger.LogInformation(
            "Presence {State} {Category} layer {Layer} process {Process}",
            committed.Presence.State,
            committed.Presence.Category,
            layer,
            process);
    }

    public override void Dispose()
    {
        _personalRules.Changed -= OnRulesChanged;
        _deadline.Dispose();
        base.Dispose();
    }

    /// <summary>The server records the time and tells the room I went offline; it ignores rooms I was not in.</summary>
    private Task<bool> PublishOfflineAsync(Guid roomId) =>
        _hub.TryPublishAsync(Envelope.Create(MessageTypes.PresenceLeave, roomId, new { }));
}

/// <summary>What I sent to a room, as its members see it.</summary>
public sealed record SharedPresence(Guid RoomId, PresenceSnapshot Snapshot);
