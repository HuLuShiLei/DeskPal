using DeskPal.Server.Common;
using DeskPal.Server.Data;
using DeskPal.Shared.Api;
using Microsoft.EntityFrameworkCore;

namespace DeskPal.Server.Features.Auth;

public sealed class AccountService(DeskPalDbContext db)
{
    /// <summary>
    /// Keeps the current session: the account is signed in on one computer at a time, so there is no other session to end.
    /// </summary>
    public async Task<ServiceResult<Unit>> ChangePasswordAsync(Guid userId, ChangePasswordRequest req)
    {
        var user = await db.Users.FindAsync(userId);
        if (user is null)
        {
            return ServiceResult<Unit>.Fail(401, ApiErrorCodes.AccountMissing);
        }

        if (!PasswordHasher.Verify(req.CurrentPassword ?? "", user.PasswordHash))
        {
            return ServiceResult<Unit>.Fail(403, ApiErrorCodes.CurrentPasswordWrong);
        }

        if (req.NewPassword is null || req.NewPassword.Length < 8)
        {
            return ServiceResult<Unit>.Fail(400, ApiErrorCodes.PasswordTooShort);
        }

        user.PasswordHash = PasswordHasher.Hash(req.NewPassword);
        await db.SaveChangesAsync();
        return ServiceResult<Unit>.Ok(Unit.Value);
    }

    /// <summary>
    /// Deletes the account and everything stored for it: memberships, kick and block records, personal data, usage reports
    /// and synced stats go with it through cascade deletes. Like leaving a room, an owner has to transfer or dissolve their
    /// rooms first. Returns the rooms the account was a member of, for the caller to notify.
    /// </summary>
    public async Task<ServiceResult<IReadOnlyList<Guid>>> DeleteAsync(Guid userId, DeleteAccountRequest req)
    {
        var user = await db.Users.FindAsync(userId);
        if (user is null)
        {
            return ServiceResult<IReadOnlyList<Guid>>.Fail(401, ApiErrorCodes.AccountMissing);
        }

        if (!PasswordHasher.Verify(req.Password ?? "", user.PasswordHash))
        {
            return ServiceResult<IReadOnlyList<Guid>>.Fail(403, ApiErrorCodes.CurrentPasswordWrong);
        }

        if (await db.Rooms.AnyAsync(r => r.OwnerId == userId))
        {
            return ServiceResult<IReadOnlyList<Guid>>.Fail(409, ApiErrorCodes.AccountOwnsRooms);
        }

        var roomIds = await db.RoomMembers.Where(m => m.UserId == userId).Select(m => m.RoomId).ToListAsync();
        db.Users.Remove(user);
        await db.SaveChangesAsync();
        return ServiceResult<IReadOnlyList<Guid>>.Ok(roomIds);
    }
}
