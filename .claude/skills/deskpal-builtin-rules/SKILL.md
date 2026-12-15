---
name: deskpal-builtin-rules
description: 维护 DeskPal 内置分类规则库 builtin-rules.json：新增或修改应用、网站、标题关键词的分类，提高版本号，用脚本校验，确认客户端拿到新规则。用户说某个应用或网站分类不对、要补常用软件、要调整“摸鱼”判定时使用。
---

# 维护内置规则库

文件：`src/DeskPal.Server/Features/Rules/builtin-rules.json`。

## 改之前先想清楚是哪一层的问题

- 只是某个人的习惯（例如他的微信用来工作）：让他点「纠正分类」或在「待归类」里归类。写入他的个人分类，只影响他自己，所有房间和电脑通用，**不要改内置规则库**。
- 对大多数人成立：才改内置规则库。多人一致的个人分类和多人推测一致的游戏，会由每天的 `.github/workflows/rule-candidates.yml` 开 PR（分支 `rules/candidates`），审核这个 PR 时同样按下面的步骤和口径检查。只有一两个人改过的分类、没有识别的应用写在 PR 说明和 issue「内置规则库：待人工确认」里，由你判断要不要手动加。
- 游戏没识别出来、但它装在某个启动器的固定目录下：在 `folders` 里加目录，比逐个加进程规则好。

## 步骤

1. 改 `rules` 数组，格式见 `src/DeskPal.Server/Features/Rules/AGENTS.md`。
2. `version` 加 1。
3. 运行格式校验：

   ```bash
   dotnet test tests/DeskPal.Tests --filter "FullyQualifiedName~BuiltinRulesTests"
   ```

   `Rule_file_follows_the_format` 检查类别名、规则种类、写法（`.exe`、`www.`、协议头、大写）、标准化之后的重复项、浏览器进程不该有 `Process` 规则、`names` 的键和 `folders` 的写法，失败信息逐条列出问题；`Chinese_names_have_an_english_name` 要求中文名称都有 `names.en`。每天候选 PR 新增中文名规则时从「中文名(英文名)」的括号里取 `names.en`，取不到的不写入、列在待人工确认里（`.github/scripts/rule-names.mjs`）；英文名的规则只有 `name`，审核时可改成常用中文名并补 `names.en`。
4. `dotnet test`。`ClassifierTests` 用的是 `TestData` 里手写的规则，不会读取真实文件；要锁定某条新规则的行为，就在里面加一条用例，规则写成和 JSON 里一样。`BuiltinRulesTests` 读取真实的 JSON，锁定办公聊天、个人聊天和 Discord 的分类，改了这几类要同步它的用例。
5. 启动 Server，日志里应该出现规则库更新到新版本。客户端编译时也会把这份文件打包进去（`DeskPal.Client.App` 的嵌入资源），新装的客户端不连 Server 也用它；客户端下次启动时会请求 `/api/rules/builtin?version=旧版本` 拿到新规则，并缓存到客户端设置目录（Windows `%APPDATA%\DeskPal`，macOS `~/Library/Application Support/DeskPal`，Linux `~/.config/DeskPal`）的 `builtin-rules.json`。

## 分类口径

- `Work`：IDE、Office、设计工具、开发和办公 SaaS，以及企业微信、钉钉、飞书、Slack、Teams、Outlook、会议软件。
- `Other`：工作和日常生活都常用、对大多数人说不准算哪类的应用，写规则只为显示友好名称：远程桌面（向日葵、ToDesk、远程桌面连接等）、虚拟机和安卓模拟器、文件资源管理器、Everything、记事本、PDF 阅读器、AI 助手（Claude、Codex、ChatGPT、OpenCode、WorkBuddy 归为 Work）、翻译、笔记软件、个人邮箱（QQ 邮箱、网易邮箱、Gmail、Foxmail、网易邮箱大师、Thunderbird）、剪映，以及 Steam 等游戏平台客户端。不要因为“也能用来工作”就归为 `Work`。
- `Meeting`：不再产生。枚举保留，收到时显示为“工作中”。规则库版本 2 起没有这个类别的规则。
- `Music`、`Shopping`、`Social`、`News`、`Reading`：不再产生。枚举保留。规则库版本 3 起没有这些类别。购物、社交网站、新闻、阅读并进“正在浏览网页”；音乐和阅读客户端显示为“正在使用 XX”。
- `Communication`：微信、QQ、TIM、Telegram、WhatsApp、Skype 等个人聊天，显示为“在聊天”。
- `Video` / `Game`：仍算放松，显示为“在看视频”“在玩游戏”。
- 前台是浏览器时，客户端不使用内置的域名和标题规则，统一显示“正在浏览网页”，后面是域名和页面标题。想把某一个网站改成工作或视频、游戏，用个人分类，不要为此改内置规则库。
- 拿不准的应用不要加。
