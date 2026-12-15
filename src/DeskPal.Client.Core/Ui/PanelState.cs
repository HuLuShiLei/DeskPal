using DeskPal.Client.Core.Localization;
using DeskPal.Client.Core.Presence;
using DeskPal.Client.Core.Usage;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;

namespace DeskPal.Client.Core.Ui;

/// <summary>
/// Everything the HTML panel shows. Pushed to the page as one JSON message; the page only lays it out.
/// Field names are mirrored in web/src/bridge.ts.
/// </summary>
/// <param name="Locale">zh-CN or en: the language of the text in this state. The page switches its own text to match.</param>
/// <param name="SignupInvites">Show the signup invites page: an admin on a server that requires signup invites.</param>
/// <param name="LocalMerge">
/// The first time this account is used on a computer with records from local mode: the question whether to merge them,
/// counts and account name included. The page asks once, before the other dialogs. null otherwise.
/// </param>
/// <param name="LocalMergeCounting">
/// Still counting the local records for <see cref="LocalMerge"/>; the page holds its other dialogs until this is false.
/// </param>
/// <param name="Local">
/// Using DeskPal without signing in (local mode, shown as 「未登录」): no server, no rooms. The page hides what only an account
/// has and shows the sign-in card on the rooms page and in Settings; <see cref="Connection"/> is not shown.
/// </param>
public sealed record PanelState(
    ConnectionView Connection,
    MeView Me,
    IReadOnlyList<RoomItem> Rooms,
    Guid? SelectedRoomId,
    string? EmptyHint,
    IReadOnlyList<MemberItem> Members,
    PrivacyView? Privacy,
    CorrectionView Correction,
    SettingsView Settings,
    IReadOnlyList<MyRuleItem> MyRules,
    IReadOnlyList<UnclassifiedItem> Unclassified,
    WhatsNewView? WhatsNew = null,
    UsageView? Usage = null,
    string Locale = UiLanguage.Chinese,
    IReadOnlyList<NoTitleItem>? NoTitleRules = null,
    bool SignupInvites = false,
    bool Local = false,
    string? LocalMerge = null,
    bool LocalMergeCounting = false);

public sealed record ConnectionView(bool Connected, string Text);

/// <param name="View">What the room currently gets (the committed presence, filtered by my privacy in the selected room); the local presence before the first commit. Unfiltered when there is no room.</param>
/// <param name="Source">How the current app was recognized. Shown on hover.</param>
/// <param name="Pending">A newer local presence waiting to become stable, filtered the same way; null when nothing is waiting.</param>
/// <param name="Meta">How long the current status has lasted.</param>
/// <param name="Full">My own category, app and title without the privacy filter. Shown only to me on hover; null when there is no category.</param>
/// <param name="Client">This computer's client, one of <see cref="ClientKinds"/>.</param>
/// <param name="SeenAs">While sharing is paused in a room: what its members see instead (away). null otherwise.</param>
public sealed record MeView(
    string DisplayName,
    PresenceView View,
    string? Source,
    string? Visible,
    bool Paused,
    PendingView? Pending = null,
    string? Meta = null,
    string? Full = null,
    Guid UserId = default,
    string? Client = null,
    string? SeenAs = null);

/// <param name="RemainingMs">Time left when the state was built. The page counts down from here.</param>
/// <param name="TotalSeconds">The full stable interval, for the progress bar.</param>
public sealed record PendingView(PresenceView View, int RemainingMs, int TotalSeconds, string? Full = null);

/// <param name="OnlineCount">Online members of the selected room, me included; null for other rooms and while not connected.</param>
/// <param name="Joined">When I joined this room, e.g. "11 月 12 日加入".</param>
public sealed record RoomItem(Guid Id, string Name, bool IsOwner, int MemberCount, int MaxMembers, int? OnlineCount = null, string? Joined = null);

