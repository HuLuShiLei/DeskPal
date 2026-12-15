using DeskPal.Shared.Messaging;
using Microsoft.AspNetCore.SignalR;

namespace DeskPal.Server.Features.Presence;

/// <summary>Keeps SignalR group membership in sync with Room membership and broadcasts Room events.</summary>
public sealed class RoomNotifier(IHubContext<PresenceHub, IPresenceClient> hub, ConnectionRegistry connections, PresenceStore store, TimeProvider time)
{
    public static string GroupName(Guid roomId) => $"room:{roomId}";

    /// <param name="blockPeers">Members blocked by or blocking the new member; their cached presence is not replayed.</param>
    /// <param name="lastSeen">When the members were last in the room, as the new member may see it (<c>RoomService.GetLastSeenForAsync</c>).</param>
    public async Task MemberJoinedAsync(Guid roomId, Guid userId, IReadOnlySet<Guid>? blockPeers = null, IReadOnlyDictionary<Guid, DateTimeOffset>? lastSeen = null)
    {
        var group = GroupName(roomId);
        var userConnections = connections.Get(userId);
        foreach (var connectionId in userConnections)
        {
            await hub.Groups.AddToGroupAsync(connectionId, group);
        }

        await hub.Clients.Group(group).Receive(ServerEnvelope(MessageTypes.RoomMemberJoined, roomId, userId));

        foreach (var envelope in store.Replay(roomId, userId, blockPeers ?? new HashSet<Guid>(), lastSeen ?? new Dictionary<Guid, DateTimeOffset>()))
        {
            await hub.Clients.Clients(userConnections).Receive(envelope);
        }
    }

    public Task KickedAsync(Guid roomId, Guid userId) =>
        hub.Clients.Clients(connections.Get(userId)).Receive(ServerEnvelope(MessageTypes.RoomKicked, roomId, userId));

    public async Task MemberLeftAsync(Guid roomId, Guid userId)
    {
        var group = GroupName(roomId);
        var userConnections = connections.Get(userId);
        foreach (var connectionId in userConnections)
        {
            await hub.Groups.RemoveFromGroupAsync(connectionId, group);
        }

        store.RemoveMember(roomId, userId);
        var envelope = ServerEnvelope(MessageTypes.RoomMemberLeft, roomId, userId);
        await hub.Clients.Group(group).Receive(envelope);
        await hub.Clients.Clients(userConnections).Receive(envelope);
    }

    public Task OwnerChangedAsync(Guid roomId, Guid newOwnerId) =>
        hub.Clients.Group(GroupName(roomId)).Receive(ServerEnvelope(MessageTypes.RoomOwnerChanged, roomId, newOwnerId));

    /// <summary>The members reload the room to show or hide the button for viewing this member's stats.</summary>
    public Task MemberSharingChangedAsync(Guid roomId, Guid userId) =>
        hub.Clients.Group(GroupName(roomId)).Receive(ServerEnvelope(MessageTypes.MemberSharingChanged, roomId, userId));

    public Task RenamedAsync(Guid roomId) =>
        hub.Clients.Group(GroupName(roomId)).Receive(ServerEnvelope(MessageTypes.RoomRenamed, roomId, null));

    /// <summary>The user's own connections are in the same groups, so their other computers hear it too.</summary>
    public async Task MemberRenamedAsync(Guid userId, IReadOnlyList<Guid> roomIds)
    {
        foreach (var roomId in roomIds)
        {
            await hub.Clients.Group(GroupName(roomId)).Receive(ServerEnvelope(MessageTypes.MemberRenamed, roomId, userId));
        }

        if (roomIds.Count == 0)
        {
            await hub.Clients.Clients(connections.Get(userId)).Receive(ServerEnvelope(MessageTypes.MemberRenamed, Guid.Empty, userId));
        }
    }

