using System.Security.Cryptography;
using System.Text.Json;
using DeskPal.Server.Common;
using DeskPal.Server.Data;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DeskPal.Server.Features.Rooms;

public sealed class RoomService(DeskPalDbContext db, TimeProvider time, IOptions<RoomOptions> options)
{
    internal const string InviteAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const string NotMember = ApiErrorCodes.RoomNotMember;
    private const string InvalidName = ApiErrorCodes.RoomNameInvalid;

    private readonly RoomOptions _options = options.Value;

    public async Task<IReadOnlyList<RoomDto>> ListForUserAsync(Guid userId)
    {
        var roomIds = db.RoomMembers.Where(m => m.UserId == userId).Select(m => m.RoomId);
        var rooms = await ProjectRooms(db.Rooms.Where(r => roomIds.Contains(r.Id))).ToListAsync();
        var blocks = await db.RoomBlocks.AsNoTracking().Where(b => b.BlockerId == userId)
            .Select(b => new { b.RoomId, b.BlockedId }).ToListAsync();
        var staleIds = rooms.Where(r => r.MaxMembers != _options.MaxMembersPerRoom).Select(r => r.Id).ToList();
        if (staleIds.Count > 0)
        {
            await db.Rooms.Where(r => staleIds.Contains(r.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.MaxMembers, _options.MaxMembersPerRoom));
        }

        return rooms.OrderBy(r => r.CreatedAt)
            .Select(r => ToDto(r, blocks.Where(b => b.RoomId == r.Id).Select(b => b.BlockedId), _options.MaxMembersPerRoom))
            .ToList();
    }

    public async Task<ServiceResult<RoomDto>> CreateAsync(Guid userId, string? name)
    {
        name = name?.Trim() ?? "";
        if (!IsValidName(name))
        {
            return ServiceResult<RoomDto>.Fail(400, InvalidName);
        }

        var owned = await db.Rooms.CountAsync(r => r.OwnerId == userId);
        if (owned >= _options.MaxOwnedRoomsPerUser)
        {
            return ServiceResult<RoomDto>.Fail(409, ApiErrorCodes.RoomOwnLimit, _options.MaxOwnedRoomsPerUser);
        }

        var now = time.GetUtcNow();
        var room = new Room
        {
            Id = Guid.NewGuid(),
            Name = name,
            OwnerId = userId,
            MaxMembers = _options.MaxMembersPerRoom,
            CreatedAt = now,
        };
        room.Members.Add(new RoomMember { RoomId = room.Id, UserId = userId, Role = RoomRole.Owner, JoinedAt = now, PrivacyProfileJson = StateOnlyPrivacy() });
        db.Rooms.Add(room);
        db.RoomInvites.Add(await NewInviteAsync(room.Id, userId));
        await db.SaveChangesAsync();
        return ServiceResult<RoomDto>.Ok((await GetDtoAsync(room.Id, userId))!);
    }

    /// <summary>Rooms without a code (created before codes came with the room, or whose code expired under the old rules) get one here. Kick bans stay.</summary>
    public async Task<ServiceResult<InviteDto>> GetInviteAsync(Guid userId, Guid roomId)
    {
        var room = await db.Rooms.FindAsync(roomId);
        if (room is null || !await IsMemberAsync(userId, roomId))
        {
            return ServiceResult<InviteDto>.Fail(404, NotMember);
        }

        if (await CurrentCodeAsync(roomId) is { } code)
        {
            return ServiceResult<InviteDto>.Ok(new InviteDto(code));
        }

        var invite = await NewInviteAsync(roomId, room.OwnerId);
        db.RoomInvites.Add(invite);
        try
        {
            await db.SaveChangesAsync();
            return ServiceResult<InviteDto>.Ok(new InviteDto(invite.Code));
        }
        catch (DbUpdateException)
        {
            db.Entry(invite).State = EntityState.Detached;
            return ServiceResult<InviteDto>.Ok(new InviteDto((await CurrentCodeAsync(roomId))!));
        }
    }

    private Task<string?> CurrentCodeAsync(Guid roomId) =>
        db.RoomInvites.Where(i => i.RoomId == roomId).Select(i => i.Code).FirstOrDefaultAsync();

    private async Task<RoomInvite> NewInviteAsync(Guid roomId, Guid createdBy)
    {
        string code;
        do
        {
            code = RandomNumberGenerator.GetString(InviteAlphabet, 8);
        }
        while (await db.RoomInvites.AnyAsync(i => i.Code == code));

        return new RoomInvite { Id = Guid.NewGuid(), RoomId = roomId, Code = code, CreatedBy = createdBy };
    }

