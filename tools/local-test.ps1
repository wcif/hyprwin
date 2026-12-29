#Requires -Version 7.2
<#
.SYNOPSIS
    Build, test real windows on invisible desktops, and measure motion over IPC.
.EXAMPLE
    pwsh -File tools/local-test.ps1 -Repeats 5 -SoakSeconds 120
.NOTES
    Global-input smoke and installer tests run on disposable CI desktops.
#>
[CmdletBinding()]
param(
    [ValidateRange(1, 7200)][int] $SoakSeconds = 60,
    [ValidateRange(1, 50)][int] $Repeats = 1
)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'The native suites require Windows.' }
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts/local-test'
$run = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
$logs = (New-Item -ItemType Directory -Path "$out/$run").FullName
$report = Join-Path $out 'report.md'
$sdk = Join-Path $root 'artifacts/dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $sdk)) { $sdk = (Get-Command dotnet.exe).Source }
$tfm = 'net10.0-windows10.0.17763.0'
$desktop = "$root/tests/HyprWin.DesktopTests/bin/Release/$tfm/HyprWin.DesktopTests.exe"
$hostExe = "$root/tests/HyprWin.Isolated/bin/Release/$tfm/HyprWin.Isolated.exe"
$app = "$root/src/HyprWin/bin/Release/$tfm/hyprwin.exe"
$rows = [System.Collections.Generic.List[string]]::new()
$failed = [System.Collections.Generic.List[string]]::new()

function Invoke-TestStage {
    param([string] $Name, [string] $Exe, [string[]] $Arguments, [int] $Timeout = 90, [int] $Expected = 0)
    Write-Host "Running $Name"
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $log = Join-Path $logs "$Name.log"
    $result = 'FAIL'
    $process = [Diagnostics.Process]::new()
    try {
        $start = [Diagnostics.ProcessStartInfo]::new($Exe)
        $start.WorkingDirectory = $root
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        $start.Environment['DOTNET_ROOT'] = Split-Path -Parent $sdk
        $start.Environment['PATH'] = "$(Split-Path -Parent $sdk);$env:PATH"
        if ($Exe -eq $desktop) {
            $start.Environment['HYPRWIN_TEST_HOST'] = $hostExe
            $start.Environment['TEMP'] = $logs
            $start.Environment['TMP'] = $logs
        }
        foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
        $process.StartInfo = $start
        [void]$process.Start()
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($Timeout * 1000)) {
            $process.Kill($true)
            $result = 'TIMEOUT'
        }
        $stdout.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult() | Set-Content -LiteralPath $log
        $stderr.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult() | Add-Content -LiteralPath $log
        if ($result -eq 'TIMEOUT') { throw "Watchdog expired after $Timeout seconds" }
        if ($process.ExitCode -ne $Expected) { throw "Exit $($process.ExitCode), expected $Expected" }
        $result = 'PASS'
    }
    catch {
        $_.ToString() | Add-Content -LiteralPath $log
        Write-Warning "$Name failed. See $log"
        $failed.Add($Name)
    }
    finally {
        $process.Dispose()
        $rows.Add("| [$Name]($run/$Name.log) | $result | $([math]::Round($watch.Elapsed.TotalSeconds, 2)) |")
    }
}

try {
    Invoke-TestStage build $sdk @('build', 'HyprWin.slnx', '-c', 'Release') 300
    if ($failed.Count -eq 0) {
        Invoke-TestStage format $sdk @('format', 'whitespace', 'HyprWin.slnx', '--no-restore', '--verify-no-changes') 180
        Invoke-TestStage unit $sdk @('test', 'tests/HyprWin.Tests', '-c', 'Release', '--no-build', '--logger', 'trx', '--results-directory', $logs) 180
        Invoke-TestStage config $app @('--check-config', '--config', 'src/HyprWin.Core/init.lua')
        Invoke-TestStage profile $app @('--check-config', '--config', 'examples/desktop.lua')
        foreach ($bad in 'syntax', 'unknown') {
            $lua = if ($bad -eq 'syntax') { 'config = { gaps_in = }' } else { 'config = { bad_setting = true }' }
            Set-Content -LiteralPath "$logs/$bad.lua" -Value $lua
            Invoke-TestStage "reject-$bad" $app @('--check-config', '--config', "$logs/$bad.lua") -Expected 1
        }
        foreach ($i in 1..$Repeats) {
            Invoke-TestStage "desktop-$i" $desktop @()
            foreach ($mode in 'still', 'animations') {
                Invoke-TestStage "ipc-$mode-$i" $desktop @('--ipc', $mode)
            }
        }
        Invoke-TestStage idle $desktop @('--idle')
        Invoke-TestStage slides $desktop @('--slides')
        Invoke-TestStage preview $desktop @('--preview')
        if ([Environment]::OSVersion.Version.Build -eq 19045) { Invoke-TestStage terminal-slots $desktop @('--terminals') }
        Invoke-TestStage explorer-resize $desktop @('--explorer')
        Invoke-TestStage browser-swap $desktop @('--browser')
        Invoke-TestStage motion-profile $desktop @('--profile-motion')
        Invoke-TestStage soak $desktop @('--soak', "$SoakSeconds") ($SoakSeconds + 75)
    }
}
finally {
    $timings = Get-Content "$logs/soak.log" -ErrorAction SilentlyContinue | Where-Object { $_ -like 'Motion:*' }
    $unit = Get-Content "$logs/unit.log" -ErrorAction SilentlyContinue | Where-Object { $_ -match 'Passed!|Failed!' }
    @(
        "# HyprWin local tests"
        ""
        "$(Get-Date -Format o) on $([Environment]::OSVersion.VersionString), .NET SDK $(& $sdk --version)."
        ""
        "| Stage and log | Result | Seconds |"
        "| --- | --- | ---: |"
        $rows
        ""
        $unit
        ""
        "## Swap landing timing"
        ""
        if ($timings) { $timings } else { "No motion samples available." }
        ""
        "Elapsed time from each IPC command until both visible windows reach their swapped frames and the thumbnail host is gone. Single-move counts refer to the sampled window. These measurements do not count DWM presentations."
        ""
        "Private desktop tests use a kill-on-close Windows job with a 60 s watchdog plus the soak duration. The IPC build redirects its log and recovery journal into the [run directory]($run/)."
        ""
        "Global-input smoke, wallpaper and installer tests run only on disposable CI desktops. Physical hardware scenarios require manual checks."
    ) | Set-Content -LiteralPath $report
    Copy-Item -LiteralPath $report -Destination "$out/$run.md"
    Write-Host "Report saved to $report"
}
if ($failed.Count) { throw "Failed stages: $($failed -join ', ')" }
