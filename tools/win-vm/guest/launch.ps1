# Starts the client with the WebView2 remote debugging port. Runs in the desktop session.
# The host script sets $Port and $Exe in front of this text.
if (-not $Port) { $Port = 9322 }
if (-not $Exe) { $Exe = 'C:\DeskPal\app\DeskPal.exe' }
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = "--remote-debugging-port=$Port"
$process = Start-Process -FilePath $Exe -WorkingDirectory (Split-Path $Exe) -PassThru
"started pid=$($process.Id) port=$Port"
