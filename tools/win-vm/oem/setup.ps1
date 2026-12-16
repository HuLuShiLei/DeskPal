# One-time guest setup for the DeskPal test VM (runs elevated at the first sign-in). Safe to run again.
$ErrorActionPreference = 'Continue'
$ProgressPreference = 'SilentlyContinue'
function Step($name) { Write-Output "== $(Get-Date -Format HH:mm:ss) $name" }

Step 'power: never sleep, never blank, no hibernate'
powercfg /change monitor-timeout-ac 0
powercfg /change standby-timeout-ac 0
powercfg /change hibernate-timeout-ac 0
powercfg /hibernate off

Step 'no lock screen on resume, no automatic Windows Update during tests'
New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -Name NoAutoUpdate -Value 1 -Type DWord
New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Personalization' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Personalization' -Name NoLockScreen -Value 1 -Type DWord

# The virtual clock chip runs on UTC. Windows reads it as local time by default, so after every cold boot
# the clock is off by the time zone offset until the time service corrects it, and durations shown by the
# client ("for 12 minutes") are wrong by hours.
Step 'hardware clock is UTC'
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\TimeZoneInformation' -Name RealTimeIsUniversal -Value 1 -Type DWord

Step 'OpenSSH Server'
$cap = Get-WindowsCapability -Online -Name 'OpenSSH.Server*'
Write-Output "capability: $($cap.Name) $($cap.State)"
if ($cap.State -ne 'Installed') {
    Add-WindowsCapability -Online -Name $cap.Name
}
New-Item -ItemType Directory -Path 'C:\ProgramData\ssh' -Force | Out-Null
Copy-Item 'C:\OEM\authorized_keys' 'C:\ProgramData\ssh\administrators_authorized_keys' -Force
icacls 'C:\ProgramData\ssh\administrators_authorized_keys' /inheritance:r /grant '*S-1-5-32-544:F' /grant '*S-1-5-18:F'
New-Item -Path 'HKLM:\SOFTWARE\OpenSSH' -Force | Out-Null
Set-ItemProperty -Path 'HKLM:\SOFTWARE\OpenSSH' -Name DefaultShell -Value 'C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe'
Set-Service -Name sshd -StartupType Automatic
Start-Service sshd
# Key login only. The config file exists after the first start.
$config = 'C:\ProgramData\ssh\sshd_config'
if (Test-Path $config) {
    (Get-Content $config) -replace '^#?PasswordAuthentication .*', 'PasswordAuthentication no' | Set-Content $config
    Restart-Service sshd
}
# The rule Windows adds itself only covers the Private profile; this network is Public.
if (-not (Get-NetFirewallRule -Name 'deskpal-vm-ssh' -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -Name 'deskpal-vm-ssh' -DisplayName 'DeskPal VM sshd' -Enabled True -Profile Any `
        -Direction Inbound -Protocol TCP -Action Allow -LocalPort 22 | Out-Null
}
Get-Service sshd | Format-List Name, Status, StartType

# dockur turns UAC off, which makes every program run elevated. Real users run the client with a normal
# token, and WebView2 Runtime 150+ ignores WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS in elevated processes,
# so the debugging port would never open. Takes effect after the restart below.
Step 'UAC on'
Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name EnableLUA -Value 1 -Type DWord

Step 'done, restarting'
# win-vm.sh waits for a boot that is newer than this file.
Set-Content 'C:\OEM\setup.done' (Get-Date -Format o)
shutdown /r /t 5
