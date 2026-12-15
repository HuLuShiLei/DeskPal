# 离线时长和暂停分享显示为暂离（HL-19）

文中「最后在房间时间」「离开房间消息」都是工作叫法，界面上怎么叫、放在哪里由体验设计师的设计稿定。

## 做什么

- 房间成员离线时，其他成员能看到他离开这个房间多久了（多久没在这个房间里），Server 重启、发版之后仍然能看到。
- 暂停分享时，房间里的其他人看到的是「暂离」，和真的暂离（空闲）完全一样，看不出是暂停了分享。
- 本人自己仍然知道自己在暂停分享；本机使用统计照旧按「暂停期间」标记记录。
- 不分期，一次做完。

## 口径

### 离线时长从什么时候算

- 按房间算：从这名成员**最后一次离开这个房间**算起。离开包括：退出客户端或断线（最后一个连接断开）、切换到别的房间、选「无房间」。可以加入多个房间，所以同一个人在房间 A 在线时，在房间 B 显示的是离开 B 多久。
- 时间一律以 Server 的时间为准。离开房间改由 Server 生成离线状态（见「改哪里」），不再用客户端自己的时钟。
- Server 在数据库里给每个（房间，成员）记一个「最后在房间时间」：进入房间（这次连接第一次向它发状态）和离开房间时各写一次。进入时也写，是为了 Server 在成员在线时崩溃、来不及写离开时间的情况下，至少还有进入时间可用。
- 退出房间、被移出、解散房间时，这条记录随成员关系一起删除；再次加入从头算。

### 边界

| 情况 | 其他成员看到 |
|---|---|
| 在线（包括暂离、锁屏、暂停分享） | 和现在一样，状态加「已持续多久」，不显示离线时长 |
| 刚离线，不到 1 分钟 | 离线 +「刚刚」这一档；列表位置照旧保留 1 分钟（`MemberOrder.OfflineDelay`）再沉到底部 |
| 离线 1 分钟到 1 小时 | 按分钟 |
| 离线 1 小时到 1 天 | 按小时，向下取整（不显示「x 小时 y 分钟」） |
| 离线 1 天以上 | 按天，向下取整，不设上限 |
| 从来没有「最后在房间时间」：本功能上线前加入、上线后一直没进过这个房间；或加入后从没进入过 | 只显示「离线」，不显示时长。不拿加入时间顶替 |
| Server 重启或发版后，对方还没重新上线 | 用数据库里的「最后在房间时间」，和重启前看到的一致 |
| 对方在线时 Server 崩溃，之后对方没再上线 | 从对方最后一次进入这个房间的时间算（偏长，记入 known-issues） |
| 屏蔽：被屏蔽的人看屏蔽者 | 和现在一样显示离线，时长从屏蔽那一刻（或屏蔽前对方已离线的时刻，取较早的）算起，之后不再变化，不能借此看出屏蔽者还在活动 |
| 屏蔽：屏蔽者看被屏蔽的人 | 和现在一样显示「已屏蔽」，不显示离线时长 |
| 看的人自己的时钟比 Server 慢，算出来是负数 | 按「刚刚」这一档 |
| 自己断线、正在重连 | 不特殊处理，按已收到的时间继续计时 |

- 时长随时间自动更新，不用等新消息，至少每分钟刷新一次（和「已持续多久」相同的刷新方式）。
- 只有同房间成员能看到。插件房间流（`docs/provider-guide.md`）的离线成员本来就带 `since`，这次它会自动变成上面的离线时间，不另加字段，插件协议不变。

### 暂停分享对外显示为暂离

- 暂停分享时，发给房间的状态改为 `Away`：没有类别、应用名、详情、自定义文字，`Since` 是开始暂停的时刻。房间成员、置顶小卡片、插件房间流收到的都和空闲暂离一样，没有任何字段能区分。
- 判定、防抖、本机使用统计不变：`PresenceResolver` 仍判为 `Paused`，暂停和取消暂停仍立即提交，统计片段仍带「暂停期间」标记。只在「发给房间之前」那一步把 `Paused` 换成 `Away`。
- 取消暂停后立即恢复正常状态（现有行为）。
- 本人在「我的状态」里怎么体现「我在暂停分享，别人看到的是暂离」：交体验设计师。
- 公开使用统计里的暂停期间：不包含暂停期间时显示为暂离，和真的暂离合在一起（用户已确认，见「需要你定的」）。

## 验收标准

