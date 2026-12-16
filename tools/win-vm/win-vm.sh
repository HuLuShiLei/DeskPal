#!/usr/bin/env bash
# 在 Linux 开发机上用 Windows 11 虚拟机（dockur/windows）跑真实的 Windows 客户端，
# 并把 WebView2 的调试端口转到本机，供 skill headless-browser 的脚本（--connect）操作。用法见同目录 README.md。
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO="$(cd "$HERE/../.." && pwd)"
VM_DIR="${DESKPAL_WINVM_DIR:-$HOME/vm/deskpal-win}"
SSH_PORT="${DESKPAL_WINVM_SSH_PORT:-2222}"
CDP_PORT="${DESKPAL_WINVM_CDP_PORT:-9322}"       # 虚拟机里和本机用同一个端口号
SERVER_PORT="${DESKPAL_WINVM_SERVER_PORT:-5180}" # 本机 Server 的端口；虚拟机里固定是 localhost:5180
MIN_FREE_MB="${DESKPAL_WINVM_MIN_FREE_MB:-5500}"
CONFIG="${DESKPAL_WINVM_CONFIG:-Release}"
WORK="$REPO/.local/tmp/win-vm"                    # 发布结果、上次送进虚拟机的镜像、临时文件
PUBLISH_DIR="$WORK/publish"
CONTAINER=deskpal-win
GUEST_DIR='C:\DeskPal'
CTL="$VM_DIR/ssh/ctl"

log() { printf '%s %s\n' "$(date +%H:%M:%S)" "$*" >&2; }
die() { log "失败：$*"; exit 1; }
now() { date +%s.%N; }
since() { awk -v a="$1" -v b="$(now)" 'BEGIN { printf "%.1f", b - a }'; }

compose() { docker compose --project-directory "$VM_DIR" -f "$VM_DIR/compose.yaml" "$@"; }
running() { [ "$(docker inspect -f '{{.State.Running}}' "$CONTAINER" 2>/dev/null)" = true ]; }
guest_user() { sed -n 's/^WIN_USERNAME=//p' "$VM_DIR/.env"; }

# 不读用户的 ssh 配置，也不碰 ssh-agent：只用虚拟机专用的那把钥匙。
ssh_opts() {
  printf '%s\n' -F /dev/null -i "$VM_DIR/ssh/id_ed25519" -o IdentitiesOnly=yes -o IdentityAgent=none \
    -o StrictHostKeyChecking=accept-new -o "UserKnownHostsFile=$VM_DIR/ssh/known_hosts" \
    -o LogLevel=ERROR -o ConnectTimeout=5 -o "ControlPath=$CTL"
}
vm_ssh() { mapfile -t o < <(ssh_opts); ssh "${o[@]}" -p "$SSH_PORT" "$(guest_user)@127.0.0.1" "$@"; }
vm_scp() { mapfile -t o < <(ssh_opts); scp -q "${o[@]}" -P "$SSH_PORT" "$@"; }
guest_path() { printf '%s@127.0.0.1:%s' "$(guest_user)" "$1"; }

# 一条常驻连接：后面的命令复用它（省掉每次握手），端口转发也挂在它上面。
#   -L 本机 CDP_PORT -> 虚拟机里 WebView2 的调试端口（它只监听虚拟机的 127.0.0.1）
#   -R 虚拟机 localhost:5180 -> 本机 Server，客户端照常填 http://localhost:5180
tunnel_up() {
  if vm_ssh -O check 2>/dev/null; then return 0; fi
  rm -f "$CTL"
  mapfile -t o < <(ssh_opts)
  ssh "${o[@]}" -p "$SSH_PORT" -M -fN -o ControlPersist=yes -o ExitOnForwardFailure=yes -o ServerAliveInterval=30 \
    -L "127.0.0.1:$CDP_PORT:127.0.0.1:$CDP_PORT" -R "127.0.0.1:5180:127.0.0.1:$SERVER_PORT" \
    "$(guest_user)@127.0.0.1"
}
tunnel_down() { vm_ssh -O exit 2>/dev/null || true; rm -f "$CTL"; }

