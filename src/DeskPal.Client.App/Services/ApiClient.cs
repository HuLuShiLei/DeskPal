using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using DeskPal.Shared;
using DeskPal.Shared.Api;

namespace DeskPal.Client.Services;

public sealed class ApiException(string message, int status, Exception? inner = null, string? code = null) : Exception(message, inner)
{
    /// <summary><see cref="Status"/> of a request that could not reach the server (no connection, time limit).</summary>
    public const int Unreachable = 0;

    /// <summary><see cref="Status"/> when no server address is saved, so no request was sent. Not the same as <see cref="Unreachable"/>.</summary>
    public const int NoServer = -1;

    /// <summary>
    /// <see cref="Status"/> of a signed-in request made in local mode (<see cref="AppSettings.LocalMode"/>): nothing is sent.
    /// The panel hides everything that needs the server, so this only guards against a missed call.
    /// </summary>
    public const int LocalMode = -2;

    /// <summary>The HTTP status, or <see cref="Unreachable"/> / <see cref="NoServer"/> / <see cref="LocalMode"/>.</summary>
    public int Status { get; } = status;

    /// <summary>The server's <see cref="ApiErrorCodes"/> value; null when the reply had no <see cref="ApiError"/> body.</summary>
    public string? Code { get; } = code;
}

/// <summary>What <see cref="ApiClient.ProbeAsync"/> found at an address.</summary>
public enum ServerProbe
{
    DeskPal,

    /// <summary>No connection, no answer within the time limit, or a 5xx.</summary>
    Unreachable,

    /// <summary>Answered, but not as a DeskPal server: a 4xx, not JSON, or another product.</summary>
    NotDeskPal,

    /// <summary>
    /// Answered with a redirect (3xx), usually http sent on to https. Not followed: the address typed would be saved
    /// while the server lives elsewhere, and a later sign-in POST answered with 301 or 302 would be resent as GET.
    /// </summary>
    Redirected,
}