- AC-1：成员进入房间后断开最后一个连接，同房间其他成员收到 `Offline`，`Since` 等于 Server 断开时的时间；数据库里该成员这个房间的「最后在房间时间」等于这个时间。验证：`PresenceHubTests` 新用例
- AC-2：成员从房间 A 切到房间 B（发离开房间消息），A 的成员收到 `Offline`，`Since` 等于切换时刻；之后这名成员断开连接，A 的成员不再收到新的离线，A 里看到的时间不变；B 的成员收到 `Offline`，`Since` 等于断开时刻。验证：`PresenceHubTests` 新用例
- AC-3：成员选「无房间」后，他加入的每个房间都收到 `Offline`，`Since` 等于选择时刻，并写入「最后在房间时间」。验证：`PresenceHubTests` 新用例
- AC-4：Server 重启（内存里的 `PresenceStore` 清空，数据库保留）后，另一名成员连接，收到离线成员的 `Offline`，`Since` 等于数据库里的「最后在房间时间」。验证：`PresenceHubTests` 新用例（新的 `PresenceStore` 实例、同一个数据库）
- AC-5：「最后在房间时间」为空、内存里也没有状态的成员，连接时不补发任何东西；面板上这名成员显示「离线」、没有时长。验证：`PresenceHubTests` + `PanelStateBuilderTests` 新用例
- AC-6：B 屏蔽 A 后，A 重新连接收到 B 的 `Offline`，`Since` 不晚于屏蔽时间；之后 B 切换房间、断开、重连，A 看到的 `Since` 都不变。验证：`PresenceHubTests` 新用例
- AC-7：面板成员行的离线时长按「口径」的分档：离线 30 秒、59 分钟、5 小时 59 分、3 天、`Since` 晚于当前时间，分别落在「刚刚」、分钟、小时（5）、天（3）、「刚刚」；`Now` 往后推进时文字跟着变，不需要新消息。验证：`PanelStateBuilderTests` 新用例
- AC-8：暂停分享时发给房间的 `PresenceSnapshot` 是 `State = Away`、`Category = None`，`AppDisplayName`、`Detail`、`CustomText` 都为空，`Since` 为开始暂停的时刻；本机统计片段仍带暂停标记。验证：发布路径和 `UsageRecorder` 的单元测试
- AC-9：在线成员 A 暂停分享，成员 B 的面板、置顶小卡片显示和 A 空闲暂离时完全相同（文字、颜色）；A 取消暂停后 B 立即看到正常状态。验证：`PanelStateBuilderTests` 对比两种快照的输出相同；端到端（AC-13）再看一次
- AC-10：数据库迁移后，已有的房间成员记录全部保留，「最后在房间时间」为空。验证：迁移生成后跑 `dotnet test tests/DeskPal.Tests`；按 skill `deskpal-db-change` 检查迁移
- AC-11：离线时长和「我在暂停分享」在首页成员行、置顶小卡片、我的状态里的位置和中英文文案与设计稿一致，400px 最小宽度和英文下不溢出、不折行。验证：需人工看（`npm run dev` 的模拟数据截图，`?mock=default` 和 `&lang=en`）
- AC-12：公开使用统计、不包含暂停期间时，房间成员看到的暂停期间记录是暂离状态（不带类别、应用、标题），和同一时段真的暂离一起算进暂离时长，没有「暂停分享」字样；包含暂停期间时照旧按实际活动显示。验证：`UsageStates` 相关单元测试
- AC-13：端到端：两个成员同在一个房间，一人切换房间、选无房间、退出客户端、暂停分享，另一人依次看到离线时长从「刚刚」开始、暂停时显示暂离；重启 Server 后离线时长仍在。验证：按 skill `deskpal-e2e-check`；跑真实客户端前先请用户退出自己的 DeskPal
- AC-14：`dotnet test tests/DeskPal.Tests` 全部通过，三个客户端按 `AGENTS.md` 的命令都能编译。验证：命令

## 改哪里

- `src/DeskPal.Shared/Messaging/MessageTypes.cs`：新增客户端可发的「离开房间」消息类型（工作名 `presence.leave`，没有 Payload），加进 `ClientPublishable`。Server 只按 Type 路由，不需要解析 Payload，符合硬约束 3。
- `src/DeskPal.Server/Data/Entities.cs` + 新迁移：`RoomMember` 加可空的 `LastSeenAt`。按 skill `deskpal-db-change`。
- `src/DeskPal.Server/Features/Presence/PresenceStore.cs`：在内存里记每个用户「这次连接里进入了哪些房间」。
- `src/DeskPal.Server/Features/Presence/PresenceHub.cs`：
  - `Publish` 收到 `presence.update` 且该用户还没进入这个房间时，记为已进入，写 `LastSeenAt`。
  - 收到离开房间消息时：记为离开，写 `LastSeenAt`，由 Server 生成 `Offline(now)`，缓存并广播（跳过屏蔽的成员，和现在的离线广播一样）。
  - `OnDisconnectedAsync`：只对「已进入」的房间生成离线、写 `LastSeenAt`；已经离开的房间不再重发离线（现在会对所有房间重发，导致早已离开的房间时间被刷新成断开时刻）。
  - `OnConnectedAsync`：内存里没有状态、`LastSeenAt` 不为空的成员，补发 `Offline(LastSeenAt)`；屏蔽关系里对方是屏蔽者时，补发 `Offline(min(LastSeenAt, 屏蔽时间))`。
