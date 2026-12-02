#Requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?$')]
    [string] $Version = '1.0.0'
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

$proPresent = Test-Path -LiteralPath (Join-Path $repo 'pro\src')

function Get-Sha256($file) {
    return (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
}

function Build-Edition($EditionName, $ProFlag) {
    Write-Host "Building $EditionName edition..." -ForegroundColor Cyan
    $work = Join-Path $dist ('.publish-' + $EditionName.ToLower() + '-' + [guid]::NewGuid().ToString('N'))
    $stage = Join-Path $work 'NightShift-Portable'
    $zipName = "NightShift-Portable-$EditionName-$Version.zip"
    $zipStage = Join-Path $work $zipName

    try {
        New-Item -ItemType Directory -Path $work | Out-Null

        # All MSBuild intermediates and outputs are isolated
        $publishArgs = @('publish', (Join-Path $repo 'NightShift.csproj'), '-c', 'Release', '-r', 'win-x64',
            '--self-contained', 'true', '--artifacts-path', (Join-Path $work 'dotnet'), '--output', $stage,
            '-p:NightShiftPortable=true', '-p:NightShiftOwner=false', '-p:DebugType=None', '-p:DebugSymbols=false',
            '-p:SatelliteResourceLanguages=en', "-p:Version=$Version")
        # Say the edition every time: with pro\ checked out, a build left to default turns Pro on.
        $publishArgs += if ($ProFlag) { '-p:NightShiftPro=true' } else { '-p:NightShiftPro=false' }
        dotnet @publishArgs | Out-Null
        # The auto-updater beside NightShift.exe: without it no copy from this zip could ever update.
        dotnet publish (Join-Path $repo 'NightShift.Updater.csproj') -c Release --artifacts-path (Join-Path $work 'dotnet-updater') `
            --output $stage -p:DebugType=None -p:DebugSymbols=false "-p:Version=$Version" | Out-Null
        if (-not (Test-Path -LiteralPath (Join-Path $stage 'NightShift.Updater.exe'))) { throw 'The updater was not published.' }

        # The portable runtimes (Python, Node, FFmpeg) and Clipper's scripts come from package.ps1's build.
        $existingStage = Join-Path $dist 'NightShift-Portable'
        if (-not (Test-Path -LiteralPath (Join-Path $existingStage 'python\python.exe'))) {
            throw "Run package.ps1 first: $existingStage has no bundled Python, and a zip without it can't clip."
        }
        & {
            $folders = @('python', 'ffmpeg', 'node', 'LICENSES', 'tools')
            if ($ProFlag) { $folders += 'docs' }                          # the Pro setup guides
            foreach ($folder in $folders) {
                $src = Join-Path $existingStage $folder
                $dst = Join-Path $stage $folder
                if (Test-Path -LiteralPath $src) {
                    if (Test-Path -LiteralPath $dst) { Remove-Item -LiteralPath $dst -Recurse -Force }
                    Copy-Item -LiteralPath $src -Destination $dst -Recurse
                }
            }
            # Copy nightshift.json and other root files
            foreach ($file in @('nightshift.json', 'README.txt', 'EULA.txt', 'Third-party.txt')) {
                $src = Join-Path $existingStage $file
                $dst = Join-Path $stage $file
                if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $dst -Force }
            }
            if (-not $ProFlag) {
                # package.ps1 adds the Pro scripts and guides when pro\ is checked out: the free zip leaves them out.
                foreach ($proFile in @('tools\clipper\livewatch.py', 'tools\clipper\topclips.py', 'tools\clipper\metapost.py', 'tools\clipper\autopost.py',
                                       'tools\meta_reels', 'docs')) {
                    $path = Join-Path $stage $proFile
                    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
                }
            }
        }

        # Create the zip
        [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipStage, [IO.Compression.CompressionLevel]::Optimal, $true)
        $zipPath = Join-Path $dist $zipName
        [IO.File]::Move($zipStage, $zipPath, $true)

        $sha256 = Get-Sha256 $zipPath
        $size = (Get-Item -LiteralPath $zipPath).Length
        Write-Host "${EditionName}: $zipName ($([math]::Round($size/1MB, 1)) MiB) SHA256: $sha256"

        return @{
            Name = $EditionName
            ZipPath = $zipPath
            Sha256 = $sha256
            Size = $size
        }
    }
    finally {
        if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
    }
}

# Build free edition (always)
$free = Build-Edition "Free" $false

# Build Pro edition if pro\ is present
$pro = $null
if ($proPresent) {
    $pro = Build-Edition "Pro" $true
} else {
    Write-Warning "Pro edition skipped: no pro\src folder found. Run from a checkout with Pro sources to build Pro."
}

# Generate update.json
$manifest = @{
    version = $Version
    notes   = "See GitHub release notes for changes."
    free    = @{ url = "https://github.com/emughal15/NightShift/releases/download/v$Version/$($free.ZipPath | Split-Path -Leaf)"; sha256 = $free.Sha256 }
}
if ($pro) {
    # Pro hosted in a public releases-only repo (e.g., NightShift-Pro-Releases)
    # Buyers must be able to download from this URL
    $manifest.pro = @{ url = "https://github.com/emughal15/NightShift-Pro-Releases/releases/download/v$Version/$($pro.ZipPath | Split-Path -Leaf)"; sha256 = $pro.Sha256 }
} else {
    # Pro URL placeholder - user must host Pro zip in a public releases repo
    $manifest.pro = @{ url = "https://github.com/emughal15/NightShift-Pro-Releases/releases/download/v$Version/NightShift-Portable-Pro-$Version.zip"; sha256 = "PLACEHOLDER_REPLACE_WITH_PRO_SHA256" }
}

$manifestJson = $manifest | ConvertTo-Json -Depth 5
$manifestPath = Join-Path $dist "update.json"
$manifestJson | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Host "Generated $manifestPath" -ForegroundColor Green

# Print gh release create commands
Write-Host "`n=== gh release create commands ===" -ForegroundColor Yellow
$assets = @($free.ZipPath)
if ($pro) { $assets += $pro.ZipPath }
$assets += $manifestPath

$assetArgs = $assets | ForEach-Object { '"' + $_ + '"' }
Write-Host "gh release create v$Version $($assetArgs -join ' ') --title 'NightShift $Version' --notes-file - <<'EOF'"
Write-Host "See https://github.com/emughal15/NightShift/releases/tag/v$Version for changes."
Write-Host "EOF"

if (-not $proPresent) {
    Write-Host "`nNOTE: Pro edition was not built. You must:" -ForegroundColor Yellow
    Write-Host "  1. Build Pro edition from a checkout with pro\src present"
    Write-Host "  2. Host the Pro zip in a public releases-only repo (e.g. NightShift-Pro-Releases)"
    Write-Host "  3. Update the 'pro.url' and 'pro.sha256' in update.json before releasing"
    Write-Host "  4. The free edition will be in the public NightShift repo releases"
    Write-Host "`nTODO: Create NightShift-Pro-Releases repo and push Pro zips there for buyers to download"
}