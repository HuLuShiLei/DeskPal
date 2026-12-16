# Full-screen capture of the desktop session (tray, native windows, pinned cards).
# The host script sets $Out in front of this text.
if (-not $Out) { $Out = 'C:\DeskPal\vm\screen.png' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type 'using System.Runtime.InteropServices; public static class DeskPalVmDpi { [DllImport("user32.dll")] public static extern bool SetProcessDPIAware(); }'
[DeskPalVmDpi]::SetProcessDPIAware() | Out-Null
$bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
$graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
$bitmap.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$bitmap.Dispose()
"saved $Out $($bounds.Width)x$($bounds.Height)"
