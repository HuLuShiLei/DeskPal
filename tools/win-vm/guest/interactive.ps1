# The scheduled task DeskPalVmJob runs this in the signed-in desktop session, so windows it opens are
# visible and screenshots work. sshd sessions live in session 0 and cannot do either.
$dir = 'C:\DeskPal\vm'
try {
    & "$dir\job.ps1" *> "$dir\job.log"
} catch {
    $_ | Out-File "$dir\job.log" -Append
}
Set-Content "$dir\job.done" 'done'
