@echo off
setlocal
if "%~2"=="" (
    echo Usage: "%~nx0" FULL_COMMIT PATH_TO_TESTED_PREVIEW_EXE
    exit /b 1
)
set "NABY_PREVIEW_ROOT=%~dp0"
set "NABY_PREVIEW_COMMIT=%~1"
set "NABY_PREVIEW_ARTIFACT=%~f2"
powershell.exe -NoProfile -Command "$ErrorActionPreference='Stop'; $root=$env:NABY_PREVIEW_ROOT; $id=$env:NABY_PREVIEW_COMMIT; $source=$env:NABY_PREVIEW_ARTIFACT; if($id -cnotmatch '\A[0-9a-f]{40}\z'){throw 'Supply an exact, full commit SHA.'}; $info=(Get-Item -LiteralPath $source).VersionInfo; if($info.ProductName -cne 'NabyScape Preview'){throw 'Refusing a non-preview executable.'}; $releases=Join-Path $root 'releases'; [IO.Directory]::CreateDirectory($releases)|Out-Null; $target=Join-Path $releases $id; $staging=Join-Path $releases ('.staging-'+[guid]::NewGuid()); if(Test-Path -LiteralPath $target){throw 'That commit is already staged. Publish a new commit or use rollback.'}; [IO.Directory]::CreateDirectory($staging)|Out-Null; try { $exe=Join-Path $staging 'NabyScape.exe'; [IO.File]::Copy($source,$exe); $sha=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash; if($sha -cne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash){throw 'Copied executable did not verify.'}; @{commit=$id; version=$info.FileVersion; sha256=$sha; publishedUtc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $staging 'release.json') -Encoding ASCII; [IO.Directory]::Move($staging,$target); $next=Join-Path $root ('current-'+[guid]::NewGuid()+'.tmp'); $current=Join-Path $root 'current.txt'; $previous=Join-Path $root 'previous.txt'; try {[IO.File]::WriteAllText($next,$id); if([IO.File]::Exists($current)){[IO.File]::Replace($next,$current,$previous)}else{[IO.File]::Move($next,$current)}}finally{if([IO.File]::Exists($next)){[IO.File]::Delete($next)}}; Write-Output ('Published '+$id+' ('+$info.FileVersion+')') } finally {if([IO.Directory]::Exists($staging)){[IO.Directory]::Delete($staging,$true)}}"
exit /b %errorlevel%
