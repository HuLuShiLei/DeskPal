using DeskPal.Client.Core.Personal;
using DeskPal.Client.Core.Presence;
using DeskPal.Client.Core.Usage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DeskPal.Client.Services;

/// <summary>
/// The first time an account is used on a computer that has records from local mode (usage stats, personal rules,
/// no-title rules kept under <see cref="AppSettings.LocalUserId"/>), asks once whether to merge them into the account.
/// Merging happens only here; whether the result uploads follows the account's two sync switches. The local records
/// stay. Answering 「不并入」 counts as asked; a merge that fails does not, so the next sign-in asks again.
/// </summary>
public sealed class LocalMergeService
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly UsageService _usage;
    private readonly PersonalDataStore _personalStore;
    private readonly PersonalDataService _personal;
    private readonly ILogger<LocalMergeService> _logger;
    private readonly Lock _lock = new();
    private string? _question;
    private bool _answered;
    private bool _counting;

    public LocalMergeService(
        AppSettings settings,
        SettingsStore store,
        UsageService usage,
        PersonalDataStore personalStore,
        PersonalDataService personal,
        ILogger<LocalMergeService> logger)
    {
        _settings = settings;
        _store = store;
        _usage = usage;
        _personalStore = personalStore;
        _personal = personal;
        _logger = logger;
        if (ShouldLook(settings))
        {
            // Counting the days reads the whole local database; not on the thread that builds the panel.
            _counting = true;
            _ = Task.Run(() =>
            {
                string? question = null;
                try
                {
                    question = Look();
                }
                finally
                {
                    lock (_lock)
                    {
                        if (!_answered)
                        {
                            _question = question;
                        }

                        _counting = false;
                    }

                    // Also when there is nothing to ask: the page waits for this before its other dialogs.
                    Changed?.Invoke();
                }
            });
        }
    }

    /// <summary>Raised from any thread once the question is ready.</summary>
    public event Action? Changed;

    /// <summary>The question's text with the counts and the account's name; null when there is nothing to ask.</summary>
    public string? Question
    {
        get
        {
            lock (_lock)
            {
                return _question;
            }
        }
    }

    /// <summary>Still counting the local records; the question may follow.</summary>
    public bool Counting
    {
        get
        {
            lock (_lock)
            {
                return _counting;
            }
        }
    }

    /// <summary>The local records as they would be merged.</summary>
    public sealed record LocalRecords(int Days, int Rules, int NoTitle)
    {
        public bool Empty => Days == 0 && Rules == 0 && NoTitle == 0;
    }

    /// <summary>Signed in with an account this computer has not asked about yet.</summary>
    internal static bool ShouldLook(AppSettings settings) =>
        !settings.LocalMode
        && settings.UserId != Guid.Empty
        && settings.UserId != AppSettings.LocalUserId
        && !settings.LocalMergeAsked.Contains(settings.UserId);

    /// <summary>The question's text, or null when the local records are empty. Lines with nothing are left out.</summary>
    public static string? Text(LocalRecords records, string accountName)
    {
        if (records.Empty)
        {
            return null;
        }

        var lines = new List<string>();
        if (records.Days > 0)
        {
            lines.Add(UiLanguage.Format(Strings.LocalMerge_Stats, PresenceFormatter.Days(records.Days)));
        }

        if (records.Rules > 0)
        {
            lines.Add(UiLanguage.Format(Strings.LocalMerge_Rules, records.Rules));
        }

        if (records.NoTitle > 0)
        {
            lines.Add(UiLanguage.Format(Strings.LocalMerge_NoTitle, records.NoTitle));
        }

        return UiLanguage.Format(Strings.LocalMerge_Message, string.Join("\n", lines), accountName);
    }

    /// <summary>Reads what local mode left on this computer.</summary>
    public LocalRecords Count()
    {
        var personal = _personalStore.Load(AppSettings.LocalUserId) ?? PersonalData.Empty;
        var days = 0;
        var path = _usage.PathFor(AppSettings.LocalUserId);
        if (File.Exists(path))
        {
            using var db = new SqliteUsageStore(path, _settings.DeviceId);
            days = db.Dates().Count;
        }

        return new LocalRecords(days, personal.Rules.Count, personal.NoTitleRules.Count);
    }

    /// <summary>「并入」: imports the local usage stats and merges the personal data. Returns the error to show, or null.</summary>
    public async Task<string?> MergeAsync()
    {
        Close();
        try
        {
            var path = _usage.PathFor(AppSettings.LocalUserId);
            if (File.Exists(path))
            {
                var export = await Task.Run(() =>
                {
                    using var db = new SqliteUsageStore(path, _settings.DeviceId);
                    return db.Export(DateTimeOffset.UtcNow);
                });
                var imported = await Task.Run(() => _usage.Import(export));
                _logger.LogInformation("Merged local usage: {Segments} segments, {Rollups} totals", imported.Segments, imported.Rollups);
            }

            if (_personalStore.Load(AppSettings.LocalUserId) is { } local)
            {
                await _personal.MergeLocalAsync(local);
            }
        }
        catch (Exception ex) when (ex is ApiException or IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            _logger.LogWarning("Merging the local records failed ({Type})", ex.GetType().Name);
            return ex is ApiException api
                ? UiLanguage.Format(Strings.LocalMerge_Failed, api.Message.TrimEnd('。', '.'))
                : Strings.LocalMerge_FailedNoReason;
        }

        Asked();
        return null;
    }

    /// <summary>「不并入」 or Esc: nothing changes, and this account is not asked again on this computer.</summary>
    public void Skip()
    {
        Close();
        Asked();
    }

    private string? Look()
    {
        try
        {
            return Text(Count(), _settings.DisplayName ?? _settings.UserName ?? "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            _logger.LogWarning("Reading the local records failed ({Type})", ex.GetType().Name);
            return null;
        }
    }

    private void Close()
    {
        lock (_lock)
        {
            _answered = true;
            _question = null;
        }
    }

    private void Asked()
    {
        if (!_settings.LocalMergeAsked.Contains(_settings.UserId))
        {
            _settings.LocalMergeAsked = [.. _settings.LocalMergeAsked, _settings.UserId];
            _store.Save(_settings);
        }
    }
}