    /// <summary>Tells the user's other computers to reload. Other room members never see personal rules.</summary>
    public Task PersonalRulesChangedAsync(Guid userId) =>
        hub.Clients.Clients(connections.Get(userId)).Receive(ServerEnvelope(MessageTypes.PersonalRulesChanged, Guid.Empty, userId));

    /// <summary>
    /// The blocked member sees the blocker go offline, the same as when the blocker quits, and is never told about the
    /// block. Only the blocker's own computers are told to reload.
    /// </summary>
    /// <param name="lastSeen">
    /// <see cref="Data.RoomBlock.BlockerLastSeenAt"/>. null when the blocker was never in the room: the blocked member
    /// already sees the blocker offline without a time.
    /// </param>
    public async Task BlockedAsync(Guid roomId, Guid blockerId, Guid blockedId, DateTimeOffset? lastSeen)
    {
        if (lastSeen is { } since)
        {
            await hub.Clients.Clients(connections.Get(blockedId)).Receive(PresenceStore.Offline(roomId, blockerId, since));
        }

        await hub.Clients.Clients(connections.Get(blockerId)).Receive(ServerEnvelope(MessageTypes.RoomBlocksChanged, roomId, blockedId));
    }

    /// <param name="stillBlocked">The other member has blocked me too, so nothing is exchanged yet.</param>
    /// <param name="blockerLastSeen">When the blocker was last in the room, sent to the blocked member when nothing newer is cached.</param>
    /// <param name="blockedLastSeen">When the blocked member was last in the room, sent to the blocker when nothing newer is cached.</param>
    public async Task UnblockedAsync(Guid roomId, Guid blockerId, Guid blockedId, bool stillBlocked, DateTimeOffset? blockerLastSeen = null, DateTimeOffset? blockedLastSeen = null)
    {
        await hub.Clients.Clients(connections.Get(blockerId)).Receive(ServerEnvelope(MessageTypes.RoomBlocksChanged, roomId, blockedId));
        if (stillBlocked)
        {
            return;
        }

        var cached = store.GetRoom(roomId);
        await SendLatestAsync(blockerId, blockerLastSeen, blockedId);
        await SendLatestAsync(blockedId, blockedLastSeen, blockerId);

        async Task SendLatestAsync(Guid senderId, DateTimeOffset? lastSeen, Guid to)
        {
            var envelope = cached.FirstOrDefault(e => e.SenderId == senderId)
                ?? (lastSeen is { } since ? PresenceStore.Offline(roomId, senderId, since) : null);
            if (envelope is not null)
            {
                await hub.Clients.Clients(connections.Get(to)).Receive(envelope);
            }
        }
    }

    public async Task DissolvedAsync(Guid roomId, IReadOnlyList<Guid> memberIds)
    {
        var group = GroupName(roomId);
        await hub.Clients.Group(group).Receive(ServerEnvelope(MessageTypes.RoomDissolved, roomId, null));
        foreach (var memberId in memberIds)
        {
            foreach (var connectionId in connections.Get(memberId))
            {
                await hub.Groups.RemoveFromGroupAsync(connectionId, group);
            }
        }

        store.RemoveRoom(roomId);
    }

    /// <summary>
    /// The account signed in on another computer. The old computers are told why, then cut off a moment later so the
    /// message gets through; reconnecting fails because their token is no longer current.
    /// </summary>
    public async Task SessionReplacedAsync(Guid userId)
    {
        var old = connections.Get(userId);
        if (old.Count == 0)
        {
            return;
        }

        await hub.Clients.Clients(old).Receive(ServerEnvelope(MessageTypes.SessionReplaced, Guid.Empty, userId));
        _ = AbortLaterAsync(old);
    }

    private async Task AbortLaterAsync(IReadOnlyList<string> connectionIds)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), time);
        connections.Abort(connectionIds);
    }

    private static Envelope ServerEnvelope(string type, Guid roomId, Guid? userId) =>
        Envelope.Create(type, roomId, new RoomEventPayload(userId));
}
