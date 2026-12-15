# 注册邀请码按服务器开关显示，独立管理页可筛选（HL-22）

口径以 issue HL-22 的 plan 为准：开关只由 Server 的 `Auth:RequireSignupInvite` 决定；管理页在 `isAdmin && signupInvitesEnabled` 时出现，配置变更在下次启动或登录时生效；注册页按 `GET /api/server-info` 的 `requireSignupInvite` 决定是否显示输入框；列表接口 `status=unused|used`，按生成时间倒序，每种最多 100 条，已作废的不显示；生成、复制、作废的规则不变。本稿定菜单名称、位置、图标，筛选控件和默认筛选，叫法，注册页输入框的显示时机，以及全部文案。

mockup：`mockup.html`（直接引用 `src/DeskPal.Client/web/src/styles.css`；不带参数打开是全部状态并排，`?state=<状态>&lang=en&theme=dark` 看单个状态）。文件里 `<style>` 开头「新增样式」一段照抄进 `styles.css`。

## 场景

- 管理员（通常是自建服务器的人）把 DeskPal 推荐给新人：生成一个注册邀请码，复制发给对方。最常做的就是这一件。
- 管理员想知道发出去的码谁用了、哪些还空着：在已使用和未使用之间切换查看。
- 新人注册：服务器要求时才看到「注册邀请码」输入框；服务器不要求时，注册页和以前一样只有用户名、密码、显示名称。
- 服务器没开注册邀请码时，管理员和普通用户都看不到任何相关的东西。

## 叫法

- 概念名沿用「注册邀请码」（Signup invite code），不另取名：登录页、报错、Server 错误码文案从 2026-11-13 起已经这么叫，用户和新人都见过；「注册」二字正好说明它和房间「邀请码」的区别（一个用来注册账号，一个用来加入房间）。
- 左侧导航宽 52px、字号 11px，放不下五个字，导航上写「邀请码」（Invites），悬停提示写全称「注册邀请码」。理由：用户提需求时就叫它「邀请码」；这一项只有管理员看得到，单击后页面标题、说明都是「注册邀请码」，不会和房间里的邀请码混淆。
- 页面、按钮、对话框、提示里一律写「注册邀请码」，不单写「邀请码」，也不写「注册码」（中文软件里「注册码」通常指激活软件的序列号）。

## 流程

最常走的路径（生成并发给新人）：

1. 单击左侧导航「邀请码」→ 打开「注册邀请码」页，默认显示「未使用」列表。
2. 单击右上角「生成」→ 弹出对话框，大字显示新码，正文说明已复制；码已经在剪贴板里。
3. 单击「知道了」→ 新码出现在「未使用」列表第一行。
4. 到聊天软件里粘贴发给对方。

共 2 次单击（不算打开页面），和现在设置页里的一块相同。

其他路径：

- 查看谁用了：单击「已使用」→ 列表换成已使用的码，每行写「谁于何时注册」。
- 再复制一个还没发出的码：「未使用」列表里单击该行的复制图标 → toast「已复制」。
- 作废：「未使用」列表里单击该行「作废」→ 确认对话框 → 单击「作废」→ 这一行消失，toast「已作废」。

新人注册（服务器要求注册邀请码时）：

1. 登录页 → 单击「注册」→ 表单里多一个「注册邀请码」输入框（最后一个输入框，在「显示名称」下面）。
2. 填完 → 单击「注册」。

## 概念

- 用户只需要知道：**此服务器要求注册邀请码时，新账号要凭管理员给的注册邀请码才能注册；一个码只能注册一个账号。**
- 管理员看到的每个码只有两种状态：未使用、已使用。已作废的码直接从列表消失，不是第三种状态。
- 开关在服务器上，界面上没有任何开关；客户端只是「看得见 / 看不见」。

## 操作表

### 左侧导航

| 对象 | 操作 | 结果 | 会一起变的 |
|---|---|---|---|
| 「邀请码」 | 出现条件 | `isAdmin && signupInvitesEnabled` 时出现，位置在「规则」和「设置」之间；否则不出现，其余五项位置照旧 | 无 |
| 「邀请码」 | 单击 | 打开注册邀请码页，筛选为「未使用」，请求一次列表 | 无 |
| 「邀请码」 | 悬停 | 提示「注册邀请码」 | 无 |
| 当前在邀请码页时，状态变为不显示这一项 | — | 回到「首页」（正常只会在重新登录后发生；面板重建时本来就在首页） | 无 |