cmd_init() {
  mkdir -p "$VM_DIR"/{storage,oem,ssh}
  chmod 700 "$VM_DIR/ssh"
  cp "$HERE/compose.yaml" "$VM_DIR/compose.yaml"
  cp "$HERE"/oem/* "$VM_DIR/oem/"
  if [ ! -f "$VM_DIR/.env" ]; then
    (umask 077; printf 'WIN_USERNAME=deskpal\nWIN_PASSWORD=%s\n' "$(openssl rand -base64 24 | tr -dc 'A-Za-z0-9' | head -c 20)" > "$VM_DIR/.env")
    log "已生成 $VM_DIR/.env（Windows 账号和随机密码，权限 600）"
  fi
  if [ ! -f "$VM_DIR/ssh/id_ed25519" ]; then
    ssh-keygen -q -t ed25519 -N '' -C deskpal-win-vm -f "$VM_DIR/ssh/id_ed25519"
  fi
  cp "$VM_DIR/ssh/id_ed25519.pub" "$VM_DIR/oem/authorized_keys"
  log "已准备好 $VM_DIR。第一次运行 up 会下载（约 8 GB）并安装 Windows"
}

# 等到能 SSH 进去、桌面会话已经登录。第一次启动要等下载和无人值守安装。
cmd_up() {
  [ -f "$VM_DIR/compose.yaml" ] || cmd_init
  # 常驻连接还在，说明这次开机已经检查过了。
  if running && vm_ssh -O check 2>/dev/null; then return 0; fi
  local t0; t0=$(now)
  if ! running; then
    local available; available=$(free -m | awk 'NR==2 { print $7 }')
    [ "$available" -ge "$MIN_FREE_MB" ] || die "可用内存 ${available} MB，不到 ${MIN_FREE_MB} MB，不启动虚拟机（它固定占 4 GB）"
    compose up -d >/dev/null 2>&1 || die "docker compose up 失败"
  fi
  # 可用的标准：装机脚本跑完并重启过（setup.done 比本次开机早）、桌面会话已登录（资源管理器在运行；
  # 计划任务只能在已登录的会话里执行）。装机脚本结束时会重启一次，所以只看 SSH 通不通不够。
  local ready="(Test-Path C:\\OEM\\setup.done) -and ((Get-CimInstance Win32_OperatingSystem).LastBootUpTime -gt (Get-Item C:\\OEM\\setup.done).LastWriteTime) -and (@(Get-Process explorer -ErrorAction SilentlyContinue).Count -ge 1)"
  local limit="${DESKPAL_WINVM_UP_TIMEOUT:-7200}" last="" message
  until [ "$(vm_ssh -o ControlPath=none "$ready" 2>/dev/null | tr -d '\r')" = True ]; do
    running || die "容器已退出，看 docker logs $CONTAINER"
    message=$(docker exec "$CONTAINER" sh -c 'cat /run/shm/msg.html 2>/dev/null' 2>/dev/null | sed 's/<[^>]*>//g' | head -c 100 || true)
    if [ -n "$message" ] && [ "$message" != "$last" ]; then log "$message"; last="$message"; fi
    [ "$(since "$t0" | cut -d. -f1)" -lt "$limit" ] || die "等了 ${limit} 秒虚拟机还不可用，打开 http://127.0.0.1:8006 看屏幕"
    sleep 1
  done
  tunnel_up
  guest_prepare
  log "虚拟机可用（$(since "$t0") 秒）。网页控制台 http://127.0.0.1:8006"
}

# 虚拟机里的脚本目录和「在桌面会话里执行」的计划任务。每次 up 都做，脚本改了就能跟上。
guest_prepare() {
  vm_ssh "New-Item -ItemType Directory -Force -Path '$GUEST_DIR\\vm','$GUEST_DIR\\app' | Out-Null"
  vm_scp "$HERE/guest/interactive.ps1" "$(guest_path 'C:/DeskPal/vm/interactive.ps1')"
  # conhost --headless：不弹出终端窗口。否则每次执行都会抢走前台窗口，客户端会把它当成一次应用切换。
  vm_ssh "schtasks /create /tn DeskPalVmJob /sc once /st 00:00 /it /f /tr 'conhost.exe --headless powershell.exe -NoProfile -ExecutionPolicy Bypass -File $GUEST_DIR\\vm\\interactive.ps1' 2>\$null | Out-Null
    schtasks /query /tn DeskPalVmJob | Out-Null; exit \$LASTEXITCODE" || die "建不了计划任务 DeskPalVmJob"
}

# 在已登录的桌面会话里执行一个 PowerShell 脚本并打印输出。脚本前面可以加「名字=值」作为变量。
gui_run() {
  local script="$1"; shift
  local job; job=$(mktemp -p "$WORK")
  local pair
  for pair in "$@"; do printf "\$%s = '%s'\n" "${pair%%=*}" "${pair#*=}" >> "$job"; done
  cat "$script" >> "$job"
  vm_scp "$job" "$(guest_path 'C:/DeskPal/vm/job.ps1')"
  rm -f "$job"
  vm_ssh "Remove-Item '$GUEST_DIR\\vm\\job.done','$GUEST_DIR\\vm\\job.log' -ErrorAction SilentlyContinue
    schtasks /run /tn DeskPalVmJob | Out-Null
    \$deadline = (Get-Date).AddSeconds(${GUI_TIMEOUT:-60})
    while (-not (Test-Path '$GUEST_DIR\\vm\\job.done')) {
      if ((Get-Date) -gt \$deadline) { Write-Output 'TIMEOUT: job did not finish'; exit 1 }
      Start-Sleep -Milliseconds 100
    }
    Get-Content '$GUEST_DIR\\vm\\job.log' -ErrorAction SilentlyContinue" | tr -d '\r'
}

cmd_publish() {
  local t0; t0=$(now)
  PATH="$HOME/.dotnet:$PATH" dotnet publish "$REPO/src/DeskPal.Client" -c "$CONFIG" -r win-x64 --self-contained true \
    -p:EnableWindowsTargeting=true -p:DebugType=none -o "$PUBLISH_DIR" "$@" > "$WORK/publish.log" 2>&1 \
    || { tail -30 "$WORK/publish.log" >&2; die "dotnet publish 失败"; }
  log "发布完成（$(since "$t0") 秒）：$PUBLISH_DIR"
}

# 经 SSH 用 tar 送进虚拟机的本地盘，只送变化的文件（本机留一份上次送过去的镜像用来比较）。
# - 不走 dockur 的共享目录：Windows 的 SMB 客户端会把目录列表缓存约 10 秒，刚发布的文件 robocopy 看不到。
# - 不每次整包重写：重写过的文件第一次加载时系统要重新检查，客户端启动从约 7 秒变成约 20 秒。
cmd_push() {
  [ -f "$PUBLISH_DIR/DeskPal.exe" ] || die "还没有发布结果，先运行 publish"
  local t0; t0=$(now)
  local mirror="$WORK/pushed" list; list=$(mktemp -p "$WORK")
  cmd_stop_client
  # 虚拟机里的那份和镜像对不上（第一次、回滚过磁盘）时整包重送。
  local theirs; theirs=$(vm_ssh "Get-Content '$GUEST_DIR\\app\\.push-id' -ErrorAction SilentlyContinue; exit 0" 2>/dev/null | tr -d '\r' || true)
  if [ -z "$theirs" ] || [ "$theirs" != "$(cat "$mirror.id" 2>/dev/null)" ]; then
    rm -rf "$mirror"
    vm_ssh "Remove-Item -Recurse -Force '$GUEST_DIR\\app' -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force '$GUEST_DIR\\app' | Out-Null"
  fi
  mkdir -p "$mirror"
  local id; id="$(date +%s)-$RANDOM"
  rsync -a --delete --out-format='%i|%n' "$PUBLISH_DIR/" "$mirror/" > "$list"
  local changed deleted
  changed=$(grep -c '^>f' "$list" || true)
  deleted=$(sed -n 's/^\*deleting *|//p' "$list" | sed "/\/\$/d; s/'/''/g; s/.*/'&'/" | paste -sd, -)
  printf '%s' "$id" > "$mirror/.push-id"
  { sed -n 's/^>f[^|]*|//p' "$list"; echo .push-id; } | tar -C "$mirror" -cf - -T - | vm_ssh "Set-Location '$GUEST_DIR\\app'
    foreach (\$f in @($deleted)) { Remove-Item -Force \$f -ErrorAction SilentlyContinue }
    tar.exe -xf - -C '$GUEST_DIR\\app'
    exit \$LASTEXITCODE" || { rm -rf "$mirror" "$mirror.id"; die "复制到虚拟机失败"; }
  rm -f "$mirror/.push-id" "$list"
  printf '%s' "$id" > "$mirror.id"
  log "已送进虚拟机 $GUEST_DIR\\app：${changed} 个文件有变化（$(since "$t0") 秒）"
}

