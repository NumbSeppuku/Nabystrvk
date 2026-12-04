# Updates NabyScape to the newest official release WITHOUT losing your mods.
#
#   Right-click > Run with PowerShell, or:  powershell -ExecutionPolicy Bypass -File .\update-with-my-mods.ps1
#
# How it works: your mods live on the git branch "my-mods". This script downloads the
# newest official release, merges it into that branch, builds it, and installs the
# result over your installed NabyScape. Don't use the in-app "Install update" button:
# that installs the official build and drops your mods (running this script again
# brings them back).
#
#   -BuildOnly   rebuild and reinstall your current mods without checking for updates
#   -RunTests    also run NabyScape's own tests during the build (slower)
param([switch]$BuildOnly, [switch]$RunTests)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }
function Fail($text) { Write-Host "`n$text" -ForegroundColor Red; Read-Host 'Press Enter to close'; exit 1 }

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { Fail 'git is not installed.' }
if (-not ((& dotnet --list-sdks 2>$null) -match '^10\.')) { Fail 'The .NET 10 SDK is missing. Install it with:  winget install Microsoft.DotNet.SDK.10' }

$branch = (git rev-parse --abbrev-ref HEAD).Trim()
if ($branch -ne 'my-mods') { Fail "You're on branch '$branch'. Switch back with:  git checkout my-mods" }
if (git status --porcelain) { Fail "You have uncommitted changes. Commit them first (git add -A; git commit -m 'my change') and run this again." }

if (-not $BuildOnly) {
    Step 'Checking for a new official release'
    git fetch origin --tags --quiet
    $latest = (git tag --list 'v*' --sort=-v:refname | Select-Object -First 1).Trim()
    git merge-base --is-ancestor $latest HEAD
    if ($LASTEXITCODE -eq 0) {
        Write-Host "You already have the newest release ($latest) with your mods."
        $again = Read-Host 'Rebuild and reinstall anyway? (y/N)'
        if ($again -notmatch '^[yY]') { exit 0 }
    } else {
        Step "Merging $latest into your mods"
        git merge --no-edit $latest
        if ($LASTEXITCODE -ne 0) {
            git merge --abort
            Fail "The update changed the same code your mods change, so git couldn't combine them automatically.`nNothing was changed. Ask Claude: 'merge the latest NabyScape release into my-mods and fix the conflicts'."
        }
    }
}

Step 'Building (this takes a minute or two)'
$buildArgs = @{ OutputDirectory = (Join-Path $PSScriptRoot 'artifacts') }
if (-not $RunTests) { $buildArgs.SkipTests = $true }
& (Join-Path $PSScriptRoot 'build.ps1') @buildArgs
$built = Join-Path $PSScriptRoot 'artifacts\NabyScape.exe'
if (-not (Test-Path $built)) { Fail 'Build failed - see the messages above.' }

Step 'Installing'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\NabyScape'
$installed = Join-Path $installDir 'NabyScape.exe'
if (-not (Test-Path $installed)) { Fail "NabyScape isn't installed at $installDir. Install the official version once, then run this again." }
if (Get-Process NabyScape -ErrorAction SilentlyContinue) {
    Start-Process -FilePath $installed -ArgumentList '--exit' -WindowStyle Hidden
    for ($i = 0; $i -lt 40 -and (Get-Process NabyScape -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 250 }
    Get-Process NabyScape -ErrorAction SilentlyContinue | Stop-Process -Force
}
# Keep the very first (official) copy as the backup; never overwrite it with a modded one.
$backup = "$installed.before-mods.bak"
if (-not (Test-Path $backup)) { Copy-Item -LiteralPath $installed -Destination $backup }
# Windows can hold the file for a moment after the app exits, so retry briefly.
for ($i = 0; ; $i++) {
    try { Copy-Item -LiteralPath $built -Destination $installed -Force -ErrorAction Stop; break }
    catch { if ($i -ge 40) { Fail "Couldn't replace NabyScape.exe (it's still in use). Quit NabyScape from the tray and run this again." }; Start-Sleep -Milliseconds 500 }
}
Start-Process -FilePath $installed
Write-Host "`nDone. NabyScape is running with your mods." -ForegroundColor Green
Write-Host "(Your original official copy is kept as NabyScape.exe.before-mods.bak in $installDir.)"
Start-Sleep -Seconds 3