### 注册邀请码页

| 对象 | 操作 | 结果 | 会一起变的 |
|---|---|---|---|
| 页面 | 打开 | 筛选固定为「未使用」（不记住上次的选择），请求「未使用」列表；回来之前列表区空着，不显示「正在加载」 | 无 |
| 「未使用 / 已使用」 | 单击另一项 | 分段立即切换；按新筛选请求列表，回来之前旧列表留在原处变淡（`.busy`，不可操作）；回来后换成新列表 | 无 |
| 「未使用 / 已使用」 | 连续快速切换 | 只显示最后一次选择的结果，先发的请求晚回来时丢弃 | 无 |
| 「生成」 | 单击 | 生成一个码并复制到剪贴板 → 对话框显示该码（大字、可选中）和说明 → 关闭后列表为「未使用」，新码在第一行。在「已使用」下单击时，筛选同时切到「未使用」 | 剪贴板、筛选 |
| 复制图标（只在未使用的行） | 单击 | 复制这一行的码，toast「已复制」 | 剪贴板 |
| 「作废」（只在未使用的行） | 单击 | 确认对话框（危险按钮「作废」）；确认后这一行消失，toast「已作废」；取消则无变化 | 无 |
| 码（文字） | 拖动选中 | 可选中复制（`.selectable`） | 无 |
| 已使用的行 | — | 没有任何按钮；码用 `--muted` 色 | — |

边界情况：

- **列表为空**：未使用 →「尚无未使用的注册邀请码。单击「生成」创建。」；已使用 →「尚无已使用的注册邀请码。」。都是 `.infobar`（信息），筛选仍可切换。
- **满 100 条**：返回条数等于 100 时，列表下面加一行 `.hint-text`「仅显示最近生成的 100 个注册邀请码。」；不足 100 条不显示。
- **作废时码刚好被人用掉**（Server 返回 409 `auth.signupCodeUsed`）：toast 报错「此注册邀请码已被使用，无法作废」，然后重新请求当前筛选的列表（这一行会从「未使用」消失）。
- **服务器已关闭注册邀请码**（客户端还以为开着；任一管理接口返回 404）：整页只剩标题和一条 `.infobar`（信息）「此服务器已不再要求注册邀请码。重新启动 DeskPal 后不再显示此页。」，「生成」、筛选、列表都不显示；不弹 toast。导航里这一项本次运行内保留，下次启动或登录时按新状态消失（plan 口径）。
- **已不是管理员**（返回 403 `auth.notAdmin`）：同上，只是提示条为 `.infobar.error`，文字是现有的 `ApiError_auth_notAdmin`。
- **其他失败**（断网、超时、5xx）：列表位置显示 `.infobar.error`，文字是命令返回的错误（现有逻辑生成），「生成」和筛选仍可用；再次单击筛选的任一项或重新打开此页会重试。生成、作废、复制失败时照现有 `run` 弹 toast，不改列表。
- **长文字**：已使用行的「谁于何时注册」单行省略，悬停 `title` 显示全文。码固定 8 位，不会溢出。
- 无撤销：作废不可恢复，所以保留确认对话框（现有行为）。

### 注册页（`?page=login`，「注册」）

| 对象 | 操作 | 结果 | 会一起变的 |
|---|---|---|---|
| 「注册邀请码」输入框 | 显示条件 | 只在最近一次获取到的 `requireSignupInvite` 为 `true` 时显示；`false`、尚未获取、获取失败都不显示 | 无 |
| 登录页 | 打开（有已保存地址） | 后台获取一次服务器信息，界面上不显示任何加载状态；结果回来后按上一行决定显示与否 | 无 |
| 服务器地址框 | 修改后失去焦点 | 拼出的地址和上一次获取的不同且非空时，后台重新获取一次；结果回来后按新结果显示或隐藏 | 无 |
| 服务器地址框 | 输入中 | 不获取，输入框显示状态不变（避免边打字边闪动） | 无 |
| 「注册」 | 单击 | 提交前本来就会探测地址（HL-21），探测结果同时更新显示状态。服务器要求注册邀请码、而输入框原先没显示（或显示了但只有空格）时：**不提交注册**，显示输入框并聚焦，按钮上方红色提示条「此服务器要求填写注册邀请码。请向管理员索取。」 | 输入框显示 |
| 「登录 / 注册」切换 | 单击 | 输入框的显示状态和已填内容不变 | 无 |
| 「注册邀请码」输入框 | 显示时 | 和用户名、密码一样 `required`（浏览器自带提示）；`maxlength=16`、`spellcheck=false`、`autocomplete=off`；占位文字「向管理员索取」 | — |