cmd_stop_client() {
  vm_ssh "Get-Process DeskPal -ErrorAction SilentlyContinue | Stop-Process -Force; \$n = 0; while ((Get-Process DeskPal -ErrorAction SilentlyContinue) -and \$n -lt 50) { Start-Sleep -Milliseconds 100; \$n++ }" >/dev/null 2>&1 || true
}

cmd_start() {
  local t0; t0=$(now)
  tunnel_up
  cmd_stop_client
  gui_run "$HERE/guest/launch.ps1" "Port=$CDP_PORT" >&2
  # WebView2 在窗口第一次显示时才创建页面：等到调试端口上出现客户端的页面。
  local deadline=$((SECONDS + 60))
  until curl -fsS -m 2 "http://127.0.0.1:$CDP_PORT/json/list" 2>/dev/null | grep -q '"url": *"https://app\.deskpal'; do
    [ "$SECONDS" -lt "$deadline" ] || die "60 秒内客户端的调试端口没有出现页面"
    sleep 0.2
  done
  log "真实客户端的调试端口已就绪（$(since "$t0") 秒）：--connect http://127.0.0.1:$CDP_PORT"
}

cmd_run() {
  local t0; t0=$(now)
  cmd_up
  cmd_publish
  cmd_push
  cmd_start
  log "一轮合计 $(since "$t0") 秒"
}

