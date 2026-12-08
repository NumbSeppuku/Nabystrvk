# Local NabyScape Preview (Windows)

On Tarek, open `C:\Projects\NabyScape-preview\Launch NabyScape Preview.cmd`. This opens the separately labeled preview settings. The regular app can stay open. To switch to a newly published build, right-click **NabyScape Preview** in the tray and quit that copy, then open the launcher again. Double-clicking again while a preview is running opens that same instance.

Preview uses `%LOCALAPPDATA%\NabyScape-Preview` and doesn't import settings, calendars or credentials from the regular app. Any keys you deliberately enter in Preview are in memory until you quit. Windows startup, global hotkeys (including Quick Answer and screen drawing), automatic updates, clipboard history, download watching, external notifications and automatic assistant startup are not available. This is an app-level separation, not a Windows sandbox: manual media, system and file actions still act on this PC. Never use it to run untrusted source.

## Publish

1. Use a clean, isolated worktree pinned to the requested full commit, not `C:\Projects\NabyScape`. Confirm `git rev-parse HEAD`, `git status --short` and the ref's provenance. The commit must already contain this preview support. If it doesn't, don't publish an ordinary build: prepare and disclose an explicit preview branch carrying both changes and use its exact commit. Do not merge into the live branch, install from this build, or register browser extensions to make a preview work.
2. Build into a new scratch directory (outside the live checkout), e.g. from PowerShell on Tarek:

   ```powershell
   dotnet publish src/NabyScape/NabyScape.csproj -c Release -r win-x64 --self-contained true -p:NabyScapeLocalPreview=true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o C:\path\to\fresh\output
   ```

3. Check the output's Windows Product Name is `NabyScape Preview` **before** running it. Run `NabyScape.exe --self-test --report <local-report-path>` (wait and check the exit code); test the requested behavior using preview-only data. Quit only the preview and check that the installed process is unaffected. Keep local diagnostic reports out of Git/Drive.
4. Copy the two `.cmd` files next to each other to `C:\Projects\NabyScape-preview` on first setup. Run `Publish NabyScape Preview.cmd <full-commit-SHA> <absolute-path-to-tested-NabyScape.exe>` from that folder. It stages and verifies a versioned release (commit, version and SHA-256), then atomically replaces `current.txt`. It doesn't start or stop either app. If replacement fails after staging, verify the staged release before selecting it manually; don't overwrite that release.
5. Tell the user what's ready and what was tested. If Preview was already open, they need to quit Preview and relaunch once; the regular app stays open.

## Rollback or remove

Quit Preview only. In PowerShell, from the preview folder, select the previous release by atomically swapping the pointer:

```powershell
$root = (Get-Location).Path
$current = Join-Path $root 'current.txt'
$previous = Join-Path $root 'previous.txt'
$id = [IO.File]::ReadAllText($previous).Trim()
if ($id -cnotmatch '\A[0-9a-f]{40}\z' -or !(Test-Path -LiteralPath (Join-Path $root "releases\$id\release.json"))) { throw 'No previous preview is staged.' }
$temp = Join-Path $root ('rollback-'+[guid]::NewGuid()+'.tmp')
try { [IO.File]::WriteAllText($temp,$id); [IO.File]::Replace($temp,$current,$previous) } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
```

The launcher rechecks the selected executable and hash. Rollback switches only the executable, not Preview settings. To remove Preview completely, quit it, remove its launcher/shortcut, delete `C:\Projects\NabyScape-preview` and optionally delete `%LOCALAPPDATA%\NabyScape-Preview`. Leave the live checkout, install and profile alone.
