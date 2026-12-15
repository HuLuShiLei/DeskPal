using DeskPal.Server.Common;
using DeskPal.Server.Features.Rooms;
using DeskPal.Shared.Api;
using DeskPal.Shared.Messaging;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DeskPal.Server.Features.Presence;

[Authorize]
public sealed class PresenceHub(RoomService rooms, ConnectionRegistry connections, PresenceStore store, StatsRateLimiter statsLimiter, TimeProvider time)
    : Hub<IPresenceClient>
{
    public override async Task OnConnectedAsync()
    {
        var userId = Context.User!.GetUserId();
        connections.Add(userId, Context);

        foreach (var roomId in await rooms.GetRoomIdsForUserAsync(userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, RoomNotifier.GroupName(roomId));
            var peers = await rooms.GetBlockPeersAsync(roomId, userId);
            var lastSeen = await rooms.GetLastSeenForAsync(roomId, userId);
            foreach (var envelope in store.Replay(roomId, userId, peers, lastSeen))
            {
                await Clients.Caller.Receive(envelope);
            }
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.User!.GetUserId();
        if (connections.Remove(userId, Context.ConnectionId))
        {
            // Only the rooms I was in: the others already show when I left them.
            var now = time.GetUtcNow();
            var memberOf = await rooms.GetRoomIdsForUserAsync(userId);
            foreach (var roomId in store.LeaveAll(userId).Where(memberOf.Contains))
            {
                await LeftAsync(roomId, userId, now);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    public async Task Publish(Envelope envelope)
    {
        if (!MessageTypes.ClientPublishable.Contains(envelope.Type))
        {
            throw new HubException($"{ApiErrorCodes.HubUnsupportedType}: {envelope.Type}");
        }

        var userId = Context.User!.GetUserId();
        if (!await rooms.IsMemberAsync(userId, envelope.RoomId))
        {
            throw new HubException(ApiErrorCodes.HubNotMember);
        }

        var now = time.GetUtcNow();
        if (envelope.Type == MessageTypes.PresenceLeave)
        {
            // Leaving a room I am not in changes nothing; the client sends it for every other room once per run.
            if (store.Leave(userId, envelope.RoomId))
            {
                await LeftAsync(envelope.RoomId, userId, now);
            }

            return;
        }

        var stamped = envelope with { SenderId = userId, Ts = now };
        if (MessageTypes.Direct.Contains(stamped.Type))
        {
            await SendDirectAsync(stamped, userId);
            return;
        }

        stamped = stamped with { To = null };
        if (stamped.Type == MessageTypes.PresenceUpdate)
        {
            if (store.Enter(userId, stamped.RoomId))
            {
                await rooms.SetLastSeenAsync(stamped.RoomId, userId, now);
            }

            store.Set(stamped);
        }

        var peers = await rooms.GetBlockPeersAsync(stamped.RoomId, userId);
        IReadOnlyList<string> excluded = peers.Count == 0
            ? [Context.ConnectionId]
            : [Context.ConnectionId, .. connections.Get(peers)];
        await Clients.GroupExcept(RoomNotifier.GroupName(stamped.RoomId), excluded).Receive(stamped);
    }

    /// <summary>Records when I left the room and tells its members, except those blocked by or blocking me.</summary>
    private async Task LeftAsync(Guid roomId, Guid userId, DateTimeOffset now)
    {
        await rooms.SetLastSeenAsync(roomId, userId, now);
        var offline = PresenceStore.Offline(roomId, userId, now);
        store.Set(offline);
        var peers = await rooms.GetBlockPeersAsync(roomId, userId);
        var group = RoomNotifier.GroupName(roomId);
        var recipients = peers.Count == 0 ? Clients.Group(group) : Clients.GroupExcept(group, connections.Get(peers));
        await recipients.Receive(offline);
    }

    /// <summary>Delivered only when both are members of the room and neither blocked the other. Otherwise dropped without telling the sender why.</summary>
    private async Task SendDirectAsync(Envelope envelope, Guid senderId)
    {
        if (envelope.To is not { } to || to == senderId || !await rooms.IsMemberAsync(to, envelope.RoomId))
        {
            return;
        }

        if ((await rooms.GetBlockPeersAsync(envelope.RoomId, senderId)).Contains(to))
        {
            return;
        }

        if (envelope.Type == MessageTypes.StatsRequest && !statsLimiter.TryAcquire(senderId))
        {
            return;
        }

        await Clients.Clients(connections.Get(to)).Receive(envelope);
    }
}