# 写入客户端的 settings.json（先结束客户端）。例如预置服务器地址和界面语言，省得在登录页填。
cmd_settings() {
  local json="${1:?用法：settings '<JSON>'}" file
  cmd_stop_client
  file=$(mktemp -p "$WORK"); printf '%s' "$json" > "$file"
  vm_ssh "New-Item -ItemType Directory -Force \"\$env:APPDATA\\DeskPal\" | Out-Null"
  vm_scp "$file" "$(guest_path "C:/Users/$(guest_user)/AppData/Roaming/DeskPal/settings.json")"
  rm -f "$file"
}

# 等到调试端口上出现网址含某段文字的页面。登录后登录窗口关闭、面板打开，中间有一小段时间端口上没有页面。
cmd_wait_page() {
  local fragment="${1:?用法：wait-page <网址片段> [秒]}" deadline=$((SECONDS + ${2:-30}))
  until curl -fsS -m 2 "http://127.0.0.1:$CDP_PORT/json/list" 2>/dev/null | grep '"url"' | grep -qF -- "$fragment"; do
    [ "$SECONDS" -lt "$deadline" ] || die "等不到网址含「$fragment」的页面"
    sleep 0.2
  done
}

cmd_screen() {
  local out="${1:?用法：screen <输出.png>}"
  gui_run "$HERE/guest/screenshot.ps1" >&2
  vm_scp "$(guest_path 'C:/DeskPal/vm/screen.png')" "$out"
  echo "$out"
}

# 清掉客户端的登录信息、设置和 WebView2 数据，下一次启动等同全新安装。
cmd_clean() {
  cmd_stop_client
  vm_ssh "Remove-Item -Recurse -Force \"\$env:APPDATA\\DeskPal\",\"\$env:LOCALAPPDATA\\DeskPal\" -ErrorAction SilentlyContinue; exit 0"
  log "已清空虚拟机里的客户端数据"
}

cmd_down() {
  tunnel_down
  local t0; t0=$(now)
  compose stop >/dev/null 2>&1 || true
  log "虚拟机已关机（$(since "$t0") 秒），磁盘保留在 $VM_DIR/storage"
}

# 镜像里自带 qemu-img，不用在本机装。用当前用户的身份跑，生成的文件不归 root。
qemu_img() { docker run --rm --user "$(id -u):$(id -g)" --entrypoint qemu-img -v "$VM_DIR/storage:/storage" -w /storage dockurr/windows "$@"; }
storage_sh() { docker run --rm --user "$(id -u):$(id -g)" --entrypoint sh -v "$VM_DIR/storage:/storage" -w /storage dockurr/windows -c "$1"; }

