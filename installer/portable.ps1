#Requires -Version 7.0
# Package the existing self-contained win-x64 publish. This never starts the window manager.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$publish = Join-Path $root 'artifacts/hyprwin'
$exe = Get-Item -LiteralPath (Join-Path $publish 'hyprwin.exe')
$version = ([version]$exe.VersionInfo.FileVersion).ToString(3)
$name = "HyprWin-$version-win-x64.zip"
$path = Join-Path $root "artifacts/$name"
$required = @('hyprwin.exe', 'hyprwin.dll', 'HyprWin.Core.dll', 'coreclr.dll', 'lua54.dll', 'hyprwin.runtimeconfig.json')
foreach ($file in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $file) -PathType Leaf)) {
        throw "Missing $file in $publish. Publish for win-x64 with --self-contained first."
    }
}

$stream = [System.IO.File]::Create("$path.partial")
try {
    $zip = [System.IO.Compression.ZipArchive]::new($stream, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        function Add-HyprWinFile([string]$source, [string]$entry) {
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, $entry.Replace('\', '/'))
        }
        foreach ($file in Get-ChildItem -LiteralPath $publish -File -Recurse -Force) {
            if ($file.Extension -eq '.pdb') { continue }
            Add-HyprWinFile $file.FullName ([System.IO.Path]::GetRelativePath($publish, $file.FullName))
        }
        foreach ($doc in Get-ChildItem -LiteralPath (Join-Path $root 'docs') -Filter '*.md' -File) {
            Add-HyprWinFile $doc.FullName "docs/$($doc.Name)"
        }
        Add-HyprWinFile (Join-Path $root 'examples/desktop.lua') 'examples/desktop.lua'
        Add-HyprWinFile (Join-Path $root 'README.md') 'README.md'
        Add-HyprWinFile (Join-Path $root 'src/HyprWin.Core/init.lua') 'example-init.lua'
    }
    finally { $zip.Dispose() }
}
finally { $stream.Dispose() }

$archive = [System.IO.Compression.ZipFile]::OpenRead("$path.partial")
try {
    foreach ($file in ($required + @('docs/CONFIG.md', 'README.md', 'example-init.lua', 'examples/desktop.lua'))) {
        if ($archive.GetEntry($file).Length -lt 1) { throw "Invalid ZIP entry $file" }
    }
}
finally { $archive.Dispose() }

[System.IO.File]::Move("$path.partial", $path, $true)
$hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$path.sha256" -Value "$hash  $name" -Encoding ascii
Write-Output "$hash  $path"
