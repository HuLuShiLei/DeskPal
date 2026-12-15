using System.Globalization;
using System.Text.Json;
using DeskPal.Client.Core.Classification;
using DeskPal.Client.Core.Presence;
using DeskPal.Client.Core.Ui;
using DeskPal.Client.Core.Usage;
using DeskPal.Shared;
using DeskPal.Shared.Api;
using DeskPal.Shared.Presence;

namespace DeskPal.Tests.Ui;

public class PanelStateBuilderTests
{
    [Fact]
    public void Member_cards_use_three_lines_and_skip_me()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default());

        Assert.Equal(["Bob", "Carol"], state.Members.Select(m => m.Name));
        var bob = state.Members[0];
        Assert.True(bob.Online);
        Assert.True(bob.ShareStats);
        Assert.Equal("在看视频", bob.View.Headline);
        Assert.Equal("哔哩哔哩", bob.View.App);
        Assert.EndsWith("…", bob.View.Detail);
        Assert.Equal("已持续 12 分钟", bob.Meta);
        Assert.True(bob.Pinned);

        var carol = state.Members[1];
        Assert.False(carol.Online);
        Assert.Equal("离线", carol.View.Headline);
        Assert.Equal("3 小时前在线", carol.Meta);
        Assert.False(carol.Pinned);
        Assert.Null(state.EmptyHint);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Signup_invites_page_needs_an_admin_on_a_server_that_requires_them(bool admin, bool enabled, bool shown)
    {
        var input = PanelSamples.Default() with { SignupInvitesEnabled = enabled };
        input = input with { Settings = input.Settings with { IsAdmin = admin } };

        Assert.Equal(shown, PanelStateBuilder.Build(input).SignupInvites);
    }

    [Theory]
    [InlineData(30, "刚刚在线", "Last seen just now")]
    [InlineData(-90, "刚刚在线", "Last seen just now")]
    [InlineData(60, "1 分钟前在线", "Last seen 1 min ago")]
    [InlineData(59 * 60 + 59, "59 分钟前在线", "Last seen 59 min ago")]
    [InlineData(3600, "1 小时前在线", "Last seen 1 h ago")]
    [InlineData(5 * 3600 + 59 * 60, "5 小时前在线", "Last seen 5 h ago")]
    [InlineData(86400, "1 天前在线", "Last seen 1 day ago")]
    [InlineData(3 * 86400 + 23 * 3600, "3 天前在线", "Last seen 3 days ago")]
    [InlineData(365 * 86400, "365 天前在线", "Last seen 365 days ago")]
    public void An_offline_member_shows_how_long_ago_they_were_in_the_room(int secondsAgo, string zh, string en)
    {
        var input = PanelSamples.Default() with
        {
            PresenceOf = (_, user) => user == PanelSamples.Carol ? PresenceSnapshot.Offline(PanelSamples.Now.AddSeconds(-secondsAgo)) : null,
        };

        Assert.Equal(zh, PanelStateBuilder.Build(input).Members.Single(m => m.Name == "Carol").Meta);
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(en, PanelStateBuilder.Build(input).Members.Single(m => m.Name == "Carol").Meta);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void The_last_seen_time_moves_on_without_a_new_message_and_is_empty_without_a_record()
    {
        var left = PanelSamples.Now;
        var input = PanelSamples.Default() with
        {
            PresenceOf = (_, user) => user == PanelSamples.Carol ? PresenceSnapshot.Offline(left) : null,
        };
        string CarolAt(DateTimeOffset now) => PanelStateBuilder.Build(input with { Now = now }).Members.Single(m => m.Name == "Carol").Meta;

        Assert.Equal("刚刚在线", CarolAt(left.AddSeconds(59)));
        Assert.Equal("1 分钟前在线", CarolAt(left.AddMinutes(1)));
        Assert.Equal("2 小时前在线", CarolAt(left.AddHours(2).AddMinutes(30)));

        var never = PanelStateBuilder.Build(input with { PresenceOf = (_, _) => null }).Members.Single(m => m.Name == "Carol");
        Assert.Equal(("离线", ""), (never.View.Headline, never.Meta));
    }

    [Fact]
    public void Members_cannot_tell_paused_sharing_from_away()
    {
        var since = PanelSamples.Now.AddMinutes(-25);
        var profile = new PrivacyProfile { Levels = { [ActivityCategory.Work] = PrivacyLevel.Detail } };
        var paused = PrivacyFilter.ForRoom(new CommittedPresence(new LocalPresence(PresenceState.Paused, ActivityCategory.None, null, null), since), profile);
        var away = PrivacyFilter.ForRoom(new CommittedPresence(new LocalPresence(PresenceState.Away, ActivityCategory.None, null, null), since), profile);
        MemberItem Bob(PresenceSnapshot snapshot) => PanelStateBuilder.Build(PanelSamples.Default() with
        {
            PresenceOf = (_, user) => user == PanelSamples.Bob ? snapshot with { Client = ClientKinds.Windows } : null,
        }).Members.Single(m => m.Name == "Bob");

        Assert.Equal(Bob(away), Bob(paused));
        Assert.Equal(("暂离", "已持续 25 分钟"), (Bob(paused).View.Headline, Bob(paused).Meta));
    }

    [Fact]
    public void Paused_sharing_tells_me_the_room_sees_away()
    {
        var me = PanelStateBuilder.Build(PanelSamples.Guest()).Me;
        Assert.Equal("暂停分享", me.View.Headline);
        Assert.Equal("房间成员看到「暂离」", me.SeenAs);
        Assert.Equal("暂离", me.Visible);

        Assert.Null(PanelStateBuilder.Build(PanelSamples.Guest() with { SelectedRoom = null }).Me.SeenAs);
        Assert.Null(PanelStateBuilder.Build(PanelSamples.Default()).Me.SeenAs);
    }

    [Fact]
    public void Sharing_member_loses_the_stats_button_when_offline()
    {
        var offline = new PresenceSnapshot { State = PresenceState.Offline, Since = PanelSamples.Now };
        var input = PanelSamples.Default() with
        {
            PresenceOf = (_, user) => user == PanelSamples.Bob ? offline : null,
        };

        var bob = PanelStateBuilder.Build(input).Members.Single(m => m.Name == "Bob");
        Assert.False(bob.Online);
        Assert.Equal("离线", bob.View.Headline);
        Assert.False(bob.ShareStats);
    }

    [Fact]
    public void Members_follow_my_order_and_new_members_go_last()
    {
        var room = PanelSamples.OwnedRoom with
        {
            Members = [.. PanelSamples.OwnedRoom.Members, new RoomMemberDto(PanelSamples.Dave, "Dave", RoomRole.Member, PanelSamples.Now)],
        };
        var working = new PresenceSnapshot { State = PresenceState.Working, Since = PanelSamples.Now };
        var input = PanelSamples.Default() with
        {
            SelectedRoom = room,
            PresenceOf = (_, _) => working,
            MemberOrder = [PanelSamples.Carol, Guid.NewGuid(), PanelSamples.Bob],
        };

        Assert.Equal(["Carol", "Bob", "Dave"], PanelStateBuilder.Build(input).Members.Select(m => m.Name));
    }

    [Fact]
    public void Offline_and_blocked_members_go_last_and_come_back_to_their_place()
    {
        var room = PanelSamples.OwnedRoom with
        {
            Members = [.. PanelSamples.OwnedRoom.Members, new RoomMemberDto(PanelSamples.Dave, "Dave", RoomRole.Member, PanelSamples.Now)],
        };
        var working = new PresenceSnapshot { State = PresenceState.Working, Since = PanelSamples.Now };
        var input = PanelSamples.Default() with
        {
            SelectedRoom = room,
            MemberOrder = [PanelSamples.Carol, PanelSamples.Bob, PanelSamples.Dave],
        };
        PanelInput Dropped(TimeSpan ago) => input with
        {
            PresenceOf = (_, user) => user == PanelSamples.Carol ? PresenceSnapshot.Offline(PanelSamples.Now - ago) : working,
        };

        var reconnecting = PanelStateBuilder.Build(Dropped(TimeSpan.FromSeconds(59))).Members;
        Assert.Equal(["Carol", "Bob", "Dave"], reconnecting.Select(m => m.Name));
        Assert.False(reconnecting[0].Online);

        var away = Dropped(MemberOrder.OfflineDelay);
        Assert.Equal(["Bob", "Dave", "Carol"], PanelStateBuilder.Build(away).Members.Select(m => m.Name));

        var blocked = away with { SelectedRoom = room with { Blocked = [PanelSamples.Bob] } };
        Assert.Equal(["Dave", "Carol", "Bob"], PanelStateBuilder.Build(blocked).Members.Select(m => m.Name));

        var back = input with { PresenceOf = (_, _) => working };
        Assert.Equal(["Carol", "Bob", "Dave"], PanelStateBuilder.Build(back).Members.Select(m => m.Name));
    }

    [Fact]
    public void Reorder_keeps_offline_members_in_their_saved_place()
    {
        var online = new PresenceView("工作中", null, null);
        var offline = new PresenceView("离线", null, null);
        MemberItem Item(Guid id, bool isOnline) => new(id, id.ToString(), false, isOnline, isOnline ? online : offline, "", Trailing: !isOnline);
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid(), e = Guid.NewGuid();
        List<Guid> saved = [a, b, c, d];
        List<MemberItem> shown = [Item(a, true), Item(c, true), Item(d, true), Item(e, true), Item(b, false)];

        Assert.Equal([d, b, a, c, e], MemberOrder.Merge(saved, shown, [d, a, c, e, b]));
        Assert.Equal([a, b, c, d, e], MemberOrder.Merge(saved, shown, [b, a, c, d, e]));
        Assert.Equal([e, b, a, c, d], MemberOrder.Merge(saved, shown, [e, Guid.NewGuid(), e]));
    }

    [Fact]
    public void Blocked_member_shows_no_presence_and_cannot_stay_pinned()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default() with { SelectedRoom = PanelSamples.OwnedRoom with { Blocked = [PanelSamples.Bob] } });

        var bob = state.Members.Single(m => m.Name == "Bob");
        Assert.True(bob.Blocked);
        Assert.False(bob.Online);
        Assert.False(bob.Pinned);
        Assert.Equal("已屏蔽", bob.View.Headline);
        Assert.Null(bob.View.App);
        Assert.Equal("", bob.Meta);
        Assert.False(state.Members.Single(m => m.Name == "Carol").Blocked);
    }

    [Fact]
    public void My_status_shows_what_the_room_gets_with_a_countdown_to_the_pending_one()
    {
        var me = PanelStateBuilder.Build(PanelSamples.Default()).Me;

        Assert.Equal(new PresenceView("其他活动", "Cursor", null, "other"), me.View);
        Assert.Equal("类别：其他\n应用：Cursor\n标题：roadmap.md - idea1 - Cursor", me.Full);
        Assert.Equal("已持续 1 分钟", me.Meta);
        Assert.Equal(new PresenceView("工作中", null, null, "work"), me.Pending!.View);
        Assert.Equal(7000, me.Pending.RemainingMs);
        Assert.Equal(10, me.Pending.TotalSeconds);
        Assert.Equal("类别：工作\n应用：Cursor\n标题：plan.md - idea1 - Cursor", me.Pending.Full);
        Assert.Equal("「Cursor」按默认分类识别。", me.Source);
        Assert.Equal("其他活动 · Cursor", me.Visible);
    }

    [Fact]
    public void Detail_only_change_shows_the_local_title_without_a_countdown()
    {
        var input = PanelSamples.Default();
        var committed = input.Local! with { Detail = "old.md - idea1 - Cursor" };
        var me = PanelStateBuilder.Build(input with
        {
            Committed = new CommittedPresence(committed, PanelSamples.Now.AddSeconds(-20)),
            PendingDeadline = null,
            PrivacyOf = _ => new PrivacyProfile { Levels = { [ActivityCategory.Work] = PrivacyLevel.Detail } },
        }).Me;

        Assert.Equal("plan.md - idea1 - Cursor", me.View.Detail);
        Assert.Null(me.Pending);
        Assert.Equal("刚刚开始", me.Meta);
    }

    [Theory]
    [InlineData(PrivacyLevel.StateOnly, null, null)]
    [InlineData(PrivacyLevel.Category, "Cursor", null)]
    [InlineData(PrivacyLevel.Detail, "Cursor", "plan.md - idea1 - Cursor")]
    public void My_status_follows_the_privacy_level_and_keeps_the_full_text_for_hover(PrivacyLevel level, string? app, string? detail)
    {
        var input = PanelSamples.Default();
        var me = PanelStateBuilder.Build(input with
        {
            Committed = new CommittedPresence(input.Local!, PanelSamples.Now.AddMinutes(-1)),
            PendingDeadline = null,
            PrivacyOf = _ => new PrivacyProfile { Levels = { [ActivityCategory.Work] = level } },
        }).Me;

        Assert.Equal(new PresenceView("工作中", app, detail, "work"), me.View);
        Assert.Equal("类别：工作\n应用：Cursor\n标题：plan.md - idea1 - Cursor", me.Full);
    }

    [Fact]
    public void Hover_text_skips_a_title_that_only_repeats_the_app()
    {
        var local = new LocalPresence(PresenceState.Communicating, ActivityCategory.Communication, "QQ", "QQ");

        var me = PanelStateBuilder.Build(PanelSamples.Default() with { Local = local, Committed = new CommittedPresence(local, PanelSamples.Now), PendingDeadline = null }).Me;

        Assert.Equal("类别：聊天\n应用：QQ", me.Full);
    }

    [Fact]
    public void Rooms_carry_ownership_and_privacy_lists_selectable_categories_only()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default());

        Assert.Equal([true, false], state.Rooms.Select(r => r.IsOwner));
        Assert.Equal(PanelSamples.MyRoom, state.SelectedRoomId);
        Assert.NotNull(state.Privacy);
        Assert.DoesNotContain(state.Privacy!.Rows, r => r.Category is ActivityCategory.Meeting or ActivityCategory.None);
        Assert.Equal(PrivacyLevel.StateOnly, state.Privacy.Rows.Single(r => r.Category == ActivityCategory.Communication).Level);
        Assert.Equal(3, state.Privacy.Levels.Count);
        Assert.DoesNotContain(state.Correction.Options, o => o.Value == ActivityCategory.Meeting);
        Assert.Equal(ActivityCategory.Work, state.Correction.Current);
    }

    [Fact]
    public void Selected_room_counts_online_members_with_me_and_skips_blocked()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default());
        Assert.Equal([2, null], state.Rooms.Select(r => r.OnlineCount));

        var blocked = PanelStateBuilder.Build(PanelSamples.Default() with { SelectedRoom = PanelSamples.OwnedRoom with { Blocked = [PanelSamples.Bob] } });
        Assert.Equal(1, blocked.Rooms[0].OnlineCount);

        var offline = PanelStateBuilder.Build(PanelSamples.Default() with { Connection = ConnectionStatus.Reconnecting });
        Assert.All(offline.Rooms, r => Assert.Null(r.OnlineCount));
    }

    [Fact]
    public void Without_room_shows_hint_and_no_privacy()
    {
        var state = PanelStateBuilder.Build(PanelSamples.NoRoom());

        Assert.Empty(state.Members);
        Assert.Null(state.SelectedRoomId);
        Assert.Null(state.Privacy);
        Assert.Equal("当前无房间。请创建或选择一个房间，也可以用邀请码加入。", state.EmptyHint);
        Assert.Null(state.Me.Visible);
        Assert.Equal("理工生陷入云吸猫 (64)", state.Me.View.Detail);
        Assert.Equal("类别：聊天\n应用：QQ\n标题：理工生陷入云吸猫 (64)", state.Me.Full);
        Assert.Equal("「QQ」按你的分类识别。", state.Me.Source);
        Assert.Null(state.Me.Pending);
        Assert.True(state.Correction.Personal);
    }

    [Fact]
    public void Outside_every_room_keeps_the_list_and_shows_my_unfiltered_status()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default() with { SelectedRoom = null });

        Assert.NotEmpty(state.Rooms);
        Assert.Null(state.SelectedRoomId);
        Assert.Empty(state.Members);
        Assert.Null(state.Privacy);
        Assert.Equal("当前无房间。请创建或选择一个房间，也可以用邀请码加入。", state.EmptyHint);
    }

    [Fact]
    public void Lists_my_rules_and_todays_unrecognized_apps()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default());

        Assert.False(state.Correction.Personal);
        Assert.Equal(
            [("QQ", "标题包含", "工作"), ("哔哩哔哩", "网站", "视频"), ("微信", "应用", "工作")],
            state.MyRules.Select(r => (r.Name, r.KindName, r.CategoryName)).ToList());
        Assert.Equal("项目组", state.MyRules[0].Shown);
        Assert.Equal("plan.md - idea1 - Cursor", state.Correction.Title);
        Assert.Equal([("XMind", "今天 42 分钟"), ("Snipaste", "今天 7 分钟")], state.Unclassified.Select(u => (u.Name, u.Today)).ToList());
    }

    [Fact]
    public void Alone_in_room_suggests_an_invite()
    {
        var input = PanelSamples.Default() with { SelectedRoom = PanelSamples.OwnedRoom with { Members = [PanelSamples.OwnedRoom.Members[0]] } };

        Assert.StartsWith("房间里还没有其他成员", PanelStateBuilder.Build(input).EmptyHint);
    }

    [Fact]
    public void Guest_while_reconnecting_and_paused()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Guest());

        Assert.False(state.Connection.Connected);
        Assert.Equal("连接中断，正在重连…", state.Connection.Text);
        Assert.Equal(PanelSamples.TeamRoom, state.SelectedRoomId);
        var dave = Assert.Single(state.Members);
        Assert.True(dave.IsOwner);
        Assert.False(dave.Online);
        Assert.Equal("2 小时前在线", dave.Meta);
        Assert.Equal("暂停分享", state.Me.View.Headline);
        Assert.True(state.Me.Paused);
        Assert.Null(state.Me.Full);
        Assert.Null(state.Correction.Target);
    }

    [Fact]
    public void Before_first_recognition_shows_placeholder()
    {
        var state = PanelStateBuilder.Build(PanelSamples.Default() with { Local = null });

        Assert.Equal("正在识别…", state.Me.View.Headline);
        Assert.Null(state.Me.Source);
    }

    [Fact]
    public void Settings_show_the_update_activity_while_a_check_is_running()
    {
        var input = PanelSamples.Default();
        input = input with { Settings = input.Settings with { UpdateActivity = "正在下载新版本 0.2.0（40%）" } };

        Assert.Equal("正在下载新版本 0.2.0（40%）", PanelStateBuilder.Build(input).Settings.UpdateActivity);
    }

    [Fact]
    public void Server_sync_shows_only_for_listed_accounts_and_the_folder_always()
    {
        var listed = PanelStateBuilder.Build(PanelSamples.Default() with { SyncMode = StatsSyncMode.On }).Usage!;
        Assert.Equal(new UsageSyncView(true, false), listed.Sync);

        var unlisted = PanelStateBuilder.Build(PanelSamples.Default() with { SyncAllowed = false }).Usage!;
        Assert.Null(unlisted.Sync);
        Assert.NotNull(unlisted.Folder);
    }

    [Fact]
    public void Browser_shows_the_page_without_a_guess_label()
    {
        var local = new LocalPresence(PresenceState.Browsing, ActivityCategory.Browsing, "bilibili.com", "猫猫合集");
        var input = PanelSamples.Default() with
        {
            Local = local,
            Classification = new ClassificationResult(ActivityCategory.Browsing, "bilibili.com", RuleLayer.Browser),
            Committed = new CommittedPresence(local, PanelSamples.Now.AddMinutes(-1)),
        };

        var me = PanelStateBuilder.Build(input).Me;

        Assert.Equal(new PresenceView("正在浏览网页", "bilibili.com", null, "browse"), me.View);
        Assert.Equal("类别：浏览网页\n网站：bilibili.com\n标题：猫猫合集", me.Full);
        Assert.Null(me.Source);
        Assert.Equal("正在浏览网页 · bilibili.com", me.Visible);
    }

    [Fact]
    public void Serializes_with_camel_case_and_enum_names()
    {
        var json = JsonSerializer.Serialize(PanelStateBuilder.Build(PanelSamples.Default()), DeskPalJson.Options);
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("00000000-0000-0000-0000-0000000000a1", root.GetProperty("selectedRoomId").GetString());
        Assert.Equal("在看视频", root.GetProperty("members")[0].GetProperty("view").GetProperty("headline").GetString());
        Assert.Equal("StateOnly", root.GetProperty("privacy").GetProperty("rows")[0].GetProperty("level").GetString());
        Assert.Equal("Work", root.GetProperty("correction").GetProperty("current").GetString());
    }
}
