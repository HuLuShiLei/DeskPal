# Lists the visible top-level windows of DeskPal.exe as JSON: title, rectangle, visible, topmost, shown in the
# taskbar, plus the work area of the primary screen. For checks on native window behaviour.
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class DeskPalVmWindows
{
    public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    public static List<object[]> List(uint[] pids)
    {
        var rows = new List<object[]>();
        var foreground = GetForegroundWindow();
        EnumWindows((hwnd, _) =>
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (Array.IndexOf(pids, pid) < 0) return true;
            var title = new StringBuilder(256);
            var cls = new StringBuilder(256);
            GetWindowText(hwnd, title, 256);
            GetClassName(hwnd, cls, 256);
            RECT r;
            GetWindowRect(hwnd, out r);
            long ex = GetWindowLongPtr(hwnd, -20).ToInt64();
            rows.Add(new object[] { title.ToString(), cls.ToString(), r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
                IsWindowVisible(hwnd), IsIconic(hwnd), (ex & 0x8) != 0, (ex & 0x80) != 0, hwnd == foreground });
            return true;
        }, IntPtr.Zero);
        return rows;
    }
}
'@
[DeskPalVmWindows]::SetProcessDPIAware() | Out-Null
$pids = [uint32[]]@(Get-Process -Name DeskPal -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$windows = @()
if ($pids.Count -gt 0) {
    foreach ($row in [DeskPalVmWindows]::List($pids)) {
        # Skip the hidden helper windows WPF, the tray icon and the input method create.
        if (-not $row[6]) { continue }
        $windows += [ordered]@{
            title = $row[0]; class = $row[1]; x = $row[2]; y = $row[3]; width = $row[4]; height = $row[5]
            visible = $row[6]; minimized = $row[7]; topmost = $row[8]; toolWindow = $row[9]; foreground = $row[10]
        }
    }
}
$area = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
[ordered]@{
    processes = $pids.Count
    webview2Processes = @(Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'" | Where-Object CommandLine -match 'DeskPal\\WebView2').Count
    screen = [ordered]@{ width = $screen.Width; height = $screen.Height }
    workArea = [ordered]@{ x = $area.X; y = $area.Y; width = $area.Width; height = $area.Height }
    windows = $windows
} | ConvertTo-Json -Depth 4
