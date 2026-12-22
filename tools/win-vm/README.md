# 在 Linux 开发机上跑真实的 Windows 客户端

用 [dockur/windows](https://github.com/dockur/windows)（容器里用 QEMU/KVM 跑完整的 Windows 11）起一台测试虚拟机，把 Linux 上交叉发布的 `DeskPal.exe` 送进去，在已登录的桌面会话里带 WebView2 调试端口启动，再把端口转到本机。之后用 skill `headless-browser` 的脚本加 `--connect` 操作真实客户端的面板，和操作模拟页是同一套写法。

模拟页（`npm run dev`）覆盖不到的三类内容靠它补：宿主行为（窗口、托盘、关闭方式、采集）、真实的 Server 数据链路、Windows 字体和图标下的排版。只改页面样式和文案时仍用模拟页，更快。

## 前提

- 本机有 Docker、`/dev/kvm`，当前用户在 `docker` 组；Node 22 以上；.NET SDK 在 `~/.dotnet`。
- 虚拟机固定占 4 GB 内存（4 核）。开机前可用内存不到 5500 MB 时脚本拒绝启动。
- 磁盘：装好后约 18 GB，第一次安装期间另有约 8 GB 的安装镜像（装完自动删除）。
- 虚拟机目录默认 `~/vm/deskpal-win/`（`DESKPAL_WINVM_DIR` 可改），不在仓库里。里面的 `.env` 是 Windows 账号和随机密码，`ssh/` 是只给这台虚拟机用的密钥。
- 端口都只绑 `127.0.0.1`（Docker 发布的端口会绕过 ufw）：8006 网页控制台，3390 远程桌面，2222 虚拟机的 SSH，9322 调试端口。

## 用法

```bash
tools/win-vm/win-vm.sh run      # 开机（如未开）→ 发布 → 送进虚拟机 → 启动客户端 → 等调试端口
tools/win-vm/win-vm.sh down     # 用完关机，磁盘保留
tools/win-vm/win-vm.sh          # 列出全部命令
```

第一次 `run`（或 `up`）会下载并无人值守安装 Windows，实测约 70 分钟：拉镜像 2 分钟，下载 Windows 54 分钟，无人值守安装 5.5 分钟，装机脚本 10.5 分钟（主要是在线装 OpenSSH Server）；之后开机约 13 秒。

### 连本机 Server、用测试账号登录

按 skill `deskpal-e2e-check` 第 1、2 步在本机起 Server、建测试账号。虚拟机里的 `localhost:5180` 经 SSH 反向转发到本机 Server（本机 Server 不在 5180 时设 `DESKPAL_WINVM_SERVER_PORT`），所以不用改 Server 的监听地址，也不用碰防火墙。客户端在虚拟机里是全新的，不涉及用户自己的 DeskPal 和生产 Server。

```bash
HB=<skill headless-browser 的 scripts/browser.mjs>
W=tools/win-vm/win-vm.sh

$W settings '{"serverUrl":"http://localhost:5180","language":"zh-CN"}'   # 可选：预置服务器地址和中文界面（系统是英文版）
$W start
DESKPAL_TEST_USER=e2e_alice12345 node $HB run tools/win-vm/examples/login.steps.mjs \
  --connect http://127.0.0.1:9322 --target page=login
$W wait-page 'index.html?theme'          # 登录窗口关闭、面板打开，是另一个页面
node $HB run 你的步骤.mjs --connect http://127.0.0.1:9322 --target 'index.html?theme'
```

页面网址：登录页 `index.html?page=login…`，面板 `index.html?theme=…`，置顶小卡片 `index.html?page=card…`。

### 原生部分

页面之外的东西在桌面会话里看：

```bash
$W windows                 # 客户端可见窗口的位置、大小、是否置顶、是否在任务栏（JSON），外加屏幕工作区
$W screen 全屏.png         # 截全屏：任务栏、托盘、置顶小卡片
$W gui 脚本.ps1 名字=值     # 在桌面会话里执行任意 PowerShell（例如 UI Automation）
```

例：面板点关闭并选「最小化到系统托盘」后，`windows` 的 `windows` 为空数组，全屏截图里任务栏没有 DeskPal。

### 回到干净状态

| 做法 | 命令 | 实测耗时 |
|---|---|---|
| 只清客户端数据（设置、登录信息、WebView2 数据） | `clean` | 约 2 秒 |
| 整盘回滚：丢掉基准盘之后的所有改动 | `down`、`reset`、`up` | 约 20 秒（关机 5、重建覆盖层 1、开机 13） |
| 把当前状态定为新的基准盘 | `down`、`snapshot` | 约 4 秒 |

一般用 `clean` 就够。动了注册表（开机自启）、装过安装包这类才需要整盘回滚。

## 实测耗时

2026-12-16，i9-13900HX，虚拟机 4 核 4 GB，磁盘在 NVMe 上：

| 环节 | 耗时 |
|---|---|
| 开机到可用（桌面已登录、SSH 可连） | 13 秒 |
| 发布（改了一处 C# 和一处页面文案） | 1.7 秒（全新检出后第一次 70 秒） |
| 送进虚拟机（5 个文件有变化） | 3.4 秒（第一次整包 463 个文件 4.8 秒） |
| 启动客户端到调试端口上出现页面 | 7–9 秒（整包重送后的第一次约 20 秒） |
| 一轮 `run`，虚拟机已开机 | 11–14 秒 |
| 一轮 `run`，从关机开始 | 约 29 秒 |
| 页面检查（3 次点击、2 张截图） | 0.9–2.5 秒 |
| `windows` / `screen` | 各约 4 秒 |
| 关机 | 5 秒 |

资源：QEMU 进程常驻 4.2 GB（分配多少占多少），空闲时 CPU 约 5%，虚拟机内部用约 2 GB。

对照：本机无头 Chrome 开模拟页，从起 Vite 到读 DOM 加截图合计不到 1 秒。

## 为什么这样做

- **在桌面会话里启动**：SSH 进去的进程在会话 0，开不出窗口也截不了图。虚拟机自动登录，脚本用一个「仅在用户登录时运行」的计划任务把命令放进桌面会话执行；任务外面套 `conhost --headless`，否则每次都会弹一下终端窗口，客户端会把它当成一次应用切换。
- **开着 UAC**：dockur 装出来的系统关了 UAC，所有程序都是管理员权限。WebView2 Runtime 150 起在管理员权限的进程里不再读 `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`（也不读 HKCU 策略），调试端口开不出来；而且真实用户也是普通权限运行。装机脚本把 UAC 开回来。只有 `HKLM\Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments` 在管理员权限下仍然有效（值名 `DeskPal.exe`），备用；GitHub 的 `windows-latest` runner 也是管理员权限，将来在 CI 里连调试端口要用这种。
- **Release 构建也能连**：`AreDevToolsEnabled = false` 只是关掉页面里的 F12 和右键「检查」，不影响调试端口。
- **用 SSH 传文件，不用共享目录**：Windows 的 SMB 客户端会把目录列表缓存约 10 秒，刚发布的文件 `robocopy` 看不到，跑的还是上一版。只传变化的文件：重写过的文件第一次加载时系统要重新检查，全部重写会让下一次启动慢十几秒，给目录加 Defender 排除没有改善。
- **硬件时钟按 UTC**：否则每次冷启动后系统时间偏一个时区，客户端显示的「已持续 12 分钟」会变成「已持续 8 小时」。

## 注意

- 系统是 Windows 11 Enterprise 评估版，90 天有效，只用于测试。到期后删掉 `~/vm/deskpal-win/storage/` 重装，不要用激活工具。
- 虚拟机的显示没有显卡加速：窗口圆角和阴影显示不出来，这两项仍要在真机上看。锁屏、媒体播放的采集，安装包和更新流程，溢出区里的托盘图标没有验证过。
- 客户端每次请求 `favicon.ico` 会得到「文件不存在」，`headless-browser` 会把它列为页面报错；不是真问题，用 `--fail-on-error` 时要知道这一条。
- 同一时间只跑一个测试；本机内存紧张时先关掉别的大程序。跑完 `down`，不要让它常驻。
- 改了 `oem/` 或 `compose.yaml` 后运行 `win-vm.sh init` 同步到虚拟机目录；`oem/` 只在安装时执行一次，已装好的系统要手动在里面补做。
- 装机脚本里开 UAC、硬件时钟按 UTC、完成标记后重启这三步，是在已装好的系统上手动补做验证的，没有从零重装跑过；下次重装时留意。
- 改脚本时：PowerShell 经 SSH 执行，原生命令的错误输出被 `2>&1` 重定向后会让整条命令以 1 退出（例如 `schtasks /create` 的时间警告），要显式 `exit $LASTEXITCODE`。手动连虚拟机的 SSH 要带 `-F /dev/null -o IdentityAgent=none -o IdentitiesOnly=yes`，否则本机的 SSH 代理会先拿自己的密钥去试，有的代理还会弹批准。
- Windows 自带的 OpenSSH 防火墙规则只对专用网络生效，虚拟机的网络是公用，装机脚本另加了一条对所有网络生效的规则。
