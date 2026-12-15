using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;

namespace DeskPal.Server.Data;

public sealed class User
{
    public Guid Id { get; set; }
    public required string UserName { get; set; }
    public required string DisplayName { get; set; }
    public required string PasswordHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>null until the user has answered. Only users who agreed are counted when proposing builtin rules.</summary>
    public bool? ShareUsage { get; set; }

    /// <summary>
    /// Replaced on every sign-in, so the account is signed in on one computer at a time. null until the first sign-in after
    /// this was added; tokens issued before that carry no session and stay valid until then.
    /// </summary>
    public Guid? SessionId { get; set; }

    /// <summary>The user turned on usage stats sync. Salt and key check are opaque to the server; see <see cref="StatsSyncDay"/>.</summary>
    public bool StatsSyncEnabled { get; set; }
    public string? StatsSyncSalt { get; set; }
    public string? StatsSyncKeyCheck { get; set; }

    /// <summary>Last revision given to an uploaded day or settings. Never goes back, even when the days are deleted.</summary>
    public long StatsSyncRevision { get; set; }

    /// <summary>Stats settings that follow the account, encrypted like the days. Only kept while sync is on.</summary>
    public byte[]? StatsSyncSettings { get; set; }
    public long? StatsSyncSettingsRevision { get; set; }

    /// <summary>Minutes without input before the status becomes away. null until set on any computer; one of <see cref="AccountIdle.MinuteOptions"/>.</summary>
    public int? IdleMinutes { get; set; }

    /// <summary>JSON of <see cref="UserPreferences"/>; null until any of them is set.</summary>
    public string? Preferences { get; set; }

    /// <summary>
    /// The user keeps personal rules, no-title rules, away time and preferences on the server. Off by default; turning it
    /// off deletes them here.
    /// </summary>
    public bool PersonalSync { get; set; }
}

/// <summary>One day of a user's usage stats, encrypted on the user's computer. Only kept while the user has sync on.</summary>
public sealed class StatsSyncDay
{
    public Guid UserId { get; set; }
    public DateOnly Date { get; set; }
    public long Revision { get; set; }
    public required byte[] Data { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Room
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public Guid OwnerId { get; set; }
    public int MaxMembers { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    public List<RoomMember> Members { get; set; } = new();
}

public sealed class RoomMember
{
    public Guid RoomId { get; set; }
    public Guid UserId { get; set; }
    public RoomRole Role { get; set; }
    public DateTimeOffset JoinedAt { get; set; }
    public string? PrivacyProfileJson { get; set; }

    /// <summary>
    /// Last time this member was in the room: written when the member first publishes to it on a connection and when
    /// the member leaves it (switches room, chooses no room, disconnects). Members see it as how long ago this member
    /// was in the room. null until the member enters the room; deleted with the membership.
    /// </summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    public Room? Room { get; set; }
    public User? User { get; set; }
}

public sealed class RoomBan
{
    public Guid RoomId { get; set; }
    public Guid UserId { get; set; }
    public Guid BannedBy { get; set; }
    public DateTimeOffset BannedAt { get; set; }
}

/// <summary>The blocker and the blocked member stop seeing each other's presence in this room. Only the blocker knows.</summary>
public sealed class RoomBlock
{
    public Guid RoomId { get; set; }
    public Guid BlockerId { get; set; }
    public Guid BlockedId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// The blocker's last time in the room as the blocked member keeps seeing it, fixed when blocking: the block time
    /// when the blocker was in the room, else the blocker's <see cref="RoomMember.LastSeenAt"/>. null when there was
    /// none. It never moves afterwards, so the blocked member cannot tell the blocker is still around.
    /// </summary>
    public DateTimeOffset? BlockerLastSeenAt { get; set; }
}

/// <summary>One per room, created with the room. Valid until the owner generates a new one or the room is dissolved.</summary>
public sealed class RoomInvite
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public required string Code { get; set; }
    public Guid CreatedBy { get; set; }
}

/// <summary>Required to register when Auth:RequireSignupInvite is on. Registers one account, never expires, admins can revoke it while unused.</summary>
public sealed class SignupInvite
{
    public Guid Id { get; set; }
    public required string Code { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? UsedBy { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class BuiltinRule
{
    public int Id { get; set; }
    public RuleKind Kind { get; set; }
    public required string Pattern { get; set; }
    public ActivityCategory Category { get; set; }
    public string? Name { get; set; }

    /// <summary>JSON object of names in other languages, e.g. {"en":"WeChat"}.</summary>
    public string? Names { get; set; }
}

public sealed class UserRule
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public RuleKind Kind { get; set; }
    public required string Pattern { get; set; }
    public ActivityCategory Category { get; set; }
    public string? Name { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An app, site or title keyword whose titles the user keeps out of the live status and the stats. Only kept while personal sync is on.</summary>
public sealed class UserNoTitleRule
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public NoTitleKind Kind { get; set; }
    public required string Pattern { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A personal rule for an app, reported by an account that shares usage data but keeps its personal data off the server. Only for builtin rule candidates.</summary>
public sealed class SharedRuleReport
{
    public Guid UserId { get; set; }
    public required string Pattern { get; set; }
    public ActivityCategory Category { get; set; }
    public string? Name { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
}

/// <summary>Latest report per user and app. Only foreground minutes of one day, no titles or times of use.</summary>
public sealed class UnknownAppReport
{
    public Guid UserId { get; set; }
    public RuleKind Kind { get; set; }
    public required string Pattern { get; set; }
    public string? DisplayName { get; set; }
    public int Minutes { get; set; }
    public DateTimeOffset ReportedAt { get; set; }

    /// <summary>Category the client guessed without a rule; null when the app fell back to Other.</summary>
    public ActivityCategory? Guessed { get; set; }
}

public sealed class AppMeta
{
    public required string Key { get; set; }
    public required string Value { get; set; }
}
