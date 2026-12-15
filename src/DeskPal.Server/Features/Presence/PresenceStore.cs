using System.Collections.Concurrent;
using DeskPal.Shared.Messaging;
using DeskPal.Shared.Presence;

namespace DeskPal.Server.Features.Presence;

/// <summary>
/// Latest presence.update envelope per Room member, and the rooms each user is in on the current connections. Memory
/// only, never written to the database.
/// </summary>
public sealed class PresenceStore
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Envelope>> _rooms = new();
    private readonly Dictionary<Guid, HashSet<Guid>> _entered = new();

    public void Set(Envelope envelope)
    {
        var room = _rooms.GetOrAdd(envelope.RoomId, static _ => new());
        lock (room)
        {
            // A concurrent removal wins over an in-flight publish for the old room.
            if (_rooms.TryGetValue(envelope.RoomId, out var current) && current == room)
            {
                room[envelope.SenderId] = envelope;
            }
        }
    }

    public IReadOnlyList<Envelope> GetRoom(Guid roomId) =>
        _rooms.TryGetValue(roomId, out var room) ? room.Values.ToList() : [];

    /// <summary>
    /// What a member is sent about the others in a room: their cached envelopes, and for members with nothing cached
    /// an offline envelope at the time they were last seen. <paramref name="lastSeen"/> already holds what this viewer
    /// may see (see <c>RoomService.GetLastSeenForAsync</c>); cached envelopes of <paramref name="blockPeers"/> are never sent.
    /// </summary>
    public IReadOnlyList<Envelope> Replay(Guid roomId, Guid viewerId, IReadOnlySet<Guid> blockPeers, IReadOnlyDictionary<Guid, DateTimeOffset> lastSeen)
    {
        var cached = GetRoom(roomId).Where(e => e.SenderId != viewerId && !blockPeers.Contains(e.SenderId)).ToList();
        var sent = cached.Select(e => e.SenderId).ToHashSet();
        var offline = lastSeen.Where(p => p.Key != viewerId && !sent.Contains(p.Key)).Select(p => Offline(roomId, p.Key, p.Value));
        return [.. cached, .. offline];
    }

    /// <summary>An offline presence.update made by the server, as if the member had sent it at <paramref name="since"/>.</summary>
    public static Envelope Offline(Guid roomId, Guid userId, DateTimeOffset since) =>
        Envelope.Create(MessageTypes.PresenceUpdate, roomId, PresenceSnapshot.Offline(since)) with { SenderId = userId, Ts = since };

    /// <returns>True when the user was not in the room yet.</returns>
    public bool Enter(Guid userId, Guid roomId)
    {
        lock (_entered)
        {
            if (!_entered.TryGetValue(userId, out var rooms))
            {
                _entered[userId] = rooms = new();
            }

            return rooms.Add(roomId);
        }
    }

    /// <returns>True when the user was in the room.</returns>
    public bool Leave(Guid userId, Guid roomId)
    {
        lock (_entered)
        {
            return _entered.TryGetValue(userId, out var rooms) && rooms.Remove(roomId);
        }
    }

    /// <summary>The user's last connection closed. Returns the rooms the user was in.</summary>
    public IReadOnlyList<Guid> LeaveAll(Guid userId)
    {
        lock (_entered)
        {
            return _entered.Remove(userId, out var rooms) ? rooms.ToList() : [];
        }
    }

    public bool IsInRoom(Guid userId, Guid roomId)
    {
        lock (_entered)
        {
            return _entered.TryGetValue(userId, out var rooms) && rooms.Contains(roomId);
        }
    }

    public void RemoveMember(Guid roomId, Guid userId)
    {
        if (_rooms.TryGetValue(roomId, out var room))
        {
            room.TryRemove(userId, out _);
        }

        Leave(userId, roomId);
    }

    public void RemoveRoom(Guid roomId)
    {
        if (_rooms.TryGetValue(roomId, out var room))
        {
            lock (room)
            {
                _rooms.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<Guid, Envelope>>(roomId, room));
            }
        }

        lock (_entered)
        {
            foreach (var rooms in _entered.Values)
            {
                rooms.Remove(roomId);
            }
        }
    }
}
