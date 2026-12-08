@echo off
setlocal
set "NABY_PREVIEW_ROOT=%~dp0"
powershell.exe -NoProfile -Command "$ErrorActionPreference='Stop'; $id=[IO.File]::ReadAllText((Join-Path $env:NABY_PREVIEW_ROOT 'current.txt')).Trim(); if($id -cnotmatch '\A[0-9a-f]{40}\z'){throw 'The preview selection is invalid.'}; $folder=Join-Path $env:NABY_PREVIEW_ROOT ('releases\'+$id); $exe=Join-Path $folder 'NabyScape.exe'; $release=Get-Content -LiteralPath (Join-Path $folder 'release.json') -Raw | ConvertFrom-Json; if($release.commit -cne $id -or (Get-Item -LiteralPath $exe).VersionInfo.ProductName -cne 'NabyScape Preview' -or (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -cne $release.sha256){throw 'Preview verification failed. Nothing was launched.'}; Start-Process -FilePath $exe -WorkingDirectory $folder -ArgumentList '--settings'"
if errorlevel 1 (
    echo NabyScape Preview did not start. Contact your preview publisher.
    pause
    exit /b 1
)