    /// <summary>Replaces the current code and lifts kick bans, so kicked members can rejoin with the new code.</summary>
    public async Task<ServiceResult<InviteDto>> CreateInviteAsync(Guid userId, Guid roomId)
    {
        var room = await db.Rooms.FindAsync(roomId);
        if (room is null || !await IsMemberAsync(userId, roomId))
        {
            return ServiceResult<InviteDto>.Fail(404, NotMember);
        }

        if (room.OwnerId != userId)
        {
            return ServiceResult<InviteDto>.Fail(403, ApiErrorCodes.RoomOwnerOnlyInvite);
        }

        db.RoomInvites.RemoveRange(db.RoomInvites.Where(i => i.RoomId == roomId));
        db.RoomBans.RemoveRange(db.RoomBans.Where(b => b.RoomId == roomId));
        var invite = await NewInviteAsync(roomId, userId);
        db.RoomInvites.Add(invite);
        await db.SaveChangesAsync();
        return ServiceResult<InviteDto>.Ok(new InviteDto(invite.Code));
    }

    public async Task<ServiceResult<RoomDto>> JoinAsync(Guid userId, string? code)
    {
        code = code?.Trim().ToUpperInvariant() ?? "";

        // Microsoft.Data.Sqlite 的事务一开始就拿写锁（BEGIN IMMEDIATE），两个人同时加入时后一个要等前一个提交，
        // 读到的人数已经包含前一个人，不会一起通过人数检查。
        await using var transaction = await db.Database.BeginTransactionAsync();
        var invite = await db.RoomInvites.SingleOrDefaultAsync(i => i.Code == code);
        if (invite is null)
        {
            return ServiceResult<RoomDto>.Fail(404, ApiErrorCodes.RoomInviteInvalid);
        }

        var room = await db.Rooms.Include(r => r.Members).SingleAsync(r => r.Id == invite.RoomId);
        if (room.Members.Any(m => m.UserId == userId))
        {
            return ServiceResult<RoomDto>.Fail(409, ApiErrorCodes.RoomAlreadyMember);
        }

        if (await db.RoomBans.AnyAsync(b => b.RoomId == room.Id && b.UserId == userId))
        {
            return ServiceResult<RoomDto>.Fail(403, ApiErrorCodes.RoomBanned);
        }

        room.MaxMembers = _options.MaxMembersPerRoom;
        if (room.Members.Count >= room.MaxMembers)
        {
            return ServiceResult<RoomDto>.Fail(409, ApiErrorCodes.RoomFull, room.MaxMembers);
        }

        room.Members.Add(new RoomMember { RoomId = room.Id, UserId = userId, Role = RoomRole.Member, JoinedAt = time.GetUtcNow(), PrivacyProfileJson = StateOnlyPrivacy() });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return ServiceResult<RoomDto>.Ok((await GetDtoAsync(room.Id, userId))!);
    }

    public async Task<ServiceResult<Unit>> LeaveAsync(Guid userId, Guid roomId)
    {
        var member = await db.RoomMembers.FindAsync(roomId, userId);
        if (member is null)
        {
            return ServiceResult<Unit>.Fail(404, NotMember);
        }

        if (member.Role == RoomRole.Owner)
        {
            return ServiceResult<Unit>.Fail(409, ApiErrorCodes.RoomOwnerCannotLeave);
        }

        db.RoomMembers.Remove(member);
        await db.SaveChangesAsync();
        return ServiceResult<Unit>.Ok(Unit.Value);
    }

    public async Task<ServiceResult<Unit>> KickAsync(Guid userId, Guid roomId, Guid targetUserId)
    {
        var room = await db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Id == roomId);
        if (room is null || room.Members.All(m => m.UserId != userId))
        {
            return ServiceResult<Unit>.Fail(404, NotMember);
        }

        if (room.OwnerId != userId)
        {
            return ServiceResult<Unit>.Fail(403, ApiErrorCodes.RoomOwnerOnlyKick);
        }

        if (targetUserId == room.OwnerId)
        {
            return ServiceResult<Unit>.Fail(400, ApiErrorCodes.RoomCannotKickOwner);
        }

        var target = room.Members.SingleOrDefault(m => m.UserId == targetUserId);
        if (target is null)
        {
            return ServiceResult<Unit>.Fail(404, ApiErrorCodes.RoomMemberMissing);
        }