# 把当前磁盘定为基准盘（只读），之后的写入都进覆盖层。虚拟机要先关机。
cmd_snapshot() {
  running && die "先运行 down 关机"
  storage_sh '[ -f data.qcow2 ]' || die "没有 $VM_DIR/storage/data.qcow2"
  if storage_sh '[ -f base.qcow2 ]'; then
    # 已有基准盘：把覆盖层并回去，再重新建一层。
    qemu_img commit -q data.qcow2
    storage_sh 'rm -f data.qcow2'
  else
    storage_sh 'mv data.qcow2 base.qcow2'
  fi
  qemu_img create -q -f qcow2 -F qcow2 -b base.qcow2 data.qcow2
  log "基准盘已更新：$VM_DIR/storage/base.qcow2"
}

# 丢掉基准盘之后的所有改动。虚拟机要先关机。
cmd_reset() {
  running && die "先运行 down 关机"
  storage_sh '[ -f base.qcow2 ]' || die "还没有基准盘，先运行 snapshot"
  local t0; t0=$(now)
  storage_sh 'rm -f data.qcow2'
  qemu_img create -q -f qcow2 -F qcow2 -b base.qcow2 data.qcow2
  log "已回到基准盘（$(since "$t0") 秒）"
}

cmd_status() {
  if running; then
    echo "虚拟机：运行中"
    vm_ssh -O check 2>/dev/null && echo "SSH 隧道：已建立（CDP $CDP_PORT，Server 5180 -> 本机 $SERVER_PORT）" || echo "SSH 隧道：未建立"
  else
    echo "虚拟机：未运行"
  fi
  [ -d "$VM_DIR/storage" ] && du -sh "$VM_DIR/storage" | awk '{ print "磁盘占用：" $1 }'
}

usage() {
  cat >&2 <<'TEXT'
用法：tools/win-vm/win-vm.sh <命令>
  run                 一条命令跑一轮：开机（如未开）→ 发布 → 送进虚拟机 → 带调试端口启动客户端
  up | down | status  开机并等到可用 / 关机（保留磁盘）/ 看状态
  publish | push      只发布 / 只把发布结果送进虚拟机
  start | stop        启动（先结束旧的）/ 结束虚拟机里的客户端
  pages               列出调试端口上的页面
  wait-page <片段> [秒]  等到出现网址含这段文字的页面
  settings '<JSON>'   写入客户端的 settings.json（会先结束客户端）
  clean               清空客户端的设置、登录信息和 WebView2 数据
  screen <文件.png>   在桌面会话里截全屏（托盘、原生窗口、置顶小卡片）
  windows             列出客户端可见窗口的位置、大小、是否置顶（JSON）
  gui <脚本.ps1> [名字=值…]  在桌面会话里执行 PowerShell 脚本
  ssh [命令]          进虚拟机（PowerShell）
  snapshot | reset    把当前磁盘定为基准盘 / 丢掉基准盘之后的改动（都要先 down）
说明见 tools/win-vm/README.md
TEXT
  exit 2
}

mkdir -p "$WORK"
command="${1:-}"; shift || true
case "$command" in
  init) cmd_init ;;
  up) cmd_up ;;
  down) cmd_down ;;
  status) cmd_status ;;
  publish) cmd_publish "$@" ;;
  push) cmd_push ;;
  start) cmd_start ;;
  stop) cmd_stop_client ;;
  run) cmd_run ;;
  ssh) vm_ssh "$@" ;;
  gui) gui_run "$@" ;;
  settings) cmd_settings "$@" ;;
  wait-page) cmd_wait_page "$@" ;;
  screen) cmd_screen "$@" ;;
  windows) gui_run "$HERE/guest/windows.ps1" ;;
  clean) cmd_clean ;;
  snapshot) cmd_snapshot ;;
  reset) cmd_reset ;;
  pages) curl -fsS -m 3 "http://127.0.0.1:$CDP_PORT/json/list" | tr -d '\r' | sed -n 's/^ *"url": *"\(.*\)",*$/\1/p' ;;
  *) usage ;;
esac
