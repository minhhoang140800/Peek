param(
    [string]$Version = '',
    [string]$Message = '',
    [switch]$NoPush
)
# Builds Peek, packs Peek-Setup.exe and publishes a GitHub Release that the
# in-app updater picks up (Settings > Check for updates, or automatically).
# Usage: .\Publish.ps1            (bumps the patch version past the latest release)
#        .\Publish.ps1 -Version 0.2.0 -Message "Peek 0.2.0"
#        .\Publish.ps1 -NoPush   (build the installer only)
$ErrorActionPreference = 'Stop'
$repo = 'minhhoang140800/Peek'
$root = $PSScriptRoot
Set-Location -LiteralPath $root
$utf8 = [Text.UTF8Encoding]::new($false)

# 0. Toolchain: MSVC developer shell, rustup, LLVM, FFmpeg development prefix, Inno Setup.
$vsShell = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\Launch-VsDevShell.ps1'
if (-not $env:VSCMD_VER) {
    if (-not (Test-Path -LiteralPath $vsShell)) { throw 'Visual Studio 2022 Build Tools (C++) not found.' }
    & $vsShell -Arch amd64 -HostArch amd64 -SkipAutomaticLocation | Out-Null
    Set-Location -LiteralPath $root
}
$env:PATH = (Join-Path $env:USERPROFILE '.cargo\bin') + ';' + $env:PATH
$ffmpegDir = & (Join-Path $root 'scripts\setup-ffmpeg.ps1')
if ($ffmpegDir -is [array]) { $ffmpegDir = $ffmpegDir[-1] }
$env:FFMPEG_DIR = $ffmpegDir
$env:LIBCLANG_PATH = Join-Path $env:ProgramFiles 'LLVM\bin'
$env:PATH = (Join-Path $ffmpegDir 'bin') + ';' + $env:PATH
$innoDirs = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6'),
    'C:\Program Files (x86)\Inno Setup 6',
    'C:\Program Files\Inno Setup 6'
)
$iscc = $innoDirs | ForEach-Object { Join-Path $_ 'ISCC.exe' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) { throw 'ISCC.exe (Inno Setup 6) not found.' }

# 1. Version (X.Y.Z): explicit, or one patch past the latest GitHub release.
$cargoPath = Join-Path $root 'Cargo.toml'
$cargoToml = [IO.File]::ReadAllText($cargoPath)
if ($cargoToml -notmatch '(?ms)^\[workspace\.package\].*?^\s*version\s*=\s*"(\d+\.\d+\.\d+)"') {
    throw 'Could not read [workspace.package] version from Cargo.toml.'
}
$currentVer = $Matches[1]
$publishedVer = ''
$gh = (Get-Command gh.exe -ErrorAction SilentlyContinue).Source
if ($gh) {
    $prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $latestTag = (& $gh release view --repo $repo --json tagName --jq '.tagName' 2>$null)
    $ErrorActionPreference = $prev
    if ($latestTag -match '^v(\d+\.\d+\.\d+)$') { $publishedVer = $Matches[1] }
}
if ($Version) {
    $Version = $Version.Trim().TrimStart('v', 'V')
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version'. Expected X.Y.Z." }
} elseif ($publishedVer -and ([version]$currentVer -le [version]$publishedVer)) {
    $p = $publishedVer.Split('.') | ForEach-Object { [int]$_ }
    $Version = "$($p[0]).$($p[1]).$($p[2] + 1)"
    Write-Host "Auto-bumping version: $currentVer -> $Version (latest on GitHub: v$publishedVer)" -ForegroundColor Cyan
} else {
    $Version = $currentVer
}
$tag = "v$Version"
Write-Host "==> Preparing Peek $tag..." -ForegroundColor Cyan
if ($Version -ne $currentVer) {
    $updated = [Regex]::Replace($cargoToml, '(?ms)(^\[workspace\.package\].*?^\s*version\s*=\s*")\d+\.\d+\.\d+(")', "`${1}$Version`${2}", 1)
    [IO.File]::WriteAllText($cargoPath, $updated, $utf8)
    & cargo update --workspace --offline
    if ($LASTEXITCODE -ne 0) { throw 'cargo update --workspace --offline failed.' }
}

