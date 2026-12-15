using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using DeskPal.Server.Data;
using DeskPal.Server.Features.Auth;
using DeskPal.Server.Features.Presence;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using DeskPal.Shared.Messaging;
using DeskPal.Shared.Presence;
using DeskPal.Shared.Stats;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DeskPal.Tests.Server;

public sealed class PresenceHubTests : IClassFixture<PresenceHubTests.ServerFactory>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly ServerFactory _factory;

    public PresenceHubTests(ServerFactory factory) => _factory = factory;

    [Fact]
    public async Task Presence_offline_and_leave_flow()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var carol = await RegisterAsync(http, "carol");
        var room = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), alice.Token);
        var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, alice.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token);
        Assert.Equal(invite.Code, (await GetAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invite", bob.Token)).Code);

        var (aliceHub, _) = await ConnectAsync(alice.Token);
        var (bobHub, bobInbox) = await ConnectAsync(bob.Token);

        var video = new PresenceSnapshot { State = PresenceState.Slacking, Category = ActivityCategory.Video, AppDisplayName = "哔哩哔哩", Since = DateTimeOffset.UtcNow };
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, video) with { SenderId = carol.UserId });
        var received = await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate);
        Assert.Equal(alice.UserId, received.SenderId);
        Assert.Equal(ActivityCategory.Video, received.ReadPayload<PresenceSnapshot>()!.Category);

        await SendAsync<RoomDto>(http, HttpMethod.Put, $"/api/rooms/{room.Id}", new RenameRoomRequest("我们家"), alice.Token);
        Assert.Equal(room.Id, (await NextAsync(bobInbox, e => e.Type == MessageTypes.RoomRenamed)).RoomId);

        var (carolHub, _) = await ConnectAsync(carol.Token);
        await Assert.ThrowsAsync<HubException>(() => carolHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, video)));
        await Assert.ThrowsAsync<HubException>(() => aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create("interaction.poke", room.Id, new RoomEventPayload(bob.UserId))));
        await Assert.ThrowsAsync<HubException>(() => aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.RoomDissolved, room.Id, new RoomEventPayload(null))));

        var (_, bobInbox2) = await ConnectAsync(bob.Token);
        var replayed = await NextAsync(bobInbox2, e => e.Type == MessageTypes.PresenceUpdate);
        Assert.Equal(PresenceState.Slacking, replayed.ReadPayload<PresenceSnapshot>()!.State);

        await aliceHub.DisposeAsync();
        var offline = await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate && e.ReadPayload<PresenceSnapshot>()!.State == PresenceState.Offline);
        Assert.Equal(alice.UserId, offline.SenderId);

        var (aliceHub2, _) = await ConnectAsync(alice.Token);
        await PostAsync<object>(http, $"/api/rooms/{room.Id}/leave", new { }, bob.Token);
        await NextAsync(bobInbox, e => e.Type == MessageTypes.RoomMemberLeft);
        await aliceHub2.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, video));
        await Task.Delay(500);
        var leaked = new List<Envelope>();
        while (bobInbox.TryRead(out var envelope))
        {
            leaked.Add(envelope);
        }

        Assert.DoesNotContain(leaked, e => e.Type == MessageTypes.PresenceUpdate && e.RoomId == room.Id);

        await bobHub.DisposeAsync();
    }

    [Fact]
    public async Task Blocking_stops_presence_both_ways_without_telling_the_blocked_member()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var carol = await RegisterAsync(http, "carol");
        var room = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), alice.Token);
        var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, alice.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), carol.Token);
        var (aliceHub, aliceInbox) = await ConnectAsync(alice.Token);
        var (bobHub, bobInbox) = await ConnectAsync(bob.Token);
        var (_, carolInbox) = await ConnectAsync(carol.Token);
        var working = new PresenceSnapshot { State = PresenceState.Working, Category = ActivityCategory.Work, Since = DateTimeOffset.UtcNow };
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, working));
        await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);
        await NextAsync(carolInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);

        await SendNoContentAsync(http, HttpMethod.Post, $"/api/rooms/{room.Id}/blocks", new BlockMemberRequest(bob.UserId), alice.Token);

        var shownOffline = await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate);
        Assert.Equal(alice.UserId, shownOffline.SenderId);
        Assert.Equal(PresenceState.Offline, shownOffline.ReadPayload<PresenceSnapshot>()!.State);
        var hiddenSince = shownOffline.ReadPayload<PresenceSnapshot>()!.Since;
        Assert.Equal(bob.UserId, (await NextAsync(aliceInbox, e => e.Type == MessageTypes.RoomBlocksChanged)).ReadPayload<RoomEventPayload>()!.UserId);

        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, working));
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, working));
        var seenByCarol = new[] { (await NextAsync(carolInbox, e => e.Type == MessageTypes.PresenceUpdate)).SenderId, (await NextAsync(carolInbox, e => e.Type == MessageTypes.PresenceUpdate)).SenderId };
        Assert.Equal(new[] { alice.UserId, bob.UserId }.Order(), seenByCarol.Order());
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type is MessageTypes.PresenceUpdate or MessageTypes.RoomBlocksChanged);
        Assert.DoesNotContain(Drain(aliceInbox), e => e.Type == MessageTypes.PresenceUpdate);

        var (_, bobInbox2) = await ConnectAsync(bob.Token);
        await Task.Delay(500);
        var replayed = Assert.Single(Drain(bobInbox2), e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId).ReadPayload<PresenceSnapshot>()!;
        Assert.Equal((PresenceState.Offline, hiddenSince), (replayed.State, replayed.Since));
        Assert.Empty((await GetAsync<List<RoomDto>>(http, "/api/rooms", bob.Token)).Single().Blocked!);
        Assert.Equal([bob.UserId], (await GetAsync<List<RoomDto>>(http, "/api/rooms", alice.Token)).Single().Blocked);

        await SendNoContentAsync(http, HttpMethod.Delete, $"/api/rooms/{room.Id}/blocks/{bob.UserId}", null, alice.Token);
        Assert.Equal(PresenceState.Working, (await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId)).ReadPayload<PresenceSnapshot>()!.State);
        Assert.Equal(PresenceState.Working, (await NextAsync(aliceInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == bob.UserId)).ReadPayload<PresenceSnapshot>()!.State);

        await aliceHub.DisposeAsync();
        await bobHub.DisposeAsync();
    }

    [Fact]
    public async Task Leaving_a_room_records_the_time_and_tells_only_that_room()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var home = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), bob.Token);
        var office = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Office"), bob.Token);
        foreach (var room in new[] { home, office })
        {
            var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, bob.Token);
            await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), alice.Token);
        }

        var (_, bobInbox) = await ConnectAsync(bob.Token);
        var working = new PresenceSnapshot { State = PresenceState.Working, Category = ActivityCategory.Work, Since = DateTimeOffset.UtcNow };
        bool OfflineFrom(Envelope e, Guid roomId) => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId && e.RoomId == roomId
            && e.ReadPayload<PresenceSnapshot>()!.State == PresenceState.Offline;

        // AC-1：进入房间后断开最后一个连接。
        var (aliceHub, _) = await ConnectAsync(alice.Token);
        Assert.Null(await LastSeenAsync(home.Id, alice.UserId));
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, home.Id, working));
        await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);
        var entered = await LastSeenAsync(home.Id, alice.UserId);
        Assert.NotNull(entered);
        await aliceHub.DisposeAsync();
        var disconnected = await NextAsync(bobInbox, e => OfflineFrom(e, home.Id));
        var disconnectedAt = disconnected.ReadPayload<PresenceSnapshot>()!.Since;
        Assert.True(disconnectedAt >= entered);
        Assert.Equal(disconnectedAt, await LastSeenAsync(home.Id, alice.UserId));
        Assert.Null(await LastSeenAsync(office.Id, alice.UserId));

        // AC-2：从 Home 切到 Office，之后断开。离线不发给本人。
        (aliceHub, var aliceInbox) = await ConnectAsync(alice.Token);
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, home.Id, working));
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceLeave, home.Id, new { }));
        var switchedAt = (await NextAsync(bobInbox, e => OfflineFrom(e, home.Id))).ReadPayload<PresenceSnapshot>()!.Since;
        Assert.Equal(switchedAt, await LastSeenAsync(home.Id, alice.UserId));
        await Task.Delay(300);
        Assert.DoesNotContain(Drain(aliceInbox), e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, office.Id, working));
        await NextAsync(bobInbox, e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId && e.RoomId == office.Id);
        await aliceHub.DisposeAsync();
        var officeOffline = (await NextAsync(bobInbox, e => OfflineFrom(e, office.Id))).ReadPayload<PresenceSnapshot>()!.Since;
        Assert.True(officeOffline >= switchedAt);
        Assert.Equal(officeOffline, await LastSeenAsync(office.Id, alice.UserId));
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(bobInbox), e => OfflineFrom(e, home.Id));
        Assert.Equal(switchedAt, await LastSeenAsync(home.Id, alice.UserId));

        // AC-3：在 Home 里选「无房间」。客户端对每个房间都发离开，只有进入过的 Home 收到离线，Office 的时间不变。
        (aliceHub, _) = await ConnectAsync(alice.Token);
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, home.Id, working));
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceLeave, home.Id, new { }));
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceLeave, office.Id, new { }));
        var noRoomAt = (await NextAsync(bobInbox, e => OfflineFrom(e, home.Id))).ReadPayload<PresenceSnapshot>()!.Since;
        Assert.Equal(noRoomAt, await LastSeenAsync(home.Id, alice.UserId));
        await aliceHub.DisposeAsync();
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);
        Assert.Equal(officeOffline, await LastSeenAsync(office.Id, alice.UserId));

        // 离开消息不是成员发的会被拒绝，也不会转发原消息。
        var (carolHub, _) = await ConnectAsync((await RegisterAsync(http, "carol")).Token);
        await Assert.ThrowsAsync<HubException>(() => carolHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceLeave, home.Id, new { })));
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type == MessageTypes.PresenceLeave);
        await carolHub.DisposeAsync();
    }

    [Fact]
    public async Task Last_seen_times_survive_a_server_restart_and_reach_new_members()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var carol = await RegisterAsync(http, "carol");
        var dave = await RegisterAsync(http, "dave");
        var room = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), bob.Token);
        var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, bob.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), alice.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), carol.Token);

        var (watcher, watcherInbox) = await ConnectAsync(bob.Token);
        var (aliceHub, _) = await ConnectAsync(alice.Token);
        await aliceHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, room.Id, new PresenceSnapshot { State = PresenceState.Working, Since = DateTimeOffset.UtcNow }));
        await aliceHub.DisposeAsync();
        await NextAsync(watcherInbox, e => e.Type == MessageTypes.PresenceUpdate && e.ReadPayload<PresenceSnapshot>()!.State == PresenceState.Offline);
        await watcher.DisposeAsync();
        var lastSeen = await LastSeenAsync(room.Id, alice.UserId);
        Assert.NotNull(lastSeen);

        // AC-4、AC-5：新的 Server 进程（PresenceStore 是空的），同一个数据库。carol 从没进入过房间，什么都不补发。
        await using var restarted = _factory.WithWebHostBuilder(_ => { });
        var (bobHub, bobInbox) = await ConnectAsync(bob.Token, restarted);
        await Task.Delay(500);
        var replayed = Drain(bobInbox).Where(e => e.Type == MessageTypes.PresenceUpdate).ToList();
        var offline = Assert.Single(replayed);
        Assert.Equal(alice.UserId, offline.SenderId);
        Assert.Equal((PresenceState.Offline, lastSeen), (offline.ReadPayload<PresenceSnapshot>()!.State, offline.ReadPayload<PresenceSnapshot>()!.Since));

        // 新加入的成员同样收到。
        var restartedHttp = restarted.CreateClient();
        var (daveHub, daveInbox) = await ConnectAsync(dave.Token, restarted);
        await PostAsync<RoomDto>(restartedHttp, "/api/rooms/join", new JoinRoomRequest(invite.Code), dave.Token);
        var seenByDave = await NextAsync(daveInbox, e => e.Type == MessageTypes.PresenceUpdate);
        Assert.Equal((alice.UserId, lastSeen), (seenByDave.SenderId, seenByDave.ReadPayload<PresenceSnapshot>()!.Since));
        await Task.Delay(300);
        Assert.DoesNotContain(Drain(daveInbox), e => e.Type == MessageTypes.PresenceUpdate);

        await bobHub.DisposeAsync();
        await daveHub.DisposeAsync();
    }

    [Fact]
    public async Task A_blocked_member_keeps_seeing_the_blocker_leave_at_the_same_time()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var home = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), alice.Token);
        var office = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Office"), alice.Token);
        foreach (var room in new[] { home, office })
        {
            var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, alice.Token);
            await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token);
        }

        var working = new PresenceSnapshot { State = PresenceState.Working, Since = DateTimeOffset.UtcNow };
        var (aliceHub, aliceInbox) = await ConnectAsync(alice.Token);
        var (bobHub, _) = await ConnectAsync(bob.Token);
        bool FromBob(Envelope e, Guid roomId) => e.Type == MessageTypes.PresenceUpdate && e.SenderId == bob.UserId && e.RoomId == roomId;

        // B（bob）在 Home 里屏蔽 A（alice）：A 看到 bob 在屏蔽那一刻离开。
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, home.Id, working));
        await NextAsync(aliceInbox, e => FromBob(e, home.Id));
        await SendNoContentAsync(http, HttpMethod.Post, $"/api/rooms/{home.Id}/blocks", new BlockMemberRequest(alice.UserId), bob.Token);
        var hidden = (await NextAsync(aliceInbox, e => FromBob(e, home.Id))).ReadPayload<PresenceSnapshot>()!;
        Assert.Equal(PresenceState.Offline, hidden.State);
        DateTimeOffset blockedAt;
        using (var scope = _factory.Services.CreateScope())
        {
            blockedAt = (await scope.ServiceProvider.GetRequiredService<DeskPalDbContext>().RoomBlocks.AsNoTracking().SingleAsync(b => b.RoomId == home.Id && b.BlockerId == bob.UserId)).CreatedAt;
        }

        Assert.True(hidden.Since <= blockedAt);

        // B 切到 Office、断开、重连再进入 Home：A 收不到 Home 里 bob 的任何消息，重连后看到的时间不变。
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceLeave, home.Id, new { }));
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, office.Id, working));
        await NextAsync(aliceInbox, e => FromBob(e, office.Id));
        await bobHub.DisposeAsync();
        await NextAsync(aliceInbox, e => FromBob(e, office.Id) && e.ReadPayload<PresenceSnapshot>()!.State == PresenceState.Offline);
        (bobHub, _) = await ConnectAsync(bob.Token);
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.PresenceUpdate, home.Id, working));
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(aliceInbox), e => FromBob(e, home.Id));
        await aliceHub.DisposeAsync();
        (aliceHub, aliceInbox) = await ConnectAsync(alice.Token);
        await Task.Delay(500);
        var replayed = Assert.Single(Drain(aliceInbox), e => FromBob(e, home.Id)).ReadPayload<PresenceSnapshot>()!;
        Assert.Equal((PresenceState.Offline, hidden.Since), (replayed.State, replayed.Since));

        // 屏蔽前 bob 已经离开 Office：A 看到的仍是那个更早的离开时间。
        var officeLeftAt = await LastSeenAsync(office.Id, bob.UserId);
        await SendNoContentAsync(http, HttpMethod.Post, $"/api/rooms/{office.Id}/blocks", new BlockMemberRequest(alice.UserId), bob.Token);
        var officeHidden = (await NextAsync(aliceInbox, e => FromBob(e, office.Id))).ReadPayload<PresenceSnapshot>()!;
        Assert.Equal((PresenceState.Offline, officeLeftAt), (officeHidden.State, officeHidden.Since));

        // 屏蔽者看被屏蔽的人：不补发时间（显示「已屏蔽」）。
        var (_, bobInbox) = await ConnectAsync(bob.Token);
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type == MessageTypes.PresenceUpdate && e.SenderId == alice.UserId);

        await aliceHub.DisposeAsync();
        await bobHub.DisposeAsync();
    }

    [Fact]
    public async Task Signing_in_again_signs_out_the_other_computer()
    {
        var http = _factory.CreateClient();
        var name = $"solo{Guid.NewGuid():N}"[..20];
        var first = await PostAsync<AuthResponse>(http, "/api/auth/register", new RegisterRequest(name, "solo", "password123"), null);
        var (firstHub, firstInbox) = await ConnectAsync(first.Token);
        var closed = new TaskCompletionSource();
        firstHub.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };

        var second = await PostAsync<AuthResponse>(http, "/api/auth/login", new LoginRequest(name, "password123"), null);

        Assert.Equal(first.UserId, (await NextAsync(firstInbox, e => e.Type == MessageTypes.SessionReplaced)).ReadPayload<RoomEventPayload>()!.UserId);
        await closed.Task.WaitAsync(Wait);
        using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/me") { Headers = { Authorization = new("Bearer", first.Token) } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(stale)).StatusCode);
        var reconnect = await Assert.ThrowsAsync<HttpRequestException>(() => ConnectAsync(first.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, reconnect.StatusCode);

        Assert.Equal(second.UserId, (await GetAsync<AuthResponse>(http, "/api/me", second.Token)).UserId);
        var (secondHub, _) = await ConnectAsync(second.Token);
        await secondHub.DisposeAsync();
    }

    [Fact]
    public async Task Tokens_issued_before_sessions_work_until_the_next_sign_in()
    {
        var http = _factory.CreateClient();
        var name = $"old{Guid.NewGuid():N}"[..20];
        var registered = await PostAsync<AuthResponse>(http, "/api/auth/register", new RegisterRequest(name, "old", "password123"), null);
        string legacyToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskPalDbContext>();
            var user = await db.Users.SingleAsync(u => u.Id == registered.UserId);
            user.SessionId = null;
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<SessionCache>().Set(user.Id, null);
            legacyToken = scope.ServiceProvider.GetRequiredService<TokenService>().Create(user);
        }

        Assert.Equal(registered.UserId, (await GetAsync<AuthResponse>(http, "/api/me", legacyToken)).UserId);

        await PostAsync<AuthResponse>(http, "/api/auth/login", new LoginRequest(name, "password123"), null);
        using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/me") { Headers = { Authorization = new("Bearer", legacyToken) } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(stale)).StatusCode);
    }
    [Fact]
    public async Task Stats_messages_reach_only_the_target_member_and_respect_blocks_and_the_rate_limit()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var carol = await RegisterAsync(http, "carol");
        var dave = await RegisterAsync(http, "dave");
        var room = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), alice.Token);
        var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, alice.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), carol.Token);
        var (aliceHub, aliceInbox) = await ConnectAsync(alice.Token);
        var (bobHub, bobInbox) = await ConnectAsync(bob.Token);
        var (carolHub, carolInbox) = await ConnectAsync(carol.Token);
        var (_, daveInbox) = await ConnectAsync(dave.Token);

        var saved = await SendAsync<PrivacyProfileDto>(http, HttpMethod.Put, $"/api/rooms/{room.Id}/privacy", new PrivacyProfileDto(new(), ShareStats: true, StatsDays: 3), bob.Token);
        Assert.Equal((true, 3), (saved.ShareStats, saved.StatsDays));
        Assert.Equal(bob.UserId, (await NextAsync(aliceInbox, e => e.Type == MessageTypes.MemberSharingChanged)).ReadPayload<RoomEventPayload>()!.UserId);
        var shared = (await GetAsync<List<RoomDto>>(http, "/api/rooms", alice.Token)).Single().Members.Single(m => m.UserId == bob.UserId);
        Assert.Equal((true, 3), (shared.ShareStats, shared.StatsDays));
        var levelsOnly = await SendAsync<PrivacyProfileDto>(http, HttpMethod.Put, $"/api/rooms/{room.Id}/privacy", new PrivacyProfileDto(new() { [ActivityCategory.Work] = PrivacyLevel.Detail }), bob.Token);
        Assert.Equal((true, 3, PrivacyLevel.Detail), (levelsOnly.ShareStats, levelsOnly.StatsDays, levelsOnly.Levels[ActivityCategory.Work]));
        using (var invalid = new HttpRequestMessage(HttpMethod.Put, $"/api/rooms/{room.Id}/privacy")
        {
            Content = JsonContent.Create(new PrivacyProfileDto(new(), true, 5), options: DeskPalJson.Options),
            Headers = { Authorization = new("Bearer", bob.Token) },
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(invalid)).StatusCode);
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        Envelope Request(Guid to) => Envelope.Create(MessageTypes.StatsRequest, room.Id, new StatsRequestPayload(Guid.NewGuid(), today, today, "key")) with { To = to };
        await aliceHub.InvokeAsync(HubContract.Publish, Request(bob.UserId));
        var received = await NextAsync(bobInbox, e => e.Type == MessageTypes.StatsRequest);
        Assert.Equal((alice.UserId, bob.UserId), (received.SenderId, received.To));
        await aliceHub.InvokeAsync(HubContract.Publish, Request(dave.UserId));
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(carolInbox), e => e.Type == MessageTypes.StatsRequest);
        Assert.DoesNotContain(Drain(daveInbox), e => e.Type == MessageTypes.StatsRequest);

        await SendNoContentAsync(http, HttpMethod.Post, $"/api/rooms/{room.Id}/blocks", new BlockMemberRequest(alice.UserId), bob.Token);
        await aliceHub.InvokeAsync(HubContract.Publish, Request(bob.UserId));
        await bobHub.InvokeAsync(HubContract.Publish, Envelope.Create(MessageTypes.StatsResponse, room.Id, new StatsResponsePayload(Guid.NewGuid(), Error: "x")) with { To = alice.UserId });
        await Task.Delay(500);
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type == MessageTypes.StatsRequest);
        Assert.DoesNotContain(Drain(aliceInbox), e => e.Type == MessageTypes.StatsResponse);

        for (var i = 0; i < StatsRateLimiter.PerMinute + 2; i++)
        {
            await carolHub.InvokeAsync(HubContract.Publish, Request(bob.UserId));
        }

        // 先等放行的那几条都到，再留一点时间看有没有多出来的；只等固定时间的话，机器忙时消息还没到齐就会少数。
        for (var i = 0; i < StatsRateLimiter.PerMinute; i++)
        {
            await NextAsync(bobInbox, e => e.Type == MessageTypes.StatsRequest && e.SenderId == carol.UserId);
        }

        await Task.Delay(800);
        Assert.DoesNotContain(Drain(bobInbox), e => e.Type == MessageTypes.StatsRequest && e.SenderId == carol.UserId);

        await aliceHub.DisposeAsync();
        await bobHub.DisposeAsync();
        await carolHub.DisposeAsync();
    }

    private static List<Envelope> Drain(ChannelReader<Envelope> inbox)
    {
        var items = new List<Envelope>();
        while (inbox.TryRead(out var envelope))
        {
            items.Add(envelope);
        }

        return items;
    }

    private static async Task<T> GetAsync<T>(HttpClient http, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path) { Headers = { Authorization = new("Bearer", token) } };
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(DeskPalJson.Options))!;
    }

    private static async Task SendNoContentAsync(HttpClient http, HttpMethod method, string path, object? body, string token)
    {
        using var request = new HttpRequestMessage(method, path) { Headers = { Authorization = new("Bearer", token) } };
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: DeskPalJson.Options);
        }

        using var response = await http.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Renaming_tells_room_members_and_allows_duplicate_names()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var room = await PostAsync<RoomDto>(http, "/api/rooms", new CreateRoomRequest("Home"), alice.Token);
        var invite = await PostAsync<InviteDto>(http, $"/api/rooms/{room.Id}/invites", new { }, alice.Token);
        await PostAsync<RoomDto>(http, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token);
        var (_, aliceInbox) = await ConnectAsync(alice.Token);
        var (bobHub, bobInbox) = await ConnectAsync(bob.Token);

        var renamed = await SendAsync<AuthResponse>(http, HttpMethod.Put, "/api/me/displayName", new UpdateDisplayNameRequest(" bob "), alice.Token);

        Assert.Equal("bob", renamed.DisplayName);
        Assert.Equal(alice.UserId, (await NextAsync(bobInbox, e => e.Type == MessageTypes.MemberRenamed)).ReadPayload<RoomEventPayload>()!.UserId);
        Assert.Equal(room.Id, (await NextAsync(aliceInbox, e => e.Type == MessageTypes.MemberRenamed)).RoomId);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/rooms") { Headers = { Authorization = new("Bearer", bob.Token) } };
        var rooms = await (await http.SendAsync(request)).Content.ReadFromJsonAsync<List<RoomDto>>(DeskPalJson.Options);
        Assert.All(rooms!.Single().Members, m => Assert.Equal("bob", m.DisplayName));

        using var invalid = new HttpRequestMessage(HttpMethod.Put, "/api/me/displayName")
        {
            Content = JsonContent.Create(new UpdateDisplayNameRequest(new string('名', 21)), options: DeskPalJson.Options),
            Headers = { Authorization = new("Bearer", alice.Token) },
        };
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.SendAsync(invalid)).StatusCode);

        await bobHub.DisposeAsync();
    }

    private async Task<DateTimeOffset?> LastSeenAsync(Guid roomId, Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DeskPalDbContext>();
        return await db.RoomMembers.AsNoTracking().Where(m => m.RoomId == roomId && m.UserId == userId).Select(m => m.LastSeenAt).SingleAsync();
    }

    private async Task<(HubConnection Hub, ChannelReader<Envelope> Inbox)> ConnectAsync(string token, WebApplicationFactory<Program>? factory = null)
    {
        var server = (factory ?? _factory).Server;
        var inbox = Channel.CreateUnbounded<Envelope>();
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, HubContract.Path.TrimStart('/')), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .Build();
        hub.On<Envelope>(HubContract.Receive, e => inbox.Writer.TryWrite(e));
        await hub.StartAsync();
        // StartAsync 可能在 OnConnectedAsync 把连接加进房间 Group 之前返回；Hub 要等 OnConnectedAsync 结束才处理调用，往返一次再继续。
        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync(HubContract.Publish, Envelope.Create("test.ready", Guid.Empty, new { })));
        return (hub, inbox.Reader);
    }

    private static async Task<Envelope> NextAsync(ChannelReader<Envelope> inbox, Func<Envelope, bool> match)
    {
        using var cts = new CancellationTokenSource(Wait);
        while (true)
        {
            var envelope = await inbox.ReadAsync(cts.Token);
            if (match(envelope))
            {
                return envelope;
            }
        }
    }

    private static Task<AuthResponse> RegisterAsync(HttpClient http, string name) =>
        PostAsync<AuthResponse>(http, "/api/auth/register", new RegisterRequest($"{name}{Guid.NewGuid():N}"[..20], name, "password123"), null);

    private static Task<T> PostAsync<T>(HttpClient http, string path, object body, string? token) =>
        SendAsync<T>(http, HttpMethod.Post, path, body, token);

    private static async Task<T> SendAsync<T>(HttpClient http, HttpMethod method, string path, object body, string? token)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, body.GetType(), options: DeskPalJson.Options) };
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(DeskPalJson.Options))!;
    }

    public sealed class ServerFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"deskpal-test-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            File.Delete(_dbPath);
        }
    }
}