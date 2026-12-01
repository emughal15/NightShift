#Requires -Version 7.4
# Full local dry run of the auto-updater: 1.0.0 updates to 1.0.1, then a failed update rolls back.
# Builds everything from -Source into -Root. Never point either at your live NightShift folder.
#   pwsh -File test-update-dryrun.ps1 -Source D:\some-copy-of-the-repo -Root D:\some-empty-test-folder
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $Root
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$Source = (Resolve-Path -LiteralPath $Source).Path
New-Item -ItemType Directory -Path $Root -Force | Out-Null
$Root = (Resolve-Path -LiteralPath $Root).Path
if ($Root -like '*\bin\Release*') { throw "Refusing to run inside a bin\Release folder: $Root" }

$script:failures = 0
function Check($name, [bool] $ok) {
    if ($ok) { Write-Host "PASS: $name" -ForegroundColor Green }
    else { Write-Host "FAIL: $name" -ForegroundColor Red; $script:failures++ }
}
function Text($path) { if (Test-Path -LiteralPath $path) { [IO.File]::ReadAllText($path).Trim() } }
# Stops only NightShift processes started from inside $folder, by PID
function Stop-NightShiftIn($folder) {
    Get-Process NightShift -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($folder + '\', [StringComparison]::OrdinalIgnoreCase) } |
        ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(10000) | Out-Null }
}

# --- Build the app and the updater from the source copy ---
$build = Join-Path $Root 'build'
$appBuild = Join-Path $build 'app'
$updBuild = Join-Path $build 'updater'
if (Test-Path $build) { Remove-Item -LiteralPath $build -Recurse -Force }
dotnet publish (Join-Path $Source 'NightShift.csproj') -c Release -r win-x64 --self-contained true -o $appBuild `
    --artifacts-path (Join-Path $build 'obj-app') -p:NightShiftOwner=false -p:DebugType=None -p:SatelliteResourceLanguages=en --nologo -v q
if ($LASTEXITCODE) { throw 'App publish failed.' }
dotnet publish (Join-Path $Source 'NightShift.Updater.csproj') -c Release -o $updBuild `
    --artifacts-path (Join-Path $build 'obj-upd') -p:DebugType=None --nologo -v q
if ($LASTEXITCODE) { throw 'Updater publish failed.' }
$updaterExe = Join-Path $updBuild 'NightShift.Updater.exe'

# --- A 1.0.0 app folder with user data, an older previous\ and app files that 1.0.1 replaces ---
function New-AppFolder($folder) {
    if (Test-Path $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    Copy-Item -LiteralPath $appBuild -Destination $folder -Recurse
    Copy-Item -LiteralPath $updaterExe -Destination $folder
    $files = @{
        'version.txt'                      = '1.0.0'
        'appsettings.json'                 = 'old config'
        'nightshift.json'                  = '{ "Jobs": [], "CheckForUpdates": false }'
        'metapost.json'                    = '{ "accounts": [] }'
        'clips\myclip.mp4'                 = 'clip data'
        'to-upload\upload.mp4'             = 'upload data'
        'to-reels\reel.mp4'                = 'reel data'
        'to-shorts\short.mp4'              = 'short data'
        'to-tiktok\tiktok.mp4'             = 'tiktok data'
        'youtube.json'                     = '{ "refresh_token": "y" }'
        'tiktok.json'                      = '{ "refresh_token": "t" }'
        'logs\nightshift-events.log'       = 'log data'
        'tools\clipper\clipper.py'         = 'clipper 1.0.0'
        'tools\clipper\.venv\pyvenv.cfg'   = 'venv data'
        'models\whisper\small\model.bin'   = 'whisper model'
        'python\stale-1.0.0-only.txt'      = 'stale'
        'previous\version.txt'             = '0.9.0'
    }
    foreach ($k in $files.Keys) {
        $p = Join-Path $folder $k
        New-Item -ItemType Directory -Path (Split-Path $p) -Force | Out-Null
        Set-Content -LiteralPath $p -Value $files[$k] -NoNewline
    }
}

# --- The 1.0.1 update zip (files at the zip root, inside one folder like CreateFromDirectory makes) ---
$zipContent = Join-Path $Root 'update-1.0.1'
if (Test-Path $zipContent) { Remove-Item -LiteralPath $zipContent -Recurse -Force }
Copy-Item -LiteralPath $appBuild -Destination $zipContent -Recurse
Copy-Item -LiteralPath $updaterExe -Destination $zipContent
Set-Content (Join-Path $zipContent 'version.txt') '1.0.1' -NoNewline
Set-Content (Join-Path $zipContent 'appsettings.json') 'new config' -NoNewline
New-Item -ItemType Directory (Join-Path $zipContent 'tools\clipper'), (Join-Path $zipContent 'python') -Force | Out-Null
Set-Content (Join-Path $zipContent 'tools\clipper\clipper.py') 'clipper 1.0.1' -NoNewline
Set-Content (Join-Path $zipContent 'python\python-1.0.1.txt') 'new python' -NoNewline
$zipPath = Join-Path $Root 'update-1.0.1.zip'
if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath }
[IO.Compression.ZipFile]::CreateFromDirectory($zipContent, $zipPath, [IO.Compression.CompressionLevel]::Fastest, $true)

# Starts the updater exactly like UpdateChecker does: from a temp copy, same argument string
function Invoke-Update($appFolder, $appPid) {
    $run = Join-Path ([IO.Path]::GetTempPath()) ("NightShift-Updater-" + [guid]::NewGuid().ToString('N') + '.exe')
    Copy-Item -LiteralPath (Join-Path $appFolder 'NightShift.Updater.exe') -Destination $run
    $baseDirectory = $appFolder + '\'                     # AppContext.BaseDirectory always ends in a backslash
    $arguments = "`"$zipPath`" `"$($baseDirectory.TrimEnd('\', '/'))`" $appPid"
    # Not -Wait: that also waits for the NightShift the updater starts, which never exits on its own
    $p = Start-Process -FilePath $run -ArgumentList $arguments -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(180000)) { Stop-Process -Id $p.Id -Force; throw 'Updater did not finish in 3 minutes.' }
    Start-Sleep 1
    Remove-Item -LiteralPath $run -ErrorAction SilentlyContinue
    return $p.ExitCode
}

# A bystander: another NightShift running from a different folder. The update must leave it alone.
$bystanderFolder = Join-Path $Root 'bystander'
New-AppFolder $bystanderFolder
$bystander = Start-Process -FilePath (Join-Path $bystanderFolder 'NightShift.exe') -WorkingDirectory $bystanderFolder -PassThru

try {
    # ===== Run 1: a good update =====
    Write-Host "`n=== Run 1: 1.0.0 updates to 1.0.1 ===" -ForegroundColor Cyan
    $app = Join-Path $Root 'NightShift-app'
    New-AppFolder $app
    $running = Start-Process -FilePath (Join-Path $app 'NightShift.exe') -WorkingDirectory $app -PassThru
    Start-Sleep 3
    $code = Invoke-Update $app $running.Id
    Check 'updater exit code is 0' ($code -eq 0)
    Check 'the running 1.0.0 app was closed' $running.HasExited
    Check 'bystander NightShift in another folder still running' (-not $bystander.HasExited)
    Check 'version.txt is 1.0.1' ((Text "$app\version.txt") -eq '1.0.1')
    Check 'appsettings.json updated' ((Text "$app\appsettings.json") -eq 'new config')
    Check 'NightShift.Updater.exe replaced too' ((Get-FileHash "$app\NightShift.Updater.exe").Hash -eq (Get-FileHash $updaterExe).Hash)
    Check 'tools\clipper\clipper.py updated' ((Text "$app\tools\clipper\clipper.py") -eq 'clipper 1.0.1')
    Check 'python\ replaced (stale file gone, new file there)' (-not (Test-Path "$app\python\stale-1.0.0-only.txt") -and (Test-Path "$app\python\python-1.0.1.txt"))
    foreach ($k in 'nightshift.json', 'metapost.json', 'youtube.json', 'tiktok.json', 'clips\myclip.mp4', 'to-upload\upload.mp4',
                   'to-reels\reel.mp4', 'to-shorts\short.mp4', 'to-tiktok\tiktok.mp4',
                   'logs\nightshift-events.log', 'tools\clipper\.venv\pyvenv.cfg', 'models\whisper\small\model.bin') {
        Check "kept $k" (Test-Path "$app\$k")
    }
    Check 'nightshift.json unchanged' ((Text "$app\nightshift.json") -eq '{ "Jobs": [], "CheckForUpdates": false }')
    Check 'previous\version.txt is 1.0.0 (the old previous\ was replaced)' ((Text "$app\previous\version.txt") -eq '1.0.0')
    Check 'previous\tools\clipper\clipper.py is the 1.0.0 script' ((Text "$app\previous\tools\clipper\clipper.py") -eq 'clipper 1.0.0')
    Check 'previous\ has no .venv, models, user data or previous\' (
        -not (Test-Path "$app\previous\tools\clipper\.venv") -and -not (Test-Path "$app\previous\models") -and
        -not (Test-Path "$app\previous\clips") -and -not (Test-Path "$app\previous\nightshift.json") -and
        -not (Test-Path "$app\previous\tiktok.json") -and -not (Test-Path "$app\previous\to-shorts") -and
        -not (Test-Path "$app\previous\previous"))
    Check 'updated NightShift was started' ($null -ne (Get-Process NightShift -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" }))
    Stop-NightShiftIn $app

    # ===== Run 2: an update that fails partway must roll back =====
    Write-Host "`n=== Run 2: a locked file makes the update fail, and it rolls back ===" -ForegroundColor Cyan
    $app2 = Join-Path $Root 'NightShift-rollback'
    New-AppFolder $app2
    $lock = [IO.File]::Open("$app2\version.txt", 'Open', 'Read', 'Read')     # copying over it fails
    try { $code = Invoke-Update $app2 0 } finally { $lock.Dispose() }
    Check 'updater exit code is 1' ($code -eq 1)
    Check 'appsettings.json rolled back to old config' ((Text "$app2\appsettings.json") -eq 'old config')
    Check 'version.txt still 1.0.0' ((Text "$app2\version.txt") -eq '1.0.0')
    Check 'tools\clipper\.venv kept through the rollback' ((Text "$app2\tools\clipper\.venv\pyvenv.cfg") -eq 'venv data')
    Check 'models\whisper kept through the rollback' (Test-Path "$app2\models\whisper\small\model.bin")
    Check 'nightshift.json kept through the rollback' ((Text "$app2\nightshift.json") -eq '{ "Jobs": [], "CheckForUpdates": false }')
    Check 'bystander still running' (-not $bystander.HasExited)
    Stop-NightShiftIn $app2
}
finally {
    if (-not $bystander.HasExited) { Stop-Process -Id $bystander.Id -Force }
}

if ($script:failures) { Write-Host "`n=== $($script:failures) CHECK(S) FAILED ===" -ForegroundColor Red; exit 1 }
Write-Host "`n=== ALL CHECKS PASSED ===" -ForegroundColor Green