# 2. Build.
& cargo build --locked --release -p towavue-app
if ($LASTEXITCODE -ne 0) { throw 'cargo build --release failed.' }

# 3. Stage: peek.exe, FFmpeg DLLs, licenses.
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'licenses') | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'target\release\peek.exe') -Destination $stage
Get-ChildItem -LiteralPath (Join-Path $ffmpegDir 'bin') -Filter '*.dll' | Copy-Item -Destination $stage
# One-click default app (Settings): PS-SFTA (MIT) plus Peek's wrapper.
Get-ChildItem -LiteralPath (Join-Path $root 'packaging\peek') -Filter '*.ps1' | Copy-Item -Destination $stage
foreach ($file in @('LICENSE-APACHE', 'NOTICE', 'CODEC-PATENTS.txt')) {
    $source = Join-Path $root $file
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $stage 'licenses') }
}
foreach ($file in @('COPYING.LGPLv2.1', 'COPYING.GPLv2', 'COPYING.GPLv3', 'LICENSE.md')) {
    $source = Join-Path $ffmpegDir $file
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination (Join-Path $stage "licenses\FFmpeg-$file") }
}
$guide = @"
<!doctype html><meta charset="utf-8"><title>Peek licenses</title>
<style>body{font:14px/1.5 'Segoe UI',sans-serif;max-width:720px;margin:40px auto;padding:0 16px}</style>
<h1>Peek $Version</h1>
<p>Peek is free software under the Apache License 2.0 (<a href="LICENSE-APACHE">LICENSE-APACHE</a>).
It is based on <a href="https://github.com/sheetau/towavue">towavue</a> by sheeta (Apache-2.0, see <a href="NOTICE">NOTICE</a>).</p>
<p>Media decoding uses FFmpeg (<a href="https://ffmpeg.org/legal.html">ffmpeg.org/legal</a>); its license files are in this folder.
Peek's source code: <a href="https://github.com/$repo">github.com/$repo</a>. Codec patent notes: <a href="CODEC-PATENTS.txt">CODEC-PATENTS.txt</a>.</p>
"@
[IO.File]::WriteAllText((Join-Path $stage 'licenses\START-HERE.html'), $guide, $utf8)

# 4. Installer + update manifest.
& $iscc "/DAppVersion=$Version" (Join-Path $root 'installer\peek.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup build failed.' }
$setupPath = Join-Path $dist 'Peek-Setup.exe'
if (-not (Test-Path -LiteralPath $setupPath)) { throw 'dist\Peek-Setup.exe was not created.' }
$sha256 = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
$bytes = (Get-Item -LiteralPath $setupPath).Length
$manifestPath = Join-Path $dist 'Peek-Update.txt'
[IO.File]::WriteAllText($manifestPath, "peek-update-v1`nversion=$Version`nbytes=$bytes`nsha256=$sha256`n", $utf8)
Write-Host "Built Peek-Setup.exe ($([math]::Round($bytes / 1MB, 2)) MB) | SHA-256: $sha256" -ForegroundColor Green

if ($NoPush) {
    Write-Host 'Build ready (-NoPush: skipping git push and GitHub Release).' -ForegroundColor Yellow
    return
}

# 5. Commit and push main, then publish the release (the app updates from it).
if (-not $gh) { throw 'gh CLI not found.' }
if (-not $Message) { $Message = "Peek $Version" }
& git add -A
if (& git status --porcelain) {
    & git commit -m $Message
    if ($LASTEXITCODE -ne 0) { throw 'git commit failed.' }
}
& git push origin HEAD:main
if ($LASTEXITCODE -ne 0) { throw 'git push origin main failed.' }
$prev = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
& $gh release view $tag --repo $repo 2>&1 | Out-Null
$exists = ($LASTEXITCODE -eq 0)
if ($exists) {
    & $gh release upload $tag $setupPath $manifestPath --repo $repo --clobber
} else {
    & $gh release create $tag $setupPath $manifestPath --repo $repo --target main --title "Peek $Version" --generate-notes
}
$code = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($code -ne 0) { throw "Failed to publish GitHub Release $tag." }
Write-Host "==> Published Peek $tag. Installed copies will offer the update." -ForegroundColor Green
