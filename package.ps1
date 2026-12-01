#Requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string] $Version = '1.0.0',
    [string] $BuildPython,
    [string[]] $OwnerEmail
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest

$repo = $PSScriptRoot
$inputs = Join-Path $repo 'tools\portable'
$dist = Join-Path $repo 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
if ((Get-Item -LiteralPath $dist).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'dist must be a directory in this checkout.'
}
$work = Join-Path $dist ('.package-' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'NightShift-Portable'
$destination = Join-Path $dist 'NightShift-Portable'
$zipName = "NightShift-Portable-$Version.zip"
$preserveWork = $false

function Get-ReleaseFile($Url, $File, $Sha256) {
    Write-Host "Downloading $Url"
    try {
        Invoke-WebRequest -Uri $Url -OutFile $File -TimeoutSec 180
    } catch {
        throw "Could not download $Url. $($_.Exception.Message)"
    }
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Sha256) {
        throw "SHA-256 verification failed for $Url."
    }
}

$packLock = [IO.FileStream]::new((Join-Path $dist '.package.lock'), [IO.FileMode]::OpenOrCreate,
    [IO.FileAccess]::ReadWrite, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
try {
    New-Item -ItemType Directory -Path $work | Out-Null
    $pythonVersion = '3.13.17'
    $pythonArchive = Join-Path $work 'python.zip'
    $pythonHash = '9e35319bffedab8b36ad44d8f377cb4f1733bcec257a0b6d04d94f01486ddb38'
    Get-ReleaseFile "https://www.python.org/ftp/python/$pythonVersion/python-$pythonVersion-embed-amd64.zip" $pythonArchive $pythonHash

    if (!$BuildPython) {
        $BuildPython = & py -3.13 -c 'import sys; print(sys.executable)'
    }
    & $BuildPython -c 'import struct,sys; sys.exit(0 if sys.version_info[:2] == (3,13) and struct.calcsize("P") == 8 else "Use 64-bit Python 3.13 for the build.")'
    $crt = if ($env:VCToolsRedistDir) {
        Get-ChildItem -LiteralPath (Join-Path $env:VCToolsRedistDir 'x64') -Directory -Filter 'Microsoft.VC*.CRT' |
            Select-Object -First 1
    }
    if (!$crt) {
        throw 'Open Visual Studio x64 Developer PowerShell with the Desktop development with C++ workload and run package.ps1 there.'
    }
    $envRoot = Join-Path $work 'build-python'
    & $BuildPython -m venv $envRoot
    $buildExe = Join-Path $envRoot 'Scripts\python.exe'

    $ffmpegRepo = 'FFmpeg-Builds/FFmpeg-Builds'
    $ffmpegTag = 'latest'
    $ghHeaders = @{ 'User-Agent' = 'NightShift-packager'; Accept = 'application/vnd.github+json' }
    $release = Invoke-RestMethod "https://api.github.com/repos/$ffmpegRepo/releases/tags/$ffmpegTag" -Headers $ghHeaders -TimeoutSec 30
    $asset = $release.assets | Where-Object name -EQ 'ffmpeg-n8.1-latest-win64-lgpl-shared-8.1.zip'
    if (!$asset -or $asset.digest -notmatch '^sha256:[a-fA-F0-9]{64}$') {
        throw 'The FFmpeg 8.1 win-x64 LGPL shared build or its GitHub checksum is missing.'
    }
    $recipeRelease = Invoke-RestMethod "https://api.github.com/repos/$ffmpegRepo/commits/$ffmpegTag" -Headers $ghHeaders -TimeoutSec 30
    if ($recipeRelease.sha -notmatch '^[0-9a-f]{40}$') { throw 'Could not resolve the FFmpeg build recipe commit.' }
    $ffmpegHash = $asset.digest.Substring(7)
    $ffmpegArchive = Join-Path $work 'ffmpeg.zip'
    Get-ReleaseFile $asset.browser_download_url $ffmpegArchive $ffmpegHash
    $sdkParent = Join-Path $work 'ffmpeg-sdk'
    Expand-Archive -LiteralPath $ffmpegArchive -DestinationPath $sdkParent
    $ffmpegSdk = (Get-ChildItem -LiteralPath $sdkParent -Directory |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'include\libavcodec\avcodec.h') }).FullName
    if (!$ffmpegSdk) { throw 'The FFmpeg shared release did not contain its development headers.' }

    $nodeVersion = '22.22.3'
    $nodeAsset = "node-v$nodeVersion-win-x64"
    $nodeArchive = Join-Path $work 'node.zip'
    $nodeHash = '6c8d54f635feff4df76c2ca80f45332eb2ff57d25226edce36592e51a177ee33'
    Get-ReleaseFile "https://nodejs.org/dist/v$nodeVersion/$nodeAsset.zip" $nodeArchive $nodeHash
    Expand-Archive -LiteralPath $nodeArchive -DestinationPath $work

    # All MSBuild intermediates and outputs are isolated from the existing app.
    $publishArgs = @('publish', (Join-Path $repo 'NightShift.csproj'), '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'true', '--artifacts-path', (Join-Path $work 'dotnet'), '--output', $stage,
        '-p:NightShiftPortable=true', '-p:NightShiftOwner=false', '-p:DebugType=None', '-p:DebugSymbols=false',
        '-p:SatelliteResourceLanguages=en', "-p:Version=$Version")
    dotnet @publishArgs
    # The auto-updater: one self-contained exe beside NightShift.exe (the app copies it to temp before running it)
    $updaterArgs = @('publish', (Join-Path $repo 'NightShift.Updater.csproj'), '-c', 'Release',
        '--artifacts-path', (Join-Path $work 'dotnet-updater'), '--output', $stage,
        '-p:DebugType=None', '-p:DebugSymbols=false', "-p:Version=$Version")
    dotnet @updaterArgs

    $pythonDir = Join-Path $stage 'python'
    Expand-Archive -LiteralPath $pythonArchive -DestinationPath $pythonDir
    $python = Join-Path $pythonDir 'python.exe'
    $site = Join-Path $pythonDir 'Lib\site-packages'
    New-Item -ItemType Directory -Path $site | Out-Null
    @('python313.zip', '.', 'Lib\site-packages', '..\tools\clipper', 'import site') |
        Set-Content -LiteralPath (Join-Path $pythonDir 'python313._pth') -Encoding ascii
    Copy-Item -LiteralPath (Join-Path $inputs 'sitecustomize.py') -Destination $site

    $ffmpegDir = Join-Path $stage 'ffmpeg'
    $nodeDir = Join-Path $stage 'node'
    $licenses = Join-Path $stage 'LICENSES'
    $ffmpegNotices = Join-Path $licenses 'FFmpeg'
    $scripts = Join-Path $stage 'tools\clipper'
    New-Item -ItemType Directory -Path $ffmpegDir, $nodeDir, $licenses, $ffmpegNotices, $scripts | Out-Null
    foreach ($tool in @('ffmpeg.exe', 'ffprobe.exe')) {
        Copy-Item -LiteralPath (Join-Path $ffmpegSdk "bin\$tool") -Destination $ffmpegDir
    }
    Get-ChildItem -LiteralPath (Join-Path $ffmpegSdk 'bin') -Filter '*.dll' -File |
        Copy-Item -Destination $ffmpegDir
    $ffmpeg = Join-Path $ffmpegDir 'ffmpeg.exe'
    $ffmpegLicense = & $ffmpeg -hide_banner -L | Out-String
    $ffmpegVersion = & $ffmpeg -version | Out-String
    if ($ffmpegLicense -notmatch 'Lesser General Public License' -or $ffmpegVersion -match '--enable-(gpl|nonfree)\b') {
        throw 'FFmpeg did not identify itself as an LGPL build.'
    }
    if ($ffmpegVersion -notmatch '(?m)^ffmpeg version n8\.1[^ \r\n]*-g([0-9a-f]{7,40})\b') {
        throw 'Could not read the exact commit from the FFmpeg 8.1 build version.'
    }
    $shortCommit = $Matches[1]
    $ffmpegVersion | Set-Content -LiteralPath (Join-Path $ffmpegNotices 'build.txt')
    Get-ChildItem -LiteralPath $ffmpegSdk -File | Where-Object Name -Match '^(COPYING|LICENSE|NOTICE)' |
        Copy-Item -Destination $ffmpegNotices
    $ffmpegCommit = (Invoke-RestMethod "https://api.github.com/repos/FFmpeg/FFmpeg/commits/$shortCommit" -Headers $ghHeaders -TimeoutSec 30).sha
    if ($ffmpegCommit -notmatch '^[0-9a-f]{40}$' -or !$ffmpegCommit.StartsWith($shortCommit)) {
        throw 'Could not resolve the exact FFmpeg source commit.'
    }
    $ffmpegSource = "https://codeload.github.com/FFmpeg/FFmpeg/tar.gz/$ffmpegCommit"
    $recipes = "https://codeload.github.com/$ffmpegRepo/tar.gz/$($recipeRelease.sha)"
    Invoke-WebRequest -Uri $ffmpegSource -OutFile (Join-Path $ffmpegNotices 'ffmpeg-source.tar.gz') -TimeoutSec 180
    Invoke-WebRequest -Uri $recipes -OutFile (Join-Path $ffmpegNotices 'build-recipes.tar.gz') -TimeoutSec 180
    foreach ($license in @('COPYING.LGPLv2.1', 'COPYING.LGPLv3')) {
        $licenseUrl = "https://raw.githubusercontent.com/FFmpeg/FFmpeg/$ffmpegCommit/$license"
        Invoke-WebRequest -Uri $licenseUrl -OutFile (Join-Path $ffmpegNotices $license) -TimeoutSec 30
        Copy-Item -LiteralPath (Join-Path $ffmpegNotices $license) -Destination $ffmpegDir
    }
    @("FFmpeg source: $ffmpegSource", "Build recipes: $recipes", "Binary SHA-256: $ffmpegHash") |
        Set-Content -LiteralPath (Join-Path $ffmpegNotices 'sources.txt')

    $nodeRoot = Join-Path $work $nodeAsset
    Copy-Item -LiteralPath (Join-Path $nodeRoot 'node.exe') -Destination $nodeDir
    Copy-Item -LiteralPath (Join-Path $nodeRoot 'LICENSE') -Destination (Join-Path $licenses 'Node.js.txt')
    Copy-Item -LiteralPath (Join-Path $pythonDir 'LICENSE.txt') -Destination (Join-Path $licenses 'Python.txt')
    $crtFiles = Get-ChildItem -LiteralPath $crt.FullName -File | Where-Object Name -Match '^(msvcp140.*|vcruntime140.*|concrt140)\.dll$'
    if (!$crtFiles) { throw 'The Microsoft Visual C++ app-local redistributables were not found.' }
    $crtFiles | Copy-Item -Destination $pythonDir -Force
    $crtFiles | Copy-Item -Destination $stage -Force
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination (Join-Path $licenses 'NightShift.txt')

    Copy-Item -LiteralPath (Join-Path $repo 'tools\clipper\clipper.py') -Destination $scripts
    Copy-Item -LiteralPath (Join-Path $repo 'tools\clipper\face_detection_yunet_2023mar.onnx') -Destination $scripts  # facecam auto-detect
    $proScripts = Join-Path $repo 'pro\tools\clipper'                  # NightShift Pro, when its checkout is in .\pro
    if (Test-Path -LiteralPath (Join-Path $repo 'pro\src')) {
        foreach ($file in @('livewatch.py', 'metapost.py', 'autopost.py')) {
            Copy-Item -LiteralPath (Join-Path $proScripts $file) -Destination $scripts
        }
        # The Pro setup guides the README points to: Reels, then YouTube Shorts and TikTok drafts
        $reelsGuide = New-Item -ItemType Directory -Force -Path (Join-Path $stage 'tools\meta_reels')
        Copy-Item -LiteralPath (Join-Path $repo 'pro\tools\meta_reels\SETUP.md') -Destination $reelsGuide
        $proDocs = New-Item -ItemType Directory -Force -Path (Join-Path $stage 'docs')
        Copy-Item -LiteralPath (Join-Path $repo 'pro\docs\autopost-setup.md') -Destination $proDocs
    }
    Copy-Item -LiteralPath (Join-Path $inputs 'default-config.json') -Destination (Join-Path $stage 'nightshift.json')
    foreach ($file in @('README.txt', 'EULA.txt')) {
        Copy-Item -LiteralPath (Join-Path $inputs $file) -Destination $stage
    }
    Copy-Item -LiteralPath (Join-Path $inputs 'Third-party.txt') -Destination $licenses
    $dotnetRoot = Split-Path -Parent (Get-Command dotnet -CommandType Application).Source
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'LICENSE.txt') -Destination (Join-Path $licenses 'dotnet.txt')
    Copy-Item -LiteralPath (Join-Path $dotnetRoot 'ThirdPartyNotices.txt') -Destination (Join-Path $licenses 'dotnet-third-party.txt')

    # Link the pinned PyAV version to the LGPL DLLs instead of shipping the GPL DLLs in the public wheel.
    $pins = Join-Path $inputs 'requirements.lock'
    $avVersion = ((Get-Content -LiteralPath $pins | Where-Object { $_ -match '^av==' }) -split '==')[1]
    $avSdist = (Invoke-RestMethod "https://pypi.org/pypi/av/$avVersion/json" -TimeoutSec 30).urls |
        Where-Object packagetype -EQ 'sdist'
    $avArchive = Join-Path $work "av-$avVersion.tar.gz"
    Get-ReleaseFile $avSdist.url $avArchive $avSdist.digests.sha256
    tar.exe -xf $avArchive -C $work
    $avSource = Join-Path $work "av-$avVersion"
    $wheelDir = Join-Path $work 'wheels'
    New-Item -ItemType Directory -Path $wheelDir | Out-Null
    $readBuildRequirements = 'import sys,tomllib; print(*tomllib.load(open(sys.argv[1],"rb"))["build-system"]["requires"],sep="\n")'
    $buildRequirements = & $buildExe -c $readBuildRequirements (Join-Path $avSource 'pyproject.toml')
    & $buildExe -m pip --isolated install @buildRequirements wheel

    $libraryDir = Join-Path $ffmpegSdk 'lib'
    foreach ($library in @('avcodec', 'avdevice', 'avfilter', 'avformat', 'avutil', 'swresample', 'swscale')) {
        $importLib = Join-Path $libraryDir "$library.lib"
        if (Test-Path -LiteralPath $importLib) { continue }
        $definition = Get-ChildItem -LiteralPath $libraryDir -Filter "$library-*.def" -File | Select-Object -First 1
        $definitionPath = if ($definition) { $definition.FullName } else {
            $dll = Get-ChildItem -LiteralPath $ffmpegDir -Filter "$library-*.dll" -File | Select-Object -First 1
            if (!$dll) { throw "The FFmpeg bundle has no shared library for $library." }
            $exports = foreach ($line in (& dumpbin.exe /nologo /exports $dll.FullName)) {
                if ($line -match '^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]{8}\s+([A-Za-z_]\w*)\s*$') { $Matches[1] }
            }
            if (!$exports) { throw "Could not read exports from $($dll.Name)." }
            $definitionFile = Join-Path $libraryDir "$library.def"
            @("LIBRARY $($dll.Name)", 'EXPORTS') + $exports |
                Set-Content -LiteralPath $definitionFile -Encoding ascii
            $definitionFile
        }
        & lib.exe /nologo "/def:$definitionPath" /machine:x64 "/out:$importLib"
    }
    Push-Location -LiteralPath $avSource
    try {
        & $buildExe setup.py "--ffmpeg-dir=$ffmpegSdk" bdist_wheel --dist-dir $wheelDir
    } finally {
        Pop-Location
    }
    $avWheels = @(Get-ChildItem -LiteralPath $wheelDir -Filter 'av-*.whl' -File)
    if ($avWheels.Count -ne 1) { throw 'PyAV build did not produce exactly one wheel.' }
    # Install from the wheel directory so pip does not record an absolute PyAV source path.
    $downloadPins = Join-Path $work 'download-requirements.txt'
    Get-Content -LiteralPath $pins | Where-Object { $_ -notmatch '^av==' } |
        Set-Content -LiteralPath $downloadPins -Encoding ascii
    & $buildExe -m pip --isolated download --only-binary=:all: --no-deps --dest $wheelDir -r $downloadPins
    & $buildExe -m pip --isolated install --no-index --find-links $wheelDir --only-binary=:all: --no-compile --target $site -r $pins
    foreach ($launchers in @('Scripts', 'bin')) {
        $launcherDir = Join-Path $site $launchers
        if ((Test-Path -LiteralPath $launcherDir) -and [IO.Path]::GetDirectoryName($launcherDir) -eq $site) {
            # pip-generated launchers contain the build interpreter's absolute path.
            Remove-Item -LiteralPath $launcherDir -Recurse -Force
        }
    }
    $audit = Join-Path $inputs 'audit_package.py'
    & $python -B $audit notices $stage $pins

    $gitEmail = & git -C $repo config --default '' --get user.email
    $emails = @($OwnerEmail) + @($gitEmail) | Where-Object { $_ } | Select-Object -Unique
    & $buildExe -B $audit audit $stage $repo $env:USERPROFILE @emails
    & (Join-Path $repo 'tests\Test-Portable.ps1') -PackagedFolder $stage
    & $buildExe -B $audit audit $stage $repo $env:USERPROFILE @emails

    $zipStage = Join-Path $work $zipName
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipStage, [IO.Compression.CompressionLevel]::Optimal, $true)
    $zipPath = Join-Path $dist $zipName
    $previous = Join-Path $work 'previous'
    if (Test-Path -LiteralPath $destination) {
        & $buildExe -B $audit audit $destination $repo $env:USERPROFILE @emails
        [IO.Directory]::Move($destination, $previous)
    }
    try {
        [IO.Directory]::Move($stage, $destination)
        [IO.File]::Move($zipStage, $zipPath, $true)
    } catch {
        $preserveWork = $true
        if (Test-Path -LiteralPath $destination) { [IO.Directory]::Move($destination, $stage) }
        if (Test-Path -LiteralPath $previous) { [IO.Directory]::Move($previous, $destination) }
        $preserveWork = $false
        throw
    }
    $size = (Get-ChildItem -LiteralPath $destination -Recurse -Force -File | Measure-Object Length -Sum).Sum
    'Folder: {0} ({1:N1} MiB)' -f $destination, ($size / 1MB)
    'ZIP:    {0} ({1:N1} MiB)' -f $zipPath, ((Get-Item -LiteralPath $zipPath).Length / 1MB)
} finally {
    try {
        if (!$preserveWork -and (Test-Path -LiteralPath $work) -and [IO.Path]::GetDirectoryName($work) -eq $dist) {
            Remove-Item -LiteralPath $work -Recurse -Force
        }
    } finally {
        $packLock.Dispose()
    }
}
