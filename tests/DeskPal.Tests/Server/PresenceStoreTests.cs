using DeskPal.Server.Features.Presence;
using DeskPal.Shared.Messaging;

namespace DeskPal.Tests.Server;

public sealed class PresenceStoreTests
{
    [Fact]
    public void Latest_update_replaces_only_the_same_member_in_the_same_room()
    {
        var store = new PresenceStore();
        var first = new Envelope { Type = MessageTypes.PresenceUpdate, RoomId = Guid.NewGuid(), SenderId = Guid.NewGuid() };
        var otherRoom = first with { RoomId = Guid.NewGuid() };
        var otherMember = first with { SenderId = Guid.NewGuid() };
        var latest = first with { Ts = DateTimeOffset.UnixEpoch };
        store.Set(first);
        store.Set(otherRoom);
        store.Set(otherMember);
        store.Set(latest);

        var snapshot = store.GetRoom(first.RoomId);
        Assert.Equal(2, snapshot.Count);
        Assert.Contains(latest, snapshot);
        Assert.Contains(otherMember, snapshot);
        store.RemoveMember(first.RoomId, first.SenderId);
        Assert.Equal(otherMember, Assert.Single(store.GetRoom(first.RoomId)));
        Assert.Equal(otherRoom, Assert.Single(store.GetRoom(otherRoom.RoomId)));
        Assert.Equal(2, snapshot.Count);
    }

    [Fact]
    public void Removing_a_room_discards_all_members_and_allows_a_fresh_bucket()
    {
        var store = new PresenceStore();
        var first = new Envelope { Type = MessageTypes.PresenceUpdate, RoomId = Guid.NewGuid(), SenderId = Guid.NewGuid() };
        var otherRoom = first with { RoomId = Guid.NewGuid() };
        store.Set(first);
        store.Set(first with { SenderId = Guid.NewGuid() });
        store.Set(otherRoom);

        store.RemoveRoom(first.RoomId);
        Assert.Empty(store.GetRoom(first.RoomId));
        Assert.Equal(otherRoom, Assert.Single(store.GetRoom(otherRoom.RoomId)));
        store.Set(first);
        Assert.Equal(first, Assert.Single(store.GetRoom(first.RoomId)));
    }
}
