# Only capture the disposable GitHub-hosted desktop. Never capture a developer's screen.
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { return }
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$dir = New-Item -ItemType Directory -Path "$PSScriptRoot/../artifacts/test" -Force
# The workspace and LocalAppData can be on different drives. Stage everything
# under one artifact root so upload-artifact can derive the relative paths.
Get-ChildItem "$env:LOCALAPPDATA/HyprWin/hyprwin.log*" -File -ErrorAction SilentlyContinue |
    Copy-Item -Destination $dir.FullName -Force
Get-ChildItem "$env:TEMP/HyprWin-*/hyprwin.log" -File -ErrorAction SilentlyContinue |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination "$($dir.FullName)/$($_.Directory.Name).log" -Force }
$bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bitmap = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
try {
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try { $graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size) }
    finally { $graphics.Dispose() }
    $bitmap.Save((Join-Path $dir.FullName "failure-$(Get-Date -Format HHmmssfff).png"), [System.Drawing.Imaging.ImageFormat]::Png)
}
finally { $bitmap.Dispose() }
