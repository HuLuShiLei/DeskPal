namespace DeskPal.Shared.Api;

/// <param name="SignupCode">Required when the server has Auth:RequireSignupInvite on; ignored otherwise.</param>
public sealed record RegisterRequest(string UserName, string DisplayName, string Password, string? SignupCode = null);

public sealed record LoginRequest(string UserName, string Password);

/// <param name="ShareUsage">null until the user has answered whether to share usage data.</param>
/// <param name="IsAdmin">Listed in the server's Auth:AdminUserNames; may create signup invites.</param>
/// <param name="IdleMinutes">null until the account has chosen one. One of <see cref="AccountIdle.MinuteOptions"/>.</param>
/// <param name="Preferences">null until any of them is set on any computer.</param>
/// <param name="PersonalSync">The account keeps personal rules, no-title rules, away time and preferences on the server. Off: <paramref name="IdleMinutes"/> and <paramref name="Preferences"/> are null.</param>
/// <param name="SignupInvitesEnabled">The server has Auth:RequireSignupInvite on, so admins can manage signup invites. Read from the current configuration on every response.</param>
public sealed record AuthResponse(string Token, Guid UserId, string UserName, string DisplayName, bool? ShareUsage = null, bool IsAdmin = false, int? IdleMinutes = null, UserPreferences? Preferences = null, bool PersonalSync = false, bool SignupInvitesEnabled = false);

public sealed record UpdateDisplayNameRequest(string DisplayName);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record DeleteAccountRequest(string Password);

public sealed record SetIdleMinutesRequest(int Minutes);

/// <summary>
/// Body of a failed request. The server sends no text the user reads: the client turns <paramref name="Code"/> into a message in its own language.
/// </summary>
/// <param name="Code">One of <see cref="ApiErrorCodes"/>.</param>
/// <param name="Args">Values the message needs, e.g. <c>limit</c> for <see cref="ApiErrorCodes.RoomFull"/>.</param>
public sealed record ApiError(string Code, IReadOnlyDictionary<string, string>? Args = null);

/// <summary>A signup invite as the admin sees it. Revoked invites are not listed.</summary>
/// <param name="UsedAt">null while unused.</param>
public sealed record SignupInviteDto(string Code, DateTimeOffset CreatedAt, DateTimeOffset? UsedAt = null, string? UsedByUserName = null, string? UsedByDisplayName = null)
{
    /// <summary>Values of the <c>status</c> query parameter of GET /api/admin/signup-invites. Absent lists both.</summary>
    public const string StatusUnused = "unused";
    public const string StatusUsed = "used";

    /// <param name="used">null for both, otherwise whether to list used invites.</param>
    /// <returns>false when <paramref name="status"/> is not one of the values above.</returns>
    public static bool TryParseStatus(string? status, out bool? used)
    {
        used = status switch
        {
            null or "" => null,
            StatusUnused => false,
            StatusUsed => true,
            _ => null,
        };
        return status is null or "" or StatusUnused or StatusUsed;
    }
}