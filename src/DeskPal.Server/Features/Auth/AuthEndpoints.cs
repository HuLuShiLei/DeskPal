using System.Text.Json;
using System.Text.RegularExpressions;
using DeskPal.Server.Common;
using DeskPal.Shared;
using DeskPal.Server.Data;
using DeskPal.Server.Features.Personal;
using DeskPal.Server.Features.Presence;
using DeskPal.Server.Features.Rooms;
using DeskPal.Shared.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DeskPal.Server.Features.Auth;

public static partial class AuthEndpoints
{
    [GeneratedRegex("^[a-zA-Z0-9_-]{3,32}$")]
    private static partial Regex UserNamePattern();

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        // Anonymous: the login page checks an address with it before signing in, and the register page reads the invite switch.
        app.MapGet(ServerInfoDto.Path, (IOptions<AuthOptions> options) =>
            Results.Ok(new ServerInfoDto(ServerInfoDto.ProductName, options.Value.RequireSignupInvite)));

        var group = app.MapGroup("/api/auth");

        group.MapPost("/register", async (RegisterRequest req, DeskPalDbContext db, TokenService tokens, SessionCache sessions, TimeProvider time, IOptions<AuthOptions> options, SignupInviteService invites) =>
        {
            var userName = req.UserName?.Trim().ToLowerInvariant() ?? "";
            var displayName = req.DisplayName?.Trim() ?? "";
            if (!UserNamePattern().IsMatch(userName))
            {
                return Fail(400, ApiErrorCodes.UserNameInvalid);
            }

            if (!IsValidDisplayName(displayName))
            {
                return Fail(400, InvalidDisplayName);
            }

            if (req.Password is null || req.Password.Length < 8)
            {
                return Fail(400, ApiErrorCodes.PasswordTooShort);
            }

            if (await db.Users.AnyAsync(u => u.UserName == userName))
            {
                return Fail(409, ApiErrorCodes.UserNameTaken);
            }

            var auth = options.Value;
            var signupCode = SignupInviteService.Normalize(req.SignupCode);
            if (auth.RequireSignupInvite && signupCode.Length == 0)
            {
                return Fail(400, ApiErrorCodes.SignupCodeRequired);
            }

            var user = new User
            {
                Id = Guid.NewGuid(),
                UserName = userName,
                DisplayName = displayName,
                PasswordHash = PasswordHasher.Hash(req.Password),
                CreatedAt = time.GetUtcNow(),
                SessionId = Guid.NewGuid(),
            };
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                db.Users.Add(user);
                await db.SaveChangesAsync();
                if (auth.RequireSignupInvite && !await invites.ClaimAsync(signupCode, user.Id))
                {
                    return Fail(400, ApiErrorCodes.SignupCodeInvalid);
                }

                await transaction.CommitAsync();
            }

            sessions.Set(user.Id, user.SessionId);
            return Results.Ok(new AuthResponse(tokens.Create(user), user.Id, user.UserName, user.DisplayName, IsAdmin: auth.IsAdmin(user.UserName), SignupInvitesEnabled: auth.RequireSignupInvite));
        });

        group.MapPost("/login", async (LoginRequest req, DeskPalDbContext db, TokenService tokens, SessionCache sessions, RoomNotifier notifier, IOptions<AuthOptions> options) =>
        {
            var userName = req.UserName?.Trim().ToLowerInvariant() ?? "";
            var user = await db.Users.SingleOrDefaultAsync(u => u.UserName == userName);
            if (user is null || !PasswordHasher.Verify(req.Password ?? "", user.PasswordHash))
            {
                return Fail(401, ApiErrorCodes.WrongPassword);
            }

            user.SessionId = Guid.NewGuid();
            await db.SaveChangesAsync();
            sessions.Set(user.Id, user.SessionId);
            await notifier.SessionReplacedAsync(user.Id);
            return Results.Ok(Profile(user, tokens.Create(user), options.Value));
        });

        app.MapGet("/api/me", async (HttpContext ctx, DeskPalDbContext db, IOptions<AuthOptions> options) =>
        {
            var user = await db.Users.FindAsync(ctx.User.GetUserId());
            return user is null
                ? Fail(401, ApiErrorCodes.AccountMissing)
                : Results.Ok(Profile(user, "", options.Value));
        }).RequireAuthorization();

        app.MapPut("/api/me/idle-minutes", async (SetIdleMinutesRequest req, HttpContext ctx, DeskPalDbContext db) =>
        {
            if (!AccountIdle.IsAllowed(req.Minutes))
            {
                return Fail(400, ApiErrorCodes.IdleMinutesInvalid);
            }

            var user = await db.Users.FindAsync(ctx.User.GetUserId());
            if (user is null)
            {
                return Fail(401, ApiErrorCodes.AccountMissing);
            }

            if (!user.PersonalSync)
            {
                return Fail(403, ApiErrorCodes.PersonalSyncOff);
            }

            if (user.IdleMinutes != req.Minutes)
            {
                user.IdleMinutes = req.Minutes;
                await db.SaveChangesAsync();
            }

            return Results.NoContent();
        }).RequireAuthorization();

        app.MapPatch("/api/me/preferences", async (UserPreferences req, HttpContext ctx, DeskPalDbContext db, RoomService rooms) =>
        {
            if (!AccountPreferences.IsValid(req))
            {
                return Fail(400, ApiErrorCodes.PreferencesInvalid);
            }

            var user = await db.Users.FindAsync(ctx.User.GetUserId());
            if (user is null)
            {
                return Fail(401, ApiErrorCodes.AccountMissing);
            }

            if (!user.PersonalSync)
            {
                return Fail(403, ApiErrorCodes.PersonalSyncOff);
            }

            var roomIds = (await rooms.GetRoomIdsForUserAsync(user.Id)).ToHashSet();
            var merged = AccountPreferences.Merge(PersonalSyncService.ReadPreferences(user) ?? new UserPreferences(), req, roomIds.Contains);
            var json = PersonalSyncService.Write(merged);
            if (user.Preferences != json)
            {
                user.Preferences = json;
                await db.SaveChangesAsync();
            }

            return Results.Ok(merged);
        }).RequireAuthorization();

        app.MapPut("/api/me/displayName", async (UpdateDisplayNameRequest req, HttpContext ctx, DeskPalDbContext db, RoomService rooms, RoomNotifier notifier, IOptions<AuthOptions> options) =>
        {
            var displayName = req.DisplayName?.Trim() ?? "";
            if (!IsValidDisplayName(displayName))
            {
                return Fail(400, InvalidDisplayName);
            }

            var user = await db.Users.FindAsync(ctx.User.GetUserId());
            if (user is null)
            {
                return Fail(401, ApiErrorCodes.AccountMissing);
            }

            if (user.DisplayName != displayName)
            {
                user.DisplayName = displayName;
                await db.SaveChangesAsync();
                await notifier.MemberRenamedAsync(user.Id, await rooms.GetRoomIdsForUserAsync(user.Id));
            }

            return Results.Ok(Profile(user, "", options.Value));
        }).RequireAuthorization();

        app.MapPut("/api/me/password", async (ChangePasswordRequest req, HttpContext ctx, AccountService accounts) =>
        {
            var result = await accounts.ChangePasswordAsync(ctx.User.GetUserId(), req);
            return result.IsSuccess ? Results.NoContent() : result.ToHttp();
        }).RequireAuthorization();

        // 用 POST 而不是 DELETE：要在请求体里带密码确认。
        app.MapPost("/api/me/delete", async (DeleteAccountRequest req, HttpContext ctx, AccountService accounts, RoomNotifier notifier, SessionCache sessions) =>
        {
            var userId = ctx.User.GetUserId();
            var result = await accounts.DeleteAsync(userId, req);
            if (!result.IsSuccess)
            {
                return result.ToHttp();
            }

            sessions.Remove(userId);
            foreach (var roomId in result.Value!)
            {
                await notifier.MemberLeftAsync(roomId, userId);
            }

            return Results.NoContent();
        }).RequireAuthorization();

        // Switch off: the endpoints do not exist (404, like Rules__MaintainerToken empty), whoever asks.
        var admin = app.MapGroup("/api/admin/signup-invites").RequireAuthorization().AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            var auth = http.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value;
            if (!auth.RequireSignupInvite)
            {
                return Results.NotFound();
            }

            var user = await http.RequestServices.GetRequiredService<DeskPalDbContext>().Users.FindAsync(http.User.GetUserId());
            return user is not null && auth.IsAdmin(user.UserName)
                ? await next(ctx)
                : Fail(403, ApiErrorCodes.NotAdmin);
        });
        admin.MapGet("", async (string? status, SignupInviteService invites) => SignupInviteDto.TryParseStatus(status, out var used)
            ? Results.Ok(await invites.ListAsync(used))
            : Results.BadRequest());
        admin.MapPost("", async (HttpContext ctx, SignupInviteService invites) => Results.Ok(await invites.CreateAsync(ctx.User.GetUserId())));
        admin.MapDelete("/{code}", async (string code, SignupInviteService invites) =>
        {
            var result = await invites.RevokeAsync(code);
            return result.IsSuccess ? Results.NoContent() : result.ToHttp();
        });
    }

    private static AuthResponse Profile(User user, string token, AuthOptions auth) => user.PersonalSync
        ? new(token, user.Id, user.UserName, user.DisplayName, user.ShareUsage, auth.IsAdmin(user.UserName), user.IdleMinutes, PersonalSyncService.ReadPreferences(user), PersonalSync: true, SignupInvitesEnabled: auth.RequireSignupInvite)
        : new(token, user.Id, user.UserName, user.DisplayName, user.ShareUsage, auth.IsAdmin(user.UserName), SignupInvitesEnabled: auth.RequireSignupInvite);

    private const string InvalidDisplayName = ApiErrorCodes.DisplayNameInvalid;

    private static bool IsValidDisplayName(string name) => name.Length is >= 1 and <= 20;

    private static IResult Fail(int status, string code) => Results.Json(new ApiError(code), statusCode: status);
}