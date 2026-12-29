#Requires -Version 7.2
[CmdletBinding()]
param([switch]$Critical, [switch]$TraceIdle, [switch]$NativeLimits, [switch]$ValidateOnly, [int]$GuardPid, [long]$GuardStart)
if ($GuardPid) {
    $process = Get-Process -Id $GuardPid -ErrorAction SilentlyContinue
    if ($process -and $process.ProcessName -eq 'hyprwin' -and $process.StartTime.ToFileTimeUtc() -eq $GuardStart -and !$process.WaitForExit(898000)) {
        $process.Kill()
    }
    return
}
$ErrorActionPreference='Stop'

function Request-ReviewQuit([uint32] $ManagerId, [string] $PipeName) {
    # The pipe name is shared by all desktops. A replacement manager must never
    # receive a delayed quit from the previous review.
    if (!('Review.HyprWinReviewPipe' -as [type])) {
        Add-Type -Name HyprWinReviewPipe -Namespace Review -MemberDefinition @'
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        public static extern bool GetNamedPipeServerProcessId(
            Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
'@
    }
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, 'InOut', 'Asynchronous, CurrentUserOnly')
    try {
        $pipe.Connect(500)
        [uint32]$owner = 0
        if ([Review.HyprWinReviewPipe]::GetNamedPipeServerProcessId($pipe.SafePipeHandle, [ref]$owner) -and $owner -eq $ManagerId) {
            $request = [Text.Encoding]::UTF8.GetBytes("quit`n")
            if (!$pipe.WriteAsync($request, 0, $request.Length).Wait(500)) { throw 'Quit request timed out' }
        }
    } finally { $pipe.Dispose() }
}

$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$env:DOTNET_ROOT = Join-Path $artifacts 'dotnet'
$exe = Join-Path $root 'src/HyprWin/bin/Release/net10.0-windows10.0.17763.0/hyprwin.exe'
$review = New-Item -ItemType Directory -Path (Join-Path $artifacts 'task3-review') -Force
$config = Join-Path $review.FullName 'review.lua'
$lua = Get-Content -LiteralPath (Join-Path $root 'src/HyprWin.Core/init.lua') -Raw
if ($NativeLimits) { $lua = $lua.Replace('bypass_size_limits = true', 'bypass_size_limits = false') }
if (!$ValidateOnly -and (Get-Process -Name glazewm -ErrorAction SilentlyContinue)) { throw 'Close GlazeWM before the review.' }
if (!$ValidateOnly -and (Get-Process -Name hyprwin -ErrorAction SilentlyContinue)) {
    throw 'HyprWin is already running. Quit it with Ctrl+Alt+Shift+Q, then retry.'
}
if ($ValidateOnly) { $config = Join-Path $review.FullName 'validation.lua' }
Set-Content -LiteralPath $config -Value $lua -Encoding utf8NoBOM -NoNewline
$info = [Diagnostics.ProcessStartInfo]::new($exe)
$info.WorkingDirectory = $root
$info.CreateNoWindow = $true
$info.UseShellExecute = $false
if ($ValidateOnly) { $info.ArgumentList.Add('--check-config') }
$info.ArgumentList.Add('--config')
$info.ArgumentList.Add($config)
$trace = Join-Path $review.FullName ("idle-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
if (!$ValidateOnly) {
    Write-Host "Using $exe"
    Write-Host 'Timed ghost review on your desktop for up to 15 minutes. Press Ctrl+Alt+Shift+Q to quit or Ctrl+Alt+Shift+P to pause.'
    $info.Environment['HYPRWIN_IDLE_TRACE'] = $trace
    Write-Host "First 5 minutes traced to $trace. Leave the first 35 seconds idle."
}
$app = [Diagnostics.Process]::Start($info)
try {
    if ($ValidateOnly) {
        if (!$app.WaitForExit(10000) -or $app.ExitCode -ne 0) { throw 'Lua validation failed' }
        Write-Host "OK ghost Lua, critical damping, slide"
        # Exercise the timeout request on a disposable pipe, never the live manager.
        $name = "hyprwin-test-$([guid]::NewGuid())"
        $server = [IO.Pipes.NamedPipeServerStream]::new($name, 'InOut', 1, 'Byte', 'Asynchronous, CurrentUserOnly', 256, 256)
        try {
            foreach ($expected in 0, $PID) {
                $connection = $server.WaitForConnectionAsync()
                Request-ReviewQuit $expected $name
                if (!$connection.Wait(2000)) { throw 'Timeout request did not connect' }
                $buffer = [byte[]]::new(16)
                $read = $server.ReadAsync($buffer, 0, $buffer.Length)
                if (!$read.Wait(2000)) { throw 'Timeout request did not finish' }
                $message = [Text.Encoding]::UTF8.GetString($buffer, 0, $read.Result)
                if ($message -cne $(if ($expected) { "quit`n" } else { '' })) { throw 'Wrong timeout request' }
                $server.Disconnect()
            }
            Write-Host 'OK only the review PID receives quit'
        } finally { $server.Dispose() }
        return
    }
    if ($app.WaitForExit(1200)) { throw 'Manager exited during startup' }
    # Keep the time limit even if the user closes the launcher console while tracing.
    Start-Process -WindowStyle Hidden -FilePath (Join-Path $PSHOME 'pwsh.exe') -ArgumentList @(
        '-NoProfile', '-File', ('"' + $PSCommandPath + '"'), '-GuardPid', $app.Id, '-GuardStart', $app.StartTime.ToFileTimeUtc()
    )
    if (!(Test-Path -LiteralPath $trace)) { Write-Warning "Trace missing. Check $env:LOCALAPPDATA\HyprWin\hyprwin.log" }
    if (!$app.WaitForExit(893000)) {
        Write-Host 'Scheduled review end. Asking HyprWin to quit and remove its tray icon.'
        try { Request-ReviewQuit $app.Id "hyprwin-$([Environment]::UserName)" }
        catch { Write-Warning "Could not request a clean exit. $_" }
        if (!$app.WaitForExit(5000)) { Write-Warning 'Review deadline reached. Forcing the test manager to stop.' }
    }
    if ($app.HasExited -and $app.ExitCode -ne 0) { Write-Warning "Review manager exited with code $($app.ExitCode). Check $env:LOCALAPPDATA\HyprWin\hyprwin.log" }
} finally {
    if (!$app.HasExited) { $app.Kill(); [void]$app.WaitForExit(3000) }
    $app.Dispose()
}