边界情况：

- 只有显示输入框时才提交填写的内容；不显示时提交空串（plan：服务器不要求时填了也忽略）。隐藏时已填的内容保留在页面里，再次显示时还在。
- 获取在提交途中返回 `false`（例如管理员刚关掉了开关）：照常注册，输入框隐藏。
- 注册邀请码无效或已被使用：红色提示条「注册邀请码无效或已被使用。请向管理员索取新的注册邀请码。」，保留输入。
- 输入框出现在表单最后（显示名称下面、提示条上面），只会把下面的提示条和按钮往下推，不移动已经填过的输入框。
- 「登录」表单永远没有这个输入框。

### 设置页

- 删除「注册邀请码」一块（`SettingsPage.tsx` 里的 `SignupInvites`），其他不变。管理员在设置页看不到任何注册邀请码相关内容。

## 界面

### 左侧导航

- 第五项，位于「规则」和「设置」之间：「设置」惯例在最后；普通用户和服务器没开的管理员看到的仍是原来五项。
- 图标：新增 `invite`。Windows 用 Segoe Fluent Icons 的 AddFriend（`\uE8FA`，人像加「+」）；macOS、Linux 的 SVG 为 `${person(6, 5)}M12.5 4.2v4.6M10.2 6.5h4.6`（和 `people` 同一个人像，右上角一个「+」，见 mockup）。含义是「让新人加入」，和「房间」的群组图标、「规则」的漏斗都能区分。
- 六项总高约 330px，最小窗口高 480px 时仍放得下，连接状态点照旧在底部。

### 注册邀请码页

自上而下（都在一个 `Section` 里）：

1. 标题行：左「注册邀请码」（`h2`），右「生成」按钮（`button.primary`，带 `add` 图标）。这是本页唯一的主操作，所以用主色。
2. 说明：`.hint-text` 一段，「在此服务器注册新账号时需要填写。每个注册邀请码只能注册一个账号，长期有效，使用前可以作废。」
3. 筛选：`.segmented.signup-filter`（宽 200px，靠左），两项「未使用」「已使用」，`role="tablist"`，默认「未使用」。不提供「全部」：用户只要求区分已用和未用，两项已经覆盖；少一个选项就少一次判断。不显示数量（需要额外请求，收益小）。
4. 列表：`ul.card.flush.list-card`，每行 `.card-row`：
   - 左：两行，码（`.invite-code.selectable`，等宽字）+ 说明（`.sub`，C# 生成的「12 月 15 日 18:02 生成」或「Bob（bob）于 12 月 12 日 09:15 注册」）。
   - 右（只在未使用的行）：复制图标按钮（`icon-button`，`title`「复制」）、「作废」（`button.subtle.danger`）。
   - **去掉原来行首的 `kind-tile` 链接图标**：列表里只有一种东西，图标不提供信息；去掉后英文 400px 宽度下「Created Dec 15, 18:02」不再被省略（mockup 实测）。
5. 列表下：满 100 条时的提示（见边界情况）。

列表外面包 `.signup-list`（切换筛选时加 `.busy` 变淡），样式见 mockup 新增样式。

### 对话框（沿用现有 `ask`）

- 生成后：标题「注册邀请码」，`highlight` 为码，正文见文案表，只有「知道了」。
- 作废：标题「作废注册邀请码」，正文「作废「{code}」？作废后无法再用于注册。」，按钮「作废」（`danger`）和「取消」。

## 文案表

