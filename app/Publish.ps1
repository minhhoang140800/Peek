param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = '',
    [switch]$NoPush
)
# Builds Peek 2 (C#/Avalonia + libmpv), packs Peek-Setup.exe and publishes a
# GitHub release the in-app updaters (0.1.x and 2.x) pick up.
# Usage: .\Publish.ps1 -Version 2.0.0 -Notes "..."     (-NoPush: build only)
$ErrorActionPreference = 'Stop'
$repo = 'minhhoang140800/Peek'
$root = $PSScriptRoot
$project = Join-Path $root 'src\Peek\Peek.csproj'
$utf8 = [Text.UTF8Encoding]::new($false)
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version'." }
if (-not (Test-Path (Join-Path $root 'vendor\mpv\libmpv-2.dll'))) { throw 'vendor\mpv\libmpv-2.dll is missing (shinchiro mpv-dev-x86_64).' }
$iscc = @((Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'), 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe') |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found.' }

# 1. Version in the project.
$csproj = [IO.File]::ReadAllText($project)
$csproj = [Regex]::Replace($csproj, '<Version>[^<]*</Version>', "<Version>$Version</Version>")
[IO.File]::WriteAllText($project, $csproj, $utf8)

# 2. Publish (self-contained, ReadyToRun for fast start).
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $stage
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
Get-ChildItem $stage -Filter '*.pdb' | Remove-Item -Force
foreach ($extra in @('DirectML.Debug.dll', 'onnxruntime.lib')) { Remove-Item (Join-Path $stage $extra) -Force -ErrorAction SilentlyContinue }

# Licenses: Peek (GPL-3.0 because it ships mpv's GPL build), mpv, Avalonia.
$licenses = Join-Path $stage 'licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
@"
Peek $Version - https://github.com/$repo
Video and audio playback: mpv (libmpv, GPL build from github.com/shinchiro/mpv-winbuild-cmake),
source https://github.com/mpv-player/mpv. Interface: Avalonia (MIT). PSD preview: PsdSharp (MIT).
Default-app helper: PS-SFTA (MIT). Peek's source code is at https://github.com/$repo.
"@ | Set-Content -Encoding utf8 (Join-Path $licenses 'README.txt')

# 3. Installer + update manifest.
& $iscc "/DAppVersion=$Version" (Join-Path $root 'installer\peek.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }
$setup = Join-Path $dist 'Peek-Setup.exe'
$sha = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$bytes = (Get-Item $setup).Length
$manifest = Join-Path $dist 'Peek-Update.txt'
[IO.File]::WriteAllText($manifest, "peek-update-v1`nversion=$Version`nbytes=$bytes`nsha256=$sha`n", $utf8)
Write-Host "Built Peek-Setup.exe $([math]::Round($bytes / 1MB, 1)) MB, sha256 $sha"
if ($NoPush) { return }

# 4. Commit, push, release.
Push-Location (Split-Path $root)
try {
    git add -- app
    git commit -q -m "Peek $Version" 2>$null
    git push origin HEAD:main
    if ($LASTEXITCODE -ne 0) { throw 'git push failed.' }
    $tag = "v$Version"
    $notesText = if ($Notes) { $Notes } else { "Peek $Version" }
    gh release create $tag $setup $manifest --repo $repo --title "Peek $Version" --notes $notesText --target main
    if ($LASTEXITCODE -ne 0) { throw 'gh release create failed.' }
    Write-Host "Published https://github.com/$repo/releases/tag/$tag"
}
finally { Pop-Location }