/// <param name="Pinned">Shown as a card on the desktop.</param>
/// <param name="Blocked">I blocked this member: neither of us sees the other's presence. The member is not told.</param>
/// <param name="ShareStats">The member shares usage stats, is online in this room, and is not blocked, so "查看统计" is shown. Clears with the offline status.</param>
/// <param name="Client">The client the member is signed in with, one of <see cref="ClientKinds"/>; null when offline, blocked, or on an older client.</param>
/// <param name="Joined">When the member joined this room, e.g. "11 月 12 日加入".</param>
/// <param name="Trailing">Listed with the offline and blocked members at the bottom. Someone who just went offline stays in place for <see cref="MemberOrder.OfflineDelay"/>.</param>
public sealed record MemberItem(Guid UserId, string Name, bool IsOwner, bool Online, PresenceView View, string Meta, bool Pinned = false, bool Blocked = false, bool ShareStats = false, string? Client = null, string? Joined = null, bool Trailing = false);

public sealed record Option<T>(T Value, string Name);

public sealed record PrivacyRow(ActivityCategory Category, string Name, PrivacyLevel Level);

/// <param name="ShareStats">Room members may view my usage stats, at the detail of the rows.</param>
/// <param name="StatsDays">How many recent days they may view.</param>
/// <param name="SharePausedStats">They also see what I did while sharing was paused; otherwise that time shows as paused.</param>
public sealed record PrivacyView(
    IReadOnlyList<PrivacyRow> Rows,
    IReadOnlyList<Option<PrivacyLevel>> Levels,
    bool ShareStats = false,
    int StatsDays = PrivacyProfile.DefaultStatsDays,
    IReadOnlyList<Option<int>>? DayOptions = null,
    bool SharePausedStats = false);

/// <summary>Settings of my own usage stats, shown on the stats page.</summary>
/// <param name="Viewers">Who viewed my stats in the last 7 days, latest first.</param>
/// <param name="Sync">Copy of the stats kept on the server; null when the account may not use it.</param>
/// <param name="Folder">Sync through a folder the user's cloud drive or sync app copies. Only one of the two can be on.</param>
public sealed record UsageView(IReadOnlyList<StatsViewerItem> Viewers, UsageSyncView? Sync = null, UsageFolderView? Folder = null);

/// <param name="Path">The chosen folder, when on.</param>
/// <param name="Unavailable">On, but the folder cannot be reached right now.</param>
public sealed record UsageFolderView(bool Enabled, string? Path, bool Unavailable);

/// <param name="Enabled">Sync is on for the account.</param>
/// <param name="NeedsPin">On, but this computer still needs the PIN.</param>
/// <param name="Error">Why the last sync failed, when the user can do something about it (e.g. a day over the size limit).</param>
public sealed record UsageSyncView(bool Enabled, bool NeedsPin, string? Error = null);

/// <summary>An app, process, site or title keyword whose title is hidden from rooms, the home page and stats.</summary>
public sealed record NoTitleItem(NoTitleKind Kind, string Pattern, string Label);

public sealed record StatsViewerItem(string Name, string Room, string When);

/// <param name="Target">App or site the correction applies to; null when nothing is recognized yet.</param>
/// <param name="Personal">The current result comes from my own rule, so it can be reset to the default.</param>
/// <param name="Title">Window title of the desktop app in front, offered as the keyword of a rule for some titles; null for browsers.</param>
/// <param name="Keyword">Keyword of my rule for some titles that the current result comes from, or null.</param>
public sealed record CorrectionView(string? Target, ActivityCategory Current, IReadOnlyList<Option<ActivityCategory>> Options, bool Personal, string? Title = null, string? Keyword = null);

/// <summary>One of my personal rules, listed in the settings.</summary>
/// <param name="Shown">What the rule matches, as shown under its name: the keyword of a rule for some titles, otherwise the pattern.</param>
public sealed record MyRuleItem(RuleKind Kind, string Pattern, string Name, string KindName, ActivityCategory Category, string CategoryName, string Shown = "");

/// <summary>An app used today that no rule recognized. Shown on the status page so the user can classify it.</summary>
public sealed record UnclassifiedItem(RuleKind Kind, string Pattern, string Name, string Today);