页面自己的放 `web/src/i18n/zh-CN.ts`、`en.ts`；C# 返回的放 `Strings.resx`、`Strings.en.resx`。「新增 / 改 / 删 / 不变」相对 `main` 而言；键名是建议，文字照抄。

| 位置 | 键（建议） | 中文 | English | 备注 |
|---|---|---|---|---|
| 导航 | `tab.signupInvites` | 邀请码 | Invites | 新增 |
| 导航悬停提示 | `signup.title`（复用） | 注册邀请码 | Signup invite codes | `rail-item` 的 `title` 用全称；`aria-label` 同 |
| 页面标题 | `signup.title` | 注册邀请码 | Signup invite codes | 不变 |
| 生成按钮 | `signup.create` | 生成 | Create | 不变，样式改为 `primary` |
| 页面说明 | `signup.desc` | 在此服务器注册新账号时需要填写。每个注册邀请码只能注册一个账号，长期有效，使用前可以作废。 | Required to create an account on this server. Each code registers one account, does not expire, and can be revoked until it is used. | 新增 |
| 筛选 · 未使用 | `signup.unused` | 未使用 | Unused | 新增，默认选中 |
| 筛选 · 已使用 | `signup.used` | 已使用 | Used | 新增 |
| 空 · 未使用 | `signup.emptyUnused` | 尚无未使用的注册邀请码。单击「生成」创建。 | No unused signup invite codes. Click "Create" to add one. | 新增，替代 `signup.empty`（删） |
| 空 · 已使用 | `signup.emptyUsed` | 尚无已使用的注册邀请码。 | No signup invite codes have been used yet. | 新增 |
| 满 100 条 | `signup.limit` | 仅显示最近生成的 100 个注册邀请码。 | Showing the 100 most recently created codes. | 新增 |
| 服务器已关闭 | `SignupInvite_Disabled`（resx） | 此服务器已不再要求注册邀请码。重新启动 DeskPal 后不再显示此页。 | This server no longer requires signup invite codes. This page is hidden after DeskPal restarts. | 新增；管理接口返回 404 时，命令返回这句并让页面知道是「已关闭」（例如 `data: { disabled: true }`），页面按边界情况显示 |
| 行 · 未使用说明 | `SignupInvite_Created`（resx） | {0} 生成 | Created {0} | 不变 |
| 行 · 已使用说明 | `SignupInvite_UsedBy`（resx） | {0}（{1}）于 {2} 注册 | Used by {0} ({1}) on {2} | 不变 |
| 复制图标 `title` | `signup.copy` | 复制 | Copy | 不变 |
| 复制图标 `aria-label` | `signup.copyName` | 复制注册邀请码 {code} | Copy signup invite code {code} | 不变 |
| 复制后 toast | `signup.copied` | 已复制 | Copied | 不变 |
| 作废按钮 | `signup.revoke` | 作废 | Revoke | 不变 |
| 作废按钮 `aria-label` | `signup.revokeName` | 作废注册邀请码 {code} | Revoke signup invite code {code} | 不变 |
| 作废对话框标题 | `signup.revokeTitle` | 作废注册邀请码 | Revoke signup invite code | 不变 |
| 作废对话框正文 | `signup.revokeMessage` | 作废「{code}」？作废后无法再用于注册。 | Revoke "{code}"? It can no longer be used to sign up. | 改（原文「不能再用它注册」是口语） |
| 作废后 toast | `signup.revoked` | 已作废 | Revoked | 不变 |
| 生成对话框标题 | `signup.createdTitle` | 注册邀请码 | Signup invite code | 不变 |
| 生成对话框正文 | `SignupInvite_Copied`（resx） | 已复制到剪贴板。每个注册邀请码只能注册一个账号，长期有效，使用前可以作废。 | Copied to the clipboard. Each code registers one account, does not expire, and can be revoked until it is used. | 改（原文「没用之前可以在设置里作废」：位置已不在设置里，且是口语） |
| 生成对话框按钮 | `common.gotIt` | 知道了 | Got it | 不变 |
| 作废时已被使用（toast） | `ApiError_auth_signupCodeUsed`（resx） | 此注册邀请码已被使用，无法作废 | This signup invite code has already been used and can't be revoked | 改（原文「不能作废」） |
| 已不是管理员 | `ApiError_auth_notAdmin`（resx） | 只有管理员可以管理注册邀请码 | Only admins can manage signup invite codes | 不变 |
| 注册页 · 标签 | `login.signupCode` | 注册邀请码 | Signup invite code | 不变 |
| 注册页 · 占位文字 | `login.signupCodeHint` | 向管理员索取 | Ask an admin for one | 不变 |
| 注册页 · 要求填写 | `ApiError_auth_signupCodeRequired`（resx） | 此服务器要求填写注册邀请码。请向管理员索取。 | This server requires a signup invite code. Ask an admin for one. | 改：客户端提交前发现需要填写时、Server 返回 `auth.signupCodeRequired` 时都用这一句 |
| 注册页 · 无效 | `ApiError_auth_signupCodeInvalid`（resx） | 注册邀请码无效或已被使用。请向管理员索取新的注册邀请码。 | This signup invite code is invalid or has already been used. Ask an admin for a new one. | 改（补上处理办法和句号，和登录页其他报错一致） |

