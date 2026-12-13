using System.Collections.Concurrent;
using DeskPal.Shared.Messaging;

namespace DeskPal.Server.Features.Presence;

/// <summary>Latest presence.update envelope per Room member. Memory only, never written to the database.</summary>
public sealed class PresenceStore
{
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Envelope>> _rooms = new();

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

    public void RemoveMember(Guid roomId, Guid userId)
    {
        if (_rooms.TryGetValue(roomId, out var room))
        {
            room.TryRemove(userId, out _);
        }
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
    }
}