/// <summary>Shown once after an update: the changelog items this computer has not seen yet.</summary>
public sealed record WhatsNewView(string Title, string Summary, IReadOnlyList<WhatsNewSection> Sections);

public sealed record WhatsNewSection(string Version, IReadOnlyList<string> Items);

/// <param name="Server">The server this account signed in to, normalized. Read-only in Settings; changed on the login page.</param>
/// <param name="ServerShown">The same address as shown: without https://, see <see cref="ServerAddress.Shown"/>.</param>
public sealed record SettingsView(
    bool AutoStart,
    bool Topmost,
    bool ReceiveBeta,
    bool UpdateReady,
    string Version,
    string UserName,
    string? UpdateActivity,
    bool? ShareUsage = null,
    string Theme = "system",
    string CloseAction = "ask",
    string Language = UiLanguage.FollowSystem,
    bool IsAdmin = false,
    int IdleMinutes = AccountIdle.DefaultMinutes,
    int SwitchDelaySeconds = SwitchDelay.DefaultSeconds,
    PersonalView? Personal = null,
    PluginsView? Plugins = null,
    string Server = "",
    string ServerShown = "");

/// <summary>
/// The plugin list: where the window, the browser's site, idle, lock and media come from. Ordered like a mod list;
/// for each capability the first enabled plugin that supplies it is used. null only in tests and old fixtures.
/// </summary>
/// <param name="Unprovided">Capabilities no enabled plugin supplies right now (names as in <see cref="Providers.ProviderCapabilities"/>).</param>
/// <param name="Folder">Where the user's own plugins go.</param>
public sealed record PluginsView(IReadOnlyList<PluginView> Items, IReadOnlyList<string> Unprovided, string Folder);

/// <param name="Id">official:windows, official:macos, official:linux, or user:&lt;file name&gt;.</param>
/// <param name="Official">Comes with DeskPal (like the base game and its DLC in a mod list) rather than from the user.</param>
/// <param name="Provides">Capabilities the plugin supplies.</param>
/// <param name="Owns">The part of <paramref name="Provides"/> it is actually used for; the rest is covered by a plugin above it.</param>
/// <param name="State">disabled, starting, running or failed.</param>
/// <param name="Notes">Status lines; the panel translates <see cref="PluginNote.Key"/>.</param>
/// <param name="Actions">Buttons the plugin offers, by id; the panel translates them.</param>
/// <param name="Apps">Process names its detail covers. "detail" is in <paramref name="Owns"/> while its title is shown.</param>
public sealed record PluginView(
    string Id,
    string Name,
    string? Version,
    bool Official,
    bool Enabled,
    IReadOnlyList<string> Provides,
    IReadOnlyList<string> Owns,
    string State,
    IReadOnlyList<PluginNote> Notes,
    IReadOnlyList<string> Actions,
    IReadOnlyList<string> Apps);

/// <param name="Key">Translation key, for example linux.needsExtension or plugin.error.</param>
/// <param name="Text">Untranslated detail put into the sentence: an error message, a desktop or browser name.</param>
/// <param name="Tone">info or warn.</param>
public sealed record PluginNote(string Key, string? Text = null, string Tone = "info");

/// <summary>Where the personal rules, no-title rules and preferences are kept besides this computer.</summary>
/// <param name="AccountSync">Synced with the account on the server.</param>
/// <param name="Folder">The sync folder, when on. Off while account sync is on.</param>
/// <param name="FolderUnavailable">The folder is set but cannot be reached right now.</param>
/// <param name="Pending">With account sync on: how many changes wait to be uploaded, shown under 「同步到账号」; null when none.</param>
public sealed record PersonalView(bool AccountSync, string? Folder = null, bool FolderUnavailable = false, string? Pending = null)
{
    /// <summary>The <see cref="Pending"/> text for <paramref name="count"/> waiting changes.</summary>
    public static string? PendingText(bool accountSync, int count) =>
        !accountSync || count <= 0 ? null : count == 1 ? Strings.Personal_PendingUploadOne : UiLanguage.Format(Strings.Personal_PendingUpload, count);
}