不新增 toast。设置页删除的那一块没有专属文案需要删（`signup.*` 都搬到新页继续用，`signup.empty` 除外）。

## 任务走查基线

| 任务 | 步骤 | 和现在比 |
|---|---|---|
| 生成并复制一个注册邀请码 | 导航「邀请码」→ 生成 → 知道了 | 不变（原来是 设置 → 滚到底部 → 生成 → 知道了，现在少滚动） |
| 再复制一个未使用的码 | 导航「邀请码」→ 行上复制图标 | 不变 |
| 查看谁用了哪个码 | 导航「邀请码」→ 已使用 | 多 1 次单击，换来列表只有已使用的 |
| 作废一个码 | 导航「邀请码」→ 作废 → 确认 | 不变 |
| 新人注册（服务器要求） | 注册 → 填四项 → 注册 | 不变 |
| 新人注册（服务器不要求） | 注册 → 填三项 → 注册 | 少一个用不上的输入框 |
| 第一次用、没有已保存地址、服务器要求 | 注册 → 填地址（失去焦点后输入框出现）→ 填其余四项 → 注册 | 不变；若直接按 Enter 提交，多一次「填写注册邀请码后再提交」 |

## 状态

| 状态 | 怎么呈现 | mockup |
|---|---|---|
| 未使用（默认） | 三个码，每行复制 + 作废 | `unused` |
| 已使用 | 码变灰，第二行「谁于何时注册」，无按钮；长名字单行省略 | `used` |
| 未使用为空 | 信息条 + 去生成 | `empty-unused` |
| 已使用为空 | 信息条 | `empty-used` |
| 切换筛选中 | 分段已切换，旧列表变淡 | `switching` |
| 满 100 条 | 列表下一行提示 | `limit` |
| 服务器已关闭 | 只剩标题和信息条 | `off` |
| 加载失败 | 列表位置红色提示条 | `error` |
| 普通用户 / 未开启 | 导航五项，设置页无此块 | `nav-hidden` |
| 注册 · 服务器不要求 | 无输入框 | `register-off` |
| 注册 · 服务器要求 | 输入框在最后 | `register-on` |
| 注册 · 提交时才发现要求 | 输入框出现并聚焦，红色提示条 | `register-required` |
| 最窄（400px）、英文 | 不溢出、不折行；说明文字可换行 | 每个状态都有 `&lang=en` |
| 深色 | 全用现有变量，无新增颜色 | `&theme=dark` |

## 交互细节

- 筛选是 `role="tablist"` 的 `.segmented`，和登录页、统计页一样；Tab 顺序：生成 → 未使用 → 已使用 → 各行（复制 → 作废）。
- 切换筛选后焦点留在分段上，不跳到列表。
- 生成对话框关闭后焦点回到「生成」（`ask` 的现有行为）。
- 注册页提交时才显示输入框的情况：用 ref 在 `useEffect` 里聚焦（`web/AGENTS.md`：动态插入的元素 `autoFocus` 不生效）。
- 列表不放进 `PanelState`，仍由 `signupInvites.list` 的返回值显示（现有做法），命令加参数 `status`（`unused` / `used`）。生成、作废的返回值给「未使用」列表。