/// <param name="handler">Only tests pass one.</param>
public sealed class ApiClient(AppSettings settings, HttpMessageHandler? handler = null)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http = new(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Does not follow redirects, see <see cref="ServerProbe.Redirected"/>.</summary>
    private readonly HttpClient _probe = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false }, disposeHandler: handler is null);

    /// <summary>A signed-in request was rejected: the account signed in on another computer, or the token expired.</summary>
    public event Action? Unauthorized;

    public Task<AuthResponse> RegisterAsync(RegisterRequest req) => SendAsync<AuthResponse>(HttpMethod.Post, "/api/auth/register", req, auth: false);

    public Task<AuthResponse> LoginAsync(LoginRequest req) => SendAsync<AuthResponse>(HttpMethod.Post, "/api/auth/login", req, auth: false);

    public Task<AuthResponse> MeAsync() => SendAsync<AuthResponse>(HttpMethod.Get, "/api/me");

    public Task SetIdleMinutesAsync(int minutes) =>
        SendAsync<object?>(HttpMethod.Put, "/api/me/idle-minutes", new SetIdleMinutesRequest(minutes));

    public Task<UserPreferences> UpdatePreferencesAsync(UserPreferences change) =>
        SendAsync<UserPreferences>(HttpMethod.Patch, "/api/me/preferences", change);

    public Task<AuthResponse> UpdateDisplayNameAsync(string displayName) =>
        SendAsync<AuthResponse>(HttpMethod.Put, "/api/me/displayName", new UpdateDisplayNameRequest(displayName));

    public Task ChangePasswordAsync(string currentPassword, string newPassword) =>
        SendAsync<object?>(HttpMethod.Put, "/api/me/password", new ChangePasswordRequest(currentPassword, newPassword));

    public Task DeleteAccountAsync(string password) =>
        SendAsync<object?>(HttpMethod.Post, "/api/me/delete", new DeleteAccountRequest(password));

    /// <param name="status"><see cref="SignupInviteDto.StatusUnused"/> or <see cref="SignupInviteDto.StatusUsed"/>.</param>
    public Task<List<SignupInviteDto>> GetSignupInvitesAsync(string status) =>
        SendAsync<List<SignupInviteDto>>(HttpMethod.Get, $"/api/admin/signup-invites?status={Uri.EscapeDataString(status)}");

    public Task<SignupInviteDto> CreateSignupInviteAsync() => SendAsync<SignupInviteDto>(HttpMethod.Post, "/api/admin/signup-invites", new { });

    public Task RevokeSignupInviteAsync(string code) =>
        SendAsync<object?>(HttpMethod.Delete, $"/api/admin/signup-invites/{Uri.EscapeDataString(code)}");

    public Task<List<RoomDto>> GetRoomsAsync() => SendAsync<List<RoomDto>>(HttpMethod.Get, "/api/rooms");

    public Task<RoomDto> CreateRoomAsync(string name) => SendAsync<RoomDto>(HttpMethod.Post, "/api/rooms", new CreateRoomRequest(name));

    public Task<RoomDto> RenameRoomAsync(Guid roomId, string name) =>
        SendAsync<RoomDto>(HttpMethod.Put, $"/api/rooms/{roomId}", new RenameRoomRequest(name));

    public Task<InviteDto> GetInviteAsync(Guid roomId) => SendAsync<InviteDto>(HttpMethod.Get, $"/api/rooms/{roomId}/invite");

    public Task<InviteDto> CreateInviteAsync(Guid roomId) => SendAsync<InviteDto>(HttpMethod.Post, $"/api/rooms/{roomId}/invites", new { });

    public Task<RoomDto> JoinRoomAsync(string code) => SendAsync<RoomDto>(HttpMethod.Post, "/api/rooms/join", new JoinRoomRequest(code));

    public Task LeaveRoomAsync(Guid roomId) => SendAsync<object>(HttpMethod.Post, $"/api/rooms/{roomId}/leave", new { });

    public Task KickMemberAsync(Guid roomId, Guid userId) =>
        SendAsync<object>(HttpMethod.Post, $"/api/rooms/{roomId}/kick", new KickMemberRequest(userId));

    public Task BlockMemberAsync(Guid roomId, Guid userId) =>
        SendAsync<object?>(HttpMethod.Post, $"/api/rooms/{roomId}/blocks", new BlockMemberRequest(userId));

    public Task UnblockMemberAsync(Guid roomId, Guid userId) => SendAsync<object?>(HttpMethod.Delete, $"/api/rooms/{roomId}/blocks/{userId}");

    public Task<RoomDto> TransferOwnerAsync(Guid roomId, Guid newOwner) =>
        SendAsync<RoomDto>(HttpMethod.Post, $"/api/rooms/{roomId}/transfer", new TransferOwnerRequest(newOwner));

    public Task DissolveRoomAsync(Guid roomId) => SendAsync<object>(HttpMethod.Delete, $"/api/rooms/{roomId}");

    public Task<PrivacyProfileDto> GetPrivacyAsync(Guid roomId) => SendAsync<PrivacyProfileDto>(HttpMethod.Get, $"/api/rooms/{roomId}/privacy");

    public Task<PrivacyProfileDto> SetPrivacyAsync(Guid roomId, PrivacyProfileDto dto) =>
        SendAsync<PrivacyProfileDto>(HttpMethod.Put, $"/api/rooms/{roomId}/privacy", dto);

    public Task<BuiltinRulesResponse> GetBuiltinRulesAsync(int knownVersion) =>
        SendAsync<BuiltinRulesResponse>(HttpMethod.Get, $"/api/rules/builtin?version={knownVersion}");

    public Task<List<UserRuleDto>> GetMyRulesAsync() => SendAsync<List<UserRuleDto>>(HttpMethod.Get, "/api/me/rules");

    public Task<UserRuleDto> UpsertMyRuleAsync(UpsertUserRuleRequest req) => SendAsync<UserRuleDto>(HttpMethod.Put, "/api/me/rules", req);

    /// <param name="deletedAt">For a deletion uploaded later, see <see cref="UpsertUserRuleRequest.UpdatedAt"/>.</param>
    public Task DeleteMyRuleAsync(RuleKind kind, string pattern, DateTimeOffset? deletedAt = null) =>
        SendAsync<object?>(HttpMethod.Delete, $"/api/me/rules?kind={kind}&pattern={Uri.EscapeDataString(pattern)}{At(deletedAt)}");

    public Task<List<NoTitleRuleDto>> GetMyNoTitleRulesAsync() => SendAsync<List<NoTitleRuleDto>>(HttpMethod.Get, "/api/me/no-title-rules");

    public Task<NoTitleRuleDto> UpsertMyNoTitleRuleAsync(UpsertNoTitleRuleRequest req) => SendAsync<NoTitleRuleDto>(HttpMethod.Put, "/api/me/no-title-rules", req);

    public Task DeleteMyNoTitleRuleAsync(NoTitleKind kind, string pattern, DateTimeOffset? deletedAt = null) =>
        SendAsync<object?>(HttpMethod.Delete, $"/api/me/no-title-rules?kind={kind}&pattern={Uri.EscapeDataString(pattern)}{At(deletedAt)}");

    public Task<PersonalDataDto> EnablePersonalSyncAsync(PersonalDataDto local) => SendAsync<PersonalDataDto>(HttpMethod.Post, "/api/me/personal-sync", local);

    public Task DisablePersonalSyncAsync() => SendAsync<object?>(HttpMethod.Delete, "/api/me/personal-sync");

    public Task SetSharingAsync(bool enabled) => SendAsync<object>(HttpMethod.Put, "/api/me/sharing", new SetSharingRequest(enabled));

    public Task ReportUsageAsync(UsageReportRequest req) => SendAsync<object>(HttpMethod.Post, "/api/me/usage", req);

    public Task<StatsSyncStatusDto> GetStatsSyncAsync() => SendAsync<StatsSyncStatusDto>(HttpMethod.Get, "/api/me/stats-sync");

    public Task<StatsSyncStatusDto> EnableStatsSyncAsync(EnableStatsSyncRequest req) => SendAsync<StatsSyncStatusDto>(HttpMethod.Put, "/api/me/stats-sync", req);

    public Task DisableStatsSyncAsync() => SendAsync<object?>(HttpMethod.Delete, "/api/me/stats-sync");

    public Task<StatsSyncDayInfo> UploadStatsDayAsync(DateOnly date, byte[] data) =>
        SendAsync<StatsSyncDayInfo>(HttpMethod.Put, $"/api/me/stats-sync/days/{DayPath(date)}", new UploadStatsDayRequest(Convert.ToBase64String(data)));

    public Task<StatsSyncDayDto> DownloadStatsDayAsync(DateOnly date) => SendAsync<StatsSyncDayDto>(HttpMethod.Get, $"/api/me/stats-sync/days/{DayPath(date)}");



    /// <summary>
    /// Asks <paramref name="serverUrl"/> (already normalized) for <c>/api/server-info</c> before the login page keeps it,
    /// so a mistyped address or another website is not saved.
    /// </summary>
    public async Task<ServerProbe> ProbeAsync(string serverUrl) => (await ProbeInfoAsync(serverUrl)).Result;

    /// <summary>Same as <see cref="ProbeAsync"/>; <c>Info</c> is the server's answer when it is <see cref="ServerProbe.DeskPal"/>.</summary>
    public async Task<(ServerProbe Result, ServerInfoDto? Info)> ProbeInfoAsync(string serverUrl)
    {
        using var timeout = new CancellationTokenSource(ProbeTimeout);
        try
        {
            using var response = await _probe.GetAsync(serverUrl + ServerInfoDto.Path, timeout.Token);
            if ((int)response.StatusCode >= 500)
            {
                return (ServerProbe.Unreachable, null);
            }

            if ((int)response.StatusCode is >= 300 and < 400)
            {
                return (ServerProbe.Redirected, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (ServerProbe.NotDeskPal, null);
            }

            var info = await response.Content.ReadFromJsonAsync<ServerInfoDto>(DeskPalJson.Options, timeout.Token);
            return info?.Product == ServerInfoDto.ProductName ? (ServerProbe.DeskPal, info) : (ServerProbe.NotDeskPal, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (ServerProbe.Unreachable, null);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return (ServerProbe.NotDeskPal, null);
        }
    }

    private static string At(DateTimeOffset? deletedAt) =>
        deletedAt is { } at ? "&deletedAt=" + Uri.EscapeDataString(at.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture)) : "";

    private static string DayPath(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body = null, bool auth = true)
    {
        // Signing in or registering from the login page opened in local mode still goes out; they are not signed in.
        if (auth && settings.LocalMode)
        {
            throw new ApiException(Strings.Api_Unreachable, ApiException.LocalMode);
        }

        if (string.IsNullOrWhiteSpace(settings.ServerUrl))
        {
            throw new ApiException(Strings.Login_ServerRequired, ApiException.NoServer);
        }

        using var request = new HttpRequestMessage(method, settings.ServerUrl.TrimEnd('/') + path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: DeskPalJson.Options);
        }

        if (auth && settings.GetToken() is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new ApiException(Strings.Api_Unreachable, ApiException.Unreachable, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                ApiError? error = null;
                try
                {
                    error = await response.Content.ReadFromJsonAsync<ApiError>(DeskPalJson.Options);
                }
                catch
                {
                }

                if (auth && response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                {
                    Unauthorized?.Invoke();
                }

                throw new ApiException(ApiErrorText.Describe(error?.Code, error?.Args) ?? UiLanguage.Format(Strings.Api_Failed, (int)response.StatusCode), (int)response.StatusCode, code: error?.Code);
            }

            if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                return default!;
            }

            return (await response.Content.ReadFromJsonAsync<T>(DeskPalJson.Options))!;
        }
    }
}