- `src/DeskPal.Server/Features/Rooms/`（`RoomService` 等）：读写 `LastSeenAt`，查询屏蔽时间（`RoomBlock.CreatedAt`）。
- `src/DeskPal.Client.App/Services/PresenceCoordinator.cs`：`PublishOfflineAsync` 改为发离开房间消息；发布前把 `Paused` 换成 `Away`（放在 `PrivacyFilter.Apply` 之后、`TryPublishAsync` 之前，或并入 `PrivacyFilter`，开发定）。
- `src/DeskPal.Client.Core/Ui/PanelStateBuilder.cs`、`PanelState.cs`：离线成员行带上离线时长；置顶小卡片同理。分档函数放 `PresenceFormatter` 旁边。
- `src/DeskPal.Client.Core/Localization/Strings.resx`、`Strings.en.resx`：按设计稿的文案，中英文都写。
- `src/DeskPal.Client/web/`：按设计稿显示；改了 `PanelState` 后更新 fixtures 和 `bridge.ts` 类型。
- `src/DeskPal.Client.Core/Usage/UsageSegment.cs`（`UsageStates.HidePaused`，`UsageService` 第 170 行调用）： 把暂停期间换成暂离状态，不再用 `Paused`。
- `docs/architecture.md`（消息表、数据模型、「个人数据」里新增的 Server 数据）、`docs/known-issues.md`（Server 崩溃时的偏差、旧客户端）、`docs/progress.md`「已定」。

## 不改什么

- 在线成员的「已持续多久」、`MemberOrder` 的排序规则和 1 分钟延迟。
- `PresenceResolver` 的优先级、防抖规则、本机使用统计的记录方式。
- 屏蔽的现有行为（被屏蔽的人看不出被屏蔽、屏蔽者看到「已屏蔽」）。
- `PresenceStore` 仍然只在内存里；成员的实时状态不写数据库，数据库里只多一个时间戳。
- 不做旧客户端兼容（`AGENTS.md`：Server 和客户端一起发布）。旧客户端切房间时仍发离线快照，Server 当普通状态转发，只在断开时写时间，记进 known-issues。
- 「包含暂停期间」这个开关本身。

## 替你定的

- 离线时长按房间算（离开这个房间多久），不按账号算（多久没打开 DeskPal）。理由：同一时间只能进入一个房间，在别的房间里活动的人，对这个房间来说就是不在。
- 分档：1 分钟内一档、分钟、小时、天，不显示「x 小时 y 分钟」，不设上限。
- 没有记录时只显示「离线」，不拿加入时间顶替，也不显示「从未进入」之类的字样（具体怎么表达交体验设计师）。
- 时间以 Server 为准；进入和离开房间时都写一次数据库。
- 暂停分享在网络上直接发 `Away`，和真暂离完全一样，连插件也区分不出来，而不是发 `Paused` 让接收方显示成暂离。理由：你要的是别人看到暂离，只改接收方显示的话，插件和旧客户端仍能看出是暂停。
- 新增「离开房间」消息类型，而不是让 Server 解析离线快照。理由：硬约束 3 要求 Server 不解析 Payload。
- 不加「隐藏我的离线时间」开关（见「建议」）。
- 界面、文案和操作方式：交体验设计师。涉及首页成员行的离线时长放在哪里、怎么写；置顶小卡片要不要显示；「我的状态」里怎么体现正在暂停分享、别人看到的是暂离。相关验收标准写的是「与设计稿一致」。

## 需要你定的

无。2026-12-15 用户确认都按推荐：

1. 「最后在房间时间」保存到 Server 数据库（`RoomMember.LastSeenAt`），只给同房间成员看，退出房间时删除，不加隐藏开关。
2. 公开使用统计里，不包含暂停期间时这段时间显示为「暂离」，和真的暂离合在一起，不带类别、应用和标题；「包含暂停期间」开关保留，含义不变。需要改 `UsageStates.HidePaused`（AC-12）。

## 验证档位

大改：动了 Hub、通信协议（新消息类型）和数据库迁移。需要端到端（skill `deskpal-e2e-check`）；跑真实客户端会动到用户自己的环境（客户端单实例、默认连生产 Server），要先请用户退出自己的 DeskPal。只起 Server 和模拟成员的部分不用问。

## 建议分派

开发（小队里没有高难开发）。Server、协议、迁移、客户端都要改，按「Server 和迁移 → 客户端发布路径 → 面板显示」分段提交。界面部分等体验设计师出稿后再做。

## 建议

- 以后如果有人不想让别人知道自己多久没来，可以在房间隐私设置里加一个「不显示我的离线时间」开关（类似聊天软件的「最后上线时间」）。好处是照顾不想被看到的人；代价是多一个设置项，关闭的人和「从没进过」的人看起来一样。这次不做，等有人提再加。