        room.Members.Remove(target);
        if (!await db.RoomBans.AnyAsync(b => b.RoomId == roomId && b.UserId == targetUserId))
        {
            db.RoomBans.Add(new RoomBan
            {
                RoomId = roomId,
                UserId = targetUserId,
                BannedBy = userId,
                BannedAt = time.GetUtcNow(),
            });
        }

        await db.SaveChangesAsync();
        return ServiceResult<Unit>.Ok(Unit.Value);
    }

    public async Task<ServiceResult<RoomDto>> TransferOwnerAsync(Guid userId, Guid roomId, Guid newOwnerId)
    {
        var room = await db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Id == roomId);
        if (room is null || room.Members.All(m => m.UserId != userId))
        {
            return ServiceResult<RoomDto>.Fail(404, NotMember);
        }

        if (room.OwnerId != userId)
        {
            return ServiceResult<RoomDto>.Fail(403, ApiErrorCodes.RoomOwnerOnlyTransfer);
        }

        var target = room.Members.SingleOrDefault(m => m.UserId == newOwnerId);
        if (target is null || newOwnerId == userId)
        {
            return ServiceResult<RoomDto>.Fail(400, ApiErrorCodes.RoomTransferTarget);
        }

        room.Members.Single(m => m.UserId == userId).Role = RoomRole.Member;
        target.Role = RoomRole.Owner;
        room.OwnerId = newOwnerId;
        await db.SaveChangesAsync();
        return ServiceResult<RoomDto>.Ok((await GetDtoAsync(room.Id, userId))!);
    }

    public async Task<ServiceResult<RenamedRoom>> RenameAsync(Guid userId, Guid roomId, string? name)
    {
        var room = await db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Id == roomId);
        if (room is null || room.Members.All(m => m.UserId != userId))
        {
            return ServiceResult<RenamedRoom>.Fail(404, NotMember);
        }

        if (room.OwnerId != userId)
        {
            return ServiceResult<RenamedRoom>.Fail(403, ApiErrorCodes.RoomOwnerOnlyRename);
        }

        name = name?.Trim() ?? "";
        if (!IsValidName(name))
        {
            return ServiceResult<RenamedRoom>.Fail(400, InvalidName);
        }

        var changed = room.Name != name;
        if (changed)
        {
            room.Name = name;
            await db.SaveChangesAsync();
        }

        return ServiceResult<RenamedRoom>.Ok(new RenamedRoom((await GetDtoAsync(room.Id, userId))!, changed));
    }

    /// <returns>Member ids at the time of dissolving, so callers can notify them.</returns>
    public async Task<ServiceResult<IReadOnlyList<Guid>>> DissolveAsync(Guid userId, Guid roomId)
    {
        var room = await db.Rooms.Include(r => r.Members).SingleOrDefaultAsync(r => r.Id == roomId);
        if (room is null || room.Members.All(m => m.UserId != userId))
        {
            return ServiceResult<IReadOnlyList<Guid>>.Fail(404, NotMember);
        }

        if (room.OwnerId != userId)
        {
            return ServiceResult<IReadOnlyList<Guid>>.Fail(403, ApiErrorCodes.RoomOwnerOnlyDissolve);
        }

        var memberIds = room.Members.Select(m => m.UserId).ToList();
        db.Rooms.Remove(room);
        await db.SaveChangesAsync();
        return ServiceResult<IReadOnlyList<Guid>>.Ok(memberIds);
    }

    public async Task<ServiceResult<PrivacyProfileDto>> GetPrivacyAsync(Guid userId, Guid roomId)
    {
        var member = await db.RoomMembers.FindAsync(roomId, userId);
        if (member is null)
        {
            return ServiceResult<PrivacyProfileDto>.Fail(404, NotMember);
        }

        return ServiceResult<PrivacyProfileDto>.Ok(ToDto(ReadPrivacy(member.PrivacyProfileJson)));
    }

    public async Task<ServiceResult<SavedPrivacy>> SetPrivacyAsync(Guid userId, Guid roomId, PrivacyProfileDto dto)
    {
        var member = await db.RoomMembers.FindAsync(roomId, userId);
        if (member is null)
        {
            return ServiceResult<SavedPrivacy>.Fail(404, NotMember);
        }

        if (dto.StatsDays is { } days && !PrivacyProfile.StatsDayOptions.Contains(days))
        {
            return ServiceResult<SavedPrivacy>.Fail(400, ApiErrorCodes.RoomStatsDaysInvalid);
        }

        var old = ReadPrivacy(member.PrivacyProfileJson);
        var profile = new PrivacyProfile
        {
            Levels = dto.Levels ?? old.Levels,
            ShareStats = dto.ShareStats ?? old.ShareStats,
            StatsDays = dto.StatsDays ?? old.StatsDays,
            SharePausedStats = dto.SharePausedStats ?? old.SharePausedStats,
        };
        member.PrivacyProfileJson = JsonSerializer.Serialize(profile, DeskPalJson.Options);
        await db.SaveChangesAsync();
        var sharingChanged = profile.ShareStats != old.ShareStats || (profile.ShareStats && profile.StatsDays != old.StatsDays);
        return ServiceResult<SavedPrivacy>.Ok(new SavedPrivacy(ToDto(profile), sharingChanged));
    }

    private static PrivacyProfile ReadPrivacy(string? json) => json is null
        ? PrivacyProfile.CreateDefault()
        : JsonSerializer.Deserialize<PrivacyProfile>(json, DeskPalJson.Options) ?? PrivacyProfile.CreateDefault();

    private static PrivacyProfileDto ToDto(PrivacyProfile profile) => new(profile.Levels, profile.ShareStats, profile.StatsDays, profile.SharePausedStats);

    /// <param name="inRoom">The blocker is in the room right now, so the blocked member sees the blocker leave at the block time.</param>
    /// <returns>True when the block is new, so callers only notify on a real change.</returns>
    public async Task<ServiceResult<bool>> BlockAsync(Guid userId, Guid roomId, Guid targetUserId, bool inRoom = false)
    {
        if (await CheckBlockTargetAsync(userId, roomId, targetUserId) is { } error)
        {
            return ServiceResult<bool>.Fail(error.Status, error.Message);
        }

        if (await db.RoomBlocks.FindAsync(roomId, userId, targetUserId) is not null)
        {
            return ServiceResult<bool>.Ok(false);
        }

        var now = time.GetUtcNow();
        var lastSeen = inRoom
            ? now
            : await db.RoomMembers.Where(m => m.RoomId == roomId && m.UserId == userId).Select(m => m.LastSeenAt).SingleAsync();
        db.RoomBlocks.Add(new RoomBlock { RoomId = roomId, BlockerId = userId, BlockedId = targetUserId, CreatedAt = now, BlockerLastSeenAt = lastSeen });
        await db.SaveChangesAsync();
        return ServiceResult<bool>.Ok(true);
    }

    /// <returns>True when a block was removed.</returns>
    public async Task<ServiceResult<bool>> UnblockAsync(Guid userId, Guid roomId, Guid targetUserId)
    {
        if (!await IsMemberAsync(userId, roomId))
        {
            return ServiceResult<bool>.Fail(404, NotMember);
        }

        var block = await db.RoomBlocks.FindAsync(roomId, userId, targetUserId);
        if (block is null)
        {
            return ServiceResult<bool>.Ok(false);
        }

        db.RoomBlocks.Remove(block);
        await db.SaveChangesAsync();
        return ServiceResult<bool>.Ok(true);
    }

    /// <summary>Members who must not get my presence and whose presence I must not get, whichever side blocked.</summary>
    public async Task<HashSet<Guid>> GetBlockPeersAsync(Guid roomId, Guid userId)
    {
        return await db.RoomBlocks.AsNoTracking()
            .Where(b => b.RoomId == roomId && (b.BlockerId == userId || b.BlockedId == userId))
            .Select(b => b.BlockerId == userId ? b.BlockedId : b.BlockerId)
            .ToHashSetAsync();
    }

    private async Task<(int Status, string Message)?> CheckBlockTargetAsync(Guid userId, Guid roomId, Guid targetUserId)
    {
        if (!await IsMemberAsync(userId, roomId))
        {
            return (404, NotMember);
        }

        if (targetUserId == userId)
        {
            return (400, ApiErrorCodes.RoomCannotBlockSelf);
        }

        return await IsMemberAsync(targetUserId, roomId) ? null : (404, ApiErrorCodes.RoomMemberMissing);
    }

    /// <summary>Records that the member entered or left the room. Nothing happens when the member is no longer in it.</summary>
    public Task SetLastSeenAsync(Guid roomId, Guid userId, DateTimeOffset at) =>
        db.RoomMembers.Where(m => m.RoomId == roomId && m.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(m => m.LastSeenAt, at));

    /// <summary>
    /// When each other member was last in the room, as <paramref name="viewerId"/> may see it. Members without a time
    /// are left out. Members the viewer blocked are left out (the viewer sees them as blocked). A member who blocked
    /// the viewer shows the time fixed when blocking, unless that member has left and joined again since.
    /// </summary>
    public async Task<Dictionary<Guid, DateTimeOffset>> GetLastSeenForAsync(Guid roomId, Guid viewerId)
    {
        var members = await db.RoomMembers.AsNoTracking().Where(m => m.RoomId == roomId && m.UserId != viewerId)
            .Select(m => new { m.UserId, m.LastSeenAt, m.JoinedAt }).ToListAsync();
        var blocks = await db.RoomBlocks.AsNoTracking().Where(b => b.RoomId == roomId && (b.BlockerId == viewerId || b.BlockedId == viewerId))
            .Select(b => new { b.BlockerId, b.BlockedId, b.BlockerLastSeenAt }).ToListAsync();
        var result = new Dictionary<Guid, DateTimeOffset>();
        foreach (var member in members)
        {
            if (blocks.Any(b => b.BlockerId == viewerId && b.BlockedId == member.UserId))
            {
                continue;
            }

            var block = blocks.FirstOrDefault(b => b.BlockerId == member.UserId);
            var seen = block is null ? member.LastSeenAt : block.BlockerLastSeenAt >= member.JoinedAt ? block.BlockerLastSeenAt : null;
            if (seen is { } at)
            {
                result[member.UserId] = at;
            }
        }

        return result;
    }

    public Task<bool> IsMemberAsync(Guid userId, Guid roomId) =>
        db.RoomMembers.AnyAsync(m => m.RoomId == roomId && m.UserId == userId);

    public Task<List<Guid>> GetRoomIdsForUserAsync(Guid userId) =>
        db.RoomMembers.Where(m => m.UserId == userId).Select(m => m.RoomId).ToListAsync();

    public Task<List<Guid>> GetMemberIdsAsync(Guid roomId) =>
        db.RoomMembers.Where(m => m.RoomId == roomId).Select(m => m.UserId).ToListAsync();

    private static bool IsValidName(string name) => name.Length is >= 1 and <= 30;

    private static string StateOnlyPrivacy() => JsonSerializer.Serialize(PrivacyProfile.CreateStateOnly(), DeskPalJson.Options);

    private sealed record MemberRow(Guid UserId, string DisplayName, RoomRole Role, DateTimeOffset JoinedAt, string? PrivacyProfileJson);
    private sealed record RoomRow(Guid Id, string Name, Guid OwnerId, int MaxMembers, DateTimeOffset CreatedAt, List<MemberRow> Members);

    private static IQueryable<RoomRow> ProjectRooms(IQueryable<Room> rooms) =>
        rooms.AsNoTracking().Select(r => new RoomRow(r.Id, r.Name, r.OwnerId, r.MaxMembers, r.CreatedAt,
            r.Members.Select(m => new MemberRow(m.UserId, m.User!.DisplayName, m.Role, m.JoinedAt, m.PrivacyProfileJson)).ToList()));

    private async Task<RoomDto?> GetDtoAsync(Guid roomId, Guid userId)
    {
        var room = await ProjectRooms(db.Rooms.Where(r => r.Id == roomId)).SingleOrDefaultAsync();
        if (room is null)
        {
            return null;
        }

        var blocked = await db.RoomBlocks.AsNoTracking().Where(b => b.RoomId == roomId && b.BlockerId == userId).Select(b => b.BlockedId).ToListAsync();
        return ToDto(room, blocked, room.MaxMembers);
    }

    /// <param name="blocked">My blocks in this room. Blocks of members who have left stay in the database but are not listed.</param>
    private static RoomDto ToDto(RoomRow room, IEnumerable<Guid> blocked, int maxMembers) => new(
        room.Id,
        room.Name,
        room.OwnerId,
        maxMembers,
        room.CreatedAt,
        room.Members
            .OrderBy(m => m.JoinedAt)
            .Select(m =>
            {
                var privacy = ReadPrivacy(m.PrivacyProfileJson);
                return new RoomMemberDto(m.UserId, m.DisplayName, m.Role, m.JoinedAt, privacy.ShareStats, privacy.ShareStats ? privacy.StatsDays : 0);
            })
            .ToList(),
        blocked.Where(id => room.Members.Any(m => m.UserId == id)).ToList());
}

public sealed record RenamedRoom(RoomDto Room, bool Changed);

/// <param name="SharingChanged">Stats sharing was turned on or off, or the shared days changed while on.</param>
public sealed record SavedPrivacy(PrivacyProfileDto Profile, bool SharingChanged);
