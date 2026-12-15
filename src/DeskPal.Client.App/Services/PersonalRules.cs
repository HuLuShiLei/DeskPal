using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Personal;
using DeskPal.Shared.Api;
using DeskPal.Shared.Messaging;
using DeskPal.Shared.Presence;
using Microsoft.Extensions.Logging;

namespace DeskPal.Client.Services;

/// <summary>
/// The account's personal rules and no-title rules. This computer's copy is the one that counts; with account sync on,
/// changes go to the server first and the server's rules replace the copy when they change there. A change made while
/// the server cannot be reached is saved here at once and marked as waiting (<see cref="PendingCount"/>); it is uploaded
/// with its own time once the server answers again, and the server keeps whichever side changed the rule last.
/// </summary>
public sealed class PersonalRules(
    ApiClient api,
    AppSettings settings,
    SettingsStore settingsStore,
    PersonalDataStore store,
    LayeredClassifier classifier,
    UnclassifiedUsage unclassified,
    ILogger<PersonalRules> logger)
{
    /// <summary>Where older versions cached the server's rules; read once to move them into <see cref="PersonalDataStore"/>.</summary>
    private static readonly string LegacyCache = Path.Combine(SettingsStore.Directory, "personal-rules.json");

    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _uploadGate = new(1, 1);
    private readonly HashSet<string> _pending = [];
    private PersonalData _data = PersonalData.Empty;
    private IReadOnlyList<NoTitleRule> _noTitle = [];

    /// <summary>Raised from any thread after the rules changed.</summary>
    public event Action? Changed;

    /// <summary>Raised after a change made on this computer, e.g. to write it to the sync folder.</summary>
    public event Action? Edited;

    public IReadOnlyList<UserRuleDto> Rules => _data.Rules;

    public IReadOnlyList<NoTitleRuleDto> NoTitleItems => _data.NoTitleRules;

    public IReadOnlyList<NoTitleRule> NoTitle => _noTitle;

    public PersonalData Data => _data;

    /// <summary>Changes waiting to be uploaded, one per rule however often it changed; a deletion counts too.</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Loads this computer's copy, moving in what older versions kept elsewhere.</summary>
    public void Load()
    {
        var data = store.Load(settings.UserId);
        var moved = data is null;
        data ??= new PersonalData(new PersonalRuleStore(LegacyCache).Load(settings.UserId), [], []).Sanitize();
        if (settings.NoTitleRules.Count > 0)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var rule in settings.NoTitleRules)
            {
                if (NoTitleRule.Create(rule.Kind, rule.Pattern) is { } valid && data.NoTitleRules.All(r => !r.Rule.SameAs(valid)))
                {
                    data = data.WithNoTitle(new NoTitleRuleDto(valid.Kind, valid.Pattern, now));
                }
            }

            settings.NoTitleRules = [];
            settingsStore.Save(settings);
            moved = true;
        }

        lock (_lock)
        {
            _pending.Clear();
            if (settings.PersonalSync)
            {
                _pending.UnionWith(store.LoadPending(settings.UserId));
            }
        }

        Apply(data, save: moved);
    }

    /// <summary>
    /// Takes the server's rules while account sync is on, after uploading the changes waiting here. While some still
    /// wait (the server cannot be reached), this computer's copy stays as it is.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (!settings.PersonalSync)
        {
            return;
        }

        try
        {
            if (!await UploadPendingAsync())
            {
                return;
            }

            var rules = await api.GetMyRulesAsync();
            var noTitle = await api.GetMyNoTitleRulesAsync();
            lock (_lock)
            {
                // A change made while the rules were loading waits for the next refresh instead of being replaced.
                if (_pending.Count == 0)
                {
                    Apply(new PersonalData(rules, noTitle, _data.Tombstones).Sanitize(), save: true);
                }
            }
        }
        catch (ApiException ex) when (ex.Status == 403)
        {
            SyncTurnedOff();
            Changed?.Invoke();
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Loading personal rules failed ({Status})", ex.Status);
        }
    }

    /// <summary>Called now and then, so changes waiting after a passing server error are uploaded without a reconnect.</summary>
    public Task RetryPendingAsync() => PendingCount > 0 ? RefreshAsync() : Task.CompletedTask;

    /// <summary>Account sync was turned off: the waiting changes stay here as they are and are not uploaded.</summary>
    public void ForgetPending()
    {
        bool had;
        lock (_lock)
        {
            had = _pending.Count > 0;
            _pending.Clear();
            // Also when nothing is loaded: sync turned off elsewhere leaves the file unread at startup.
            store.SavePending(settings.UserId, []);
        }

        if (had)
        {
            Changed?.Invoke();
        }
    }

    public async Task SetAsync(RuleKind kind, string pattern, ActivityCategory category, string? name)
    {
        UserRuleDto? saved = null;
        var queued = false;
        if (settings.PersonalSync)
        {
            (saved, queued) = await OnServerAsync(() => api.UpsertMyRuleAsync(new UpsertUserRuleRequest(kind, pattern, category, name)));
        }

        if (saved is null)
        {
            if (PersonalLimits.CheckRule(kind, pattern, category, out var normalized) is { } error)
            {
                throw Rejected(error);
            }

            if (_data.Rules.All(r => PersonalData.Key(r) != PersonalData.Key(kind, normalized)) && _data.Rules.Count >= PersonalLimits.MaxRules)
            {
                throw Rejected(ApiErrorCodes.RuleLimit, PersonalLimits.MaxRules);
            }

            saved = new UserRuleDto(kind, normalized, category, PersonalLimits.CleanName(name), DateTimeOffset.UtcNow);
        }

        unclassified.Forget(saved.Pattern);
        Update(d => d.WithRule(saved), queued ? PersonalData.Key(saved) : null);
    }

    public async Task DeleteAsync(RuleKind kind, string pattern)
    {
        var queued = false;
        if (settings.PersonalSync)
        {
            (_, queued) = await OnServerAsync(async () =>
            {
                await api.DeleteMyRuleAsync(kind, pattern);
                return string.Empty;
            });
        }

        var normalized = RulePattern.Normalize(kind, pattern);
        Update(d => d.WithoutRule(kind, normalized, DateTimeOffset.UtcNow), queued ? PersonalData.Key(kind, normalized) : null);
    }

    public async Task AddNoTitleAsync(NoTitleRule rule)
    {
        if (_data.NoTitleRules.Any(r => r.Rule.SameAs(rule)))
        {
            return;
        }

        NoTitleRuleDto? saved = null;
        var queued = false;
        if (settings.PersonalSync)
        {
            (saved, queued) = await OnServerAsync(() => api.UpsertMyNoTitleRuleAsync(new UpsertNoTitleRuleRequest(rule.Kind, rule.Pattern)));
        }

        if (saved is null && _data.NoTitleRules.Count >= PersonalLimits.MaxNoTitleRules)
        {
            throw Rejected(ApiErrorCodes.NoTitleLimit, PersonalLimits.MaxNoTitleRules);
        }

        saved ??= new NoTitleRuleDto(rule.Kind, rule.Pattern, DateTimeOffset.UtcNow);
        Update(d => d.WithNoTitle(saved), queued ? PersonalData.Key(saved) : null);
    }

    public async Task RemoveNoTitleAsync(NoTitleRule rule)
    {
        var queued = false;
        if (settings.PersonalSync)
        {
            (_, queued) = await OnServerAsync(async () =>
            {
                await api.DeleteMyNoTitleRuleAsync(rule.Kind, rule.Pattern);
                return string.Empty;
            });
        }

        Update(d => d.WithoutNoTitle(rule, DateTimeOffset.UtcNow), queued ? PersonalData.Key(rule) : null);
    }

    /// <summary>
    /// Replaces this computer's copy with changes that could not reach the server yet (e.g. merged while offline); the
    /// rules under <paramref name="keys"/> are uploaded later like any change made offline.
    /// </summary>
    public void ReplaceWaiting(PersonalData data, IEnumerable<string> keys)
    {
        lock (_lock)
        {
            _pending.UnionWith(keys);
            store.SavePending(settings.UserId, _pending);
            Apply(data.Sanitize(), save: true);
        }

        Edited?.Invoke();
    }

    /// <summary>Replaces this computer's copy, e.g. with what the server keeps after sync was turned on.</summary>
    /// <param name="edited">The result has changes the sync folder does not have yet.</param>
    public void Replace(PersonalData data, bool edited = false)
    {
        lock (_lock)
        {
            Apply(data.Sanitize(), save: true);
        }

        if (edited)
        {
            Edited?.Invoke();
        }
    }

    public void Handle(Envelope envelope)
    {
        if (envelope.Type == MessageTypes.PersonalRulesChanged)
        {
            _ = RefreshAsync();
        }
    }

    /// <returns>
    /// Value: what the server saved; null when the account turned sync off elsewhere, the change is then saved only here.
    /// Queue: the server could not be reached (or earlier changes still wait, which go first); save here and upload later.
    /// </returns>
    private async Task<(T? Value, bool Queue)> OnServerAsync<T>(Func<Task<T>> call)
        where T : class
    {
        if (PendingCount > 0)
        {
            return (null, true);
        }

        try
        {
            return (await call(), false);
        }
        catch (ApiException ex) when (ex.Status == 403)
        {
            SyncTurnedOff();
            return (null, false);
        }
        catch (ApiException ex) when (Unreachable(ex))
        {
            logger.LogInformation("Server unreachable ({Status}); the change waits to be uploaded", ex.Status);
            return (null, true);
        }
    }

    private static bool Unreachable(ApiException ex) => ex.Status == ApiException.Unreachable || ex.Status >= 500;

    /// <summary>Uploads the waiting changes one by one; each carries its own time. Returns false while some still wait.</summary>
    private async Task<bool> UploadPendingAsync()
    {
        await _uploadGate.WaitAsync();
        try
        {
            while (true)
            {
                string key;
                PersonalData data;
                object? sent;
                lock (_lock)
                {
                    if (_pending.Count == 0)
                    {
                        return true;
                    }

                    key = _pending.First();
                    data = _data;
                    sent = StateOf(data, key);
                }

                try
                {
                    await UploadAsync(key, data);
                }
                catch (ApiException ex) when (ex.Status == 403)
                {
                    SyncTurnedOff();
                    return false;
                }
                catch (ApiException ex) when (Unreachable(ex))
                {
                    logger.LogInformation("Uploading waiting personal changes failed ({Status}); trying again later", ex.Status);
                    return false;
                }
                catch (ApiException ex)
                {
                    // Rejected for good (e.g. over the limit): the change stays here only.
                    logger.LogWarning("A waiting personal change was rejected ({Status}); kept on this computer only", ex.Status);
                }

                lock (_lock)
                {
                    // Changed again while this one was on its way: keep it waiting and send the newer state next round.
                    if (!Equals(StateOf(_data, key), sent))
                    {
                        continue;
                    }

                    _pending.Remove(key);
                    store.SavePending(settings.UserId, _pending);
                }

                Changed?.Invoke();
            }
        }
        finally
        {
            _uploadGate.Release();
        }
    }

    /// <summary>The rule, no-title rule or deletion this computer has under <paramref name="key"/>; records compare by value.</summary>
    private static object? StateOf(PersonalData data, string key) =>
        (object?)data.Rules.FirstOrDefault(r => PersonalData.Key(r) == key)
        ?? (object?)data.NoTitleRules.FirstOrDefault(r => PersonalData.Key(r) == key)
        ?? data.Tombstones.FirstOrDefault(t => t.Key == key);

    /// <summary>Sends the rule's current state here: saved with its time, or deleted as of when it was deleted.</summary>
    private async Task UploadAsync(string key, PersonalData data)
    {
        if (data.Rules.FirstOrDefault(r => PersonalData.Key(r) == key) is { } rule)
        {
            await api.UpsertMyRuleAsync(new UpsertUserRuleRequest(rule.Kind, rule.Pattern, rule.Category, rule.Name, rule.UpdatedAt));
        }
        else if (data.NoTitleRules.FirstOrDefault(r => PersonalData.Key(r) == key) is { } noTitle)
        {
            await api.UpsertMyNoTitleRuleAsync(new UpsertNoTitleRuleRequest(noTitle.Kind, noTitle.Pattern, noTitle.UpdatedAt));
        }
        else if (data.Tombstones.FirstOrDefault(t => t.Key == key) is { } gone && key.Split(':', 3) is [var type, var kind, var pattern])
        {
            if (type == "rule" && Enum.TryParse<RuleKind>(kind, out var ruleKind))
            {
                await api.DeleteMyRuleAsync(ruleKind, pattern, gone.DeletedAt);
            }
            else if (type == "noTitle" && Enum.TryParse<NoTitleKind>(kind, out var noTitleKind))
            {
                await api.DeleteMyNoTitleRuleAsync(noTitleKind, pattern, gone.DeletedAt);
            }
        }
    }

    private void SyncTurnedOff()
    {
        logger.LogInformation("Personal sync is off for the account; keeping the rules on this computer");
        settings.PersonalSync = false;
        settingsStore.Save(settings);
        ForgetPending();
    }

    /// <param name="pending">Key of the change to upload later, when the server could not be reached.</param>
    private void Update(Func<PersonalData, PersonalData> change, string? pending = null)
    {
        lock (_lock)
        {
            if (pending is not null && _pending.Add(pending))
            {
                store.SavePending(settings.UserId, _pending);
            }

            Apply(change(_data), save: true);
        }

        Edited?.Invoke();
    }

    private void Apply(PersonalData data, bool save)
    {
        _data = data;
        _noTitle = data.NoTitleRules.Select(r => r.Rule).ToList();
        classifier.SetPersonal(PersonalRuleStore.ToRuleSet(data.Rules));
        if (save)
        {
            store.Save(settings.UserId, data);
        }

        Changed?.Invoke();
    }

    private static ApiException Rejected(string code, int? limit = null) => new(
        ApiErrorText.Describe(code, limit is { } l ? new Dictionary<string, string> { [ApiErrorCodes.LimitArg] = l.ToString(System.Globalization.CultureInfo.InvariantCulture) } : null) ?? code,
        400);
}