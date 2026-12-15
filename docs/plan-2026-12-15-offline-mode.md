# 离线使用（本机模式）

口径已定（2026-12-15，用户在 HL-20 回复「都按推荐」），可以开始。Multica：HL-23（HL-20 第 3 阶段，排在 HL-21 服务器地址、HL-22 注册邀请码之后）。界面布局、文案、概念和操作方式以体验设计师的设计稿 `docs/design/hl-23-offline-mode/` 为准（界面上叫「未登录」，入口按钮「不登录使用」），本文的名称只是工作叫法。

## 现状

- 已登录用户断网时已经能继续用：启动时连不上 Server 会保留保存的登录（`ClientStartup.RestoreSessionAsync`），采集、分类、统计都在本机。
- 缺口：
  - 没有账号，或第一次打开时连不上服务器，就停在登录页，什么都用不了。
  - 全新安装时内置规则库只来自 Server（`BuiltinRuleCache` 没有打包的副本），断网第一次启动时分类基本全靠推测。
  - 开启「同步到账号」后，断网时修改个人分类和不记录标题会失败（`docs/known-issues.md`）。

## 做什么

1. 登录页可以选择不登录、只在本机使用（工作叫法「本机模式」）。之后重启直接进入本机模式。
2. 本机模式能用：采集、分类、我的状态、使用统计（包括导入导出和同步文件夹）、规则页、个人数据的同步文件夹和导入导出、插件、外观等本机设置、检查更新。
3. 本机模式不能用：房间和房间成员、公开使用统计、同步到服务器、同步到账号、分享使用数据、改名改密码注销、注册邀请码页。入口是隐藏还是提示「登录后可用」由设计稿定。
4. 客户端打包一份内置规则库，断网第一次启动也能按规则识别常见应用。
5. 用过本机模式的电脑第一次登录账号时，询问一次是否把本机模式的记录（使用统计、个人分类、不记录标题）并入这个账号。
6. 已登录、开启「同步到账号」时，断网修改个人分类和不记录标题先存本机，立即生效，联网后补传。

## 口径

- 本机模式不连 SignalR，不调用任何 Server 接口（检查更新走 GitHub，照旧）。
- 本机模式用固定的本机身份存放数据（使用统计、个人数据），不和任何账号的数据混在一起。退出登录后可以再选本机模式，看到的是本机模式自己的数据。
- 本机模式下从登录页登录账号，等同于离开本机模式；之后退出登录回到登录页。
- 并入询问：每台电脑、每个账号最多问一次（本机模式没有记录时不问）。
  - 选并入：使用统计按现有导入合并的方式（`deviceId + 开始时间` 去重，不翻倍）并入账号的统计库；个人分类和不记录标题按 `PersonalMerge` 合并（同一条取修改时间较新的）。本机模式的数据并入后保留不删。
  - 选不并入：账号数据不变，本机模式数据原样保留。
  - 并入只发生在本机。之后上不上传，照该账号「同步到账号」「同步到服务器」的开关。
- 打包的内置规则库和 Server 下发的比较版本号，用较新的一份。
- 断网补传：开启「同步到账号」时，修改先写本机并标记待上传，重连后上传；Server 上同一条（种类，内容）按修改时间较新者保留，沿用 `PersonalMerge`。补传完成前关闭「同步到账号」时，待上传的改动保留在本机，不再上传。

## 按设计稿补充的细节（2026-12-15，规划师核对设计稿后补，口径不变）

- 从设置页或房间页的「登录」打开登录窗口时，本机模式标记保留到登录成功为止；中途关闭登录窗口照现在退出程序，下次启动仍进入本机模式。
- 本机模式下「暂停分享」和「切换等待」不显示：我的状态按未暂停显示和记录，不经过切换等待的防抖、不显示倒计时（`SwitchDelay` 本来就只管同步给房间，不影响统计）；保存的这两项设置不改，登录后照旧生效。
- 本机模式不弹「帮助改进默认分类」询问。
- 并入询问的条件：本机身份下使用统计、个人分类、不记录标题至少一类不为空，且此账号在此电脑上没记过「已询问」。选「不并入」（含 Esc）记「已询问」；选「并入」在并入成功后才记，失败不记，下次登录此账号再问。对话框正文和数量（使用统计按有记录的天数，另两类按条数）由 C# 算好放进 `PanelState`。
- 登录后的对话框顺序：并入询问 →「帮助改进默认分类」→ 更新内容，一次一个。
- 待上传数按（种类，内容）计，同一条改多次算一条，删除（墓碑）也算；放进 `PanelState` 给「同步到账号」一行显示，上传完成后归零。

## 验收标准

- AC-1：全新安装、断网，在登录页选择本机模式，进入面板；常见应用按内置规则识别，统计页记录时长。验证：单元测试（打包规则库加载、版本比较）+ 端到端。
- AC-2：本机模式下客户端不发起任何到 Server 的请求。验证：单元测试（本机模式下 `HubService` 不启动、`ApiClient` 不被调用）+ 端到端看日志。
- AC-3：本机模式重启后直接进入面板，不显示登录页。验证：端到端。
- AC-4：本机模式下联网功能的入口与设计稿一致，中英文、400px 宽度不溢出。验证：需人工看（`npm run dev` 模拟本机模式）。
- AC-5：用过本机模式后第一次登录账号时出现询问，同一账号第二次登录不再问；选并入，统计和个人分类出现在账号下且不翻倍；选不并入，账号数据不变，退出登录回本机模式时原数据还在。验证：单元测试（合并逻辑、只问一次、并入失败不记已询问）+ 端到端。
- AC-6：开启「同步到账号」、断网时修改个人分类和不记录标题成功并立即生效；联网后 Server 上能看到修改；两台电脑改同一条时保留较新的。验证：单元测试 + Server 集成测试。
- AC-7：`dotnet test tests/DeskPal.Tests` 全过，三个客户端按 `AGENTS.md` 编译通过。

## 改哪里

- `src/DeskPal.Client.App/Services/ClientStartup.cs`、`AppSettings.cs`：本机模式的启动分支和标记、并入询问记录
- 三个客户端的启动入口：`src/DeskPal.Client`、`src/DeskPal.Client.Mac`、`src/DeskPal.Client.Linux`（登录页 → 面板的切换）
- `src/DeskPal.Client.App/Services/HubService.cs`、`PresenceCoordinator.cs`、`RoomState.cs`、`UsageReporter.cs`、`StatsSyncService.cs`、`PersonalDataService.cs`、`PreferencesSync.cs`：本机模式下不连 Server
- `src/DeskPal.Client.App/Services/BuiltinRuleCache.cs` 和客户端项目文件：打包 `src/DeskPal.Server/Features/Rules/builtin-rules.json`
- `src/DeskPal.Client.App/Services/PersonalRules.cs`、`src/DeskPal.Client.Core/Personal/*`：断网先存本机、补传
- `src/DeskPal.Client.Core/Usage/SqliteUsageStore.cs`、`UsageExport.cs`：并入账号复用导入合并
- `src/DeskPal.Client.Core/Ui/PanelState*.cs`、`PanelStateBuilder.cs`，`src/DeskPal.Client/web/src/` 登录页、各页面、`mock/`
- 新命令（工作叫法 `auth.useLocal`、`auth.signIn`、`localData.merge` / `localData.skipMerge`）：`src/DeskPal.Client.App/Ui/PanelBridge.cs`，登录窗口 `src/DeskPal.Client/Ui/LoginWindow.cs`、`src/DeskPal.Client.Mac/Ui/LoginController.cs`、`src/DeskPal.Client.Linux/Ui/LoginController.cs`
- 对话框顺序：`src/DeskPal.Client/web/src/App.tsx`（现在「更新内容」和「帮助改进默认分类」各自弹出）
- `src/DeskPal.Client.Core/Localization/Strings*.resx`
- 文档：`docs/architecture.md`、`docs/known-issues.md`（删掉断网改规则失败一条）、`CHANGELOG.md`

## 不改什么

- 不做断网登录账号（没有保存的登录时，断网只能用本机模式）。
- 不改单点登录、统计同步的加密方式、房间和 Presence 协议。

## 验证档位

大改（启动流程、同步）。要端到端，会动到用户自己的环境：跑真实客户端前先请用户退出自己的客户端（见 `deskpal-e2e-check`）。

## 建议分派

体验设计师出稿 → 开发。改动面大，按「启动和本机模式 / 内置规则打包 / 并入账号 / 断网补传」分段提交推送。
