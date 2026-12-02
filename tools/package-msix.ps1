# Packs the staged NightShift folder into an unsigned MSIX. The Store signs it.
param(
    [string]$Stage,
    [string]$Edition,
    [string]$Version
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Stage) { $Stage = Join-Path $root "dist\NightShift-Portable" }
$Stage = (Resolve-Path $Stage).Path
if (-not (Test-Path (Join-Path $Stage "NightShift.exe"))) {
    Write-Host "No NightShift.exe in $Stage. Run publish-release.ps1 first."
    exit 1
}
function Find-MakeAppx {
    $kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path $kits) {
        $found = Get-ChildItem $kits -Recurse -Filter "makeappx.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    $cmd = Get-Command "makeappx.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}
$makeappx = Find-MakeAppx
if (-not $makeappx) {
    Write-Host "makeappx.exe was not found. Install the Windows 10 SDK (App Packaging tools), then run this again. Skipping the MSIX."
    exit 0
}
if (-not $Edition) {
    if (Test-Path (Join-Path $Stage "tools\clipper\livewatch.py")) { $Edition = "Pro" } else { $Edition = "Free" }
}
if (-not $Version) {
    $Version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $Stage "NightShift.exe")).FileVersion
    if (-not $Version) { $Version = "1.0.0.0" }
}
$parts = @($Version.Split(".") | Where-Object { $_ -ne "" })
while ($parts.Count -lt 4) { $parts += "0" }
$identityVersion = ($parts[0..3] -join ".")
$display = "NightShift"
if ($Edition -eq "Pro") { $display = "NightShift Pro" }
$configPath = Join-Path $root "msix.config.json"
if (-not (Test-Path $configPath)) { throw "Missing $configPath" }
$config = Get-Content $configPath -Raw | ConvertFrom-Json
$publisher = [string]$config.publisher
$publisherDisplay = [string]$config.publisherDisplayName
$identityName = [string]$config.identityName
if ($Edition -eq "Pro" -and $identityName -notmatch "Pro$") { $identityName = "$identityName.Pro" }
$layout = Join-Path $env:TEMP ("NightShift-msix-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $layout | Out-Null
try {
    Copy-Item -Path (Join-Path $Stage "*") -Destination $layout -Recurse -Force
    $assets = Join-Path $layout "Assets"
    New-Item -ItemType Directory -Path $assets | Out-Null
    Add-Type -AssemblyName System.Drawing
    $icoPath = Join-Path $root "NightShift.ico"
    if (-not (Test-Path $icoPath)) { $icoPath = Join-Path $Stage "NightShift.ico" }
    $source = $null
    foreach ($side in 256, 128, 48, 32, 16) {
        $stream = [IO.File]::OpenRead($icoPath)
        try {
            $icon = New-Object System.Drawing.Icon($stream, $side, $side)
            $source = $icon.ToBitmap()
            $icon.Dispose()
            break
        }
        catch { $source = $null }
        finally { $stream.Dispose() }
    }
    if (-not $source) { throw "Could not read a bitmap from $icoPath" }
    function Save-Logo([int]$w, [int]$h, [string]$name) {
        $bmp = New-Object System.Drawing.Bitmap $w, $h
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.Clear([System.Drawing.Color]::FromArgb(255, 16, 16, 20))
        $draw = $h
        if ($w -lt $draw) { $draw = $w }
        $g.DrawImage($source, [int](($w - $draw) / 2), [int](($h - $draw) / 2), $draw, $draw)
        $g.Dispose()
        $bmp.Save((Join-Path $assets $name), [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
    Save-Logo 44 44 "Square44x44Logo.png"
    Save-Logo 150 150 "Square150x150Logo.png"
    Save-Logo 310 310 "Square310x310Logo.png"
    Save-Logo 310 150 "Wide310x150Logo.png"
    Save-Logo 50 50 "StoreLogo.png"
    $manifest = @"
<?xml version="1.0" encoding="utf-8"?>
<Package
  xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
  xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
  xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
  IgnorableNamespaces="rescap">
  <Identity Name="$identityName" Publisher="$publisher" Version="$identityVersion" ProcessorArchitecture="x64" />
  <Properties>
    <DisplayName>$display</DisplayName>
    <PublisherDisplayName>$publisherDisplay</PublisherDisplayName>
    <Logo>Assets\StoreLogo.png</Logo>
  </Properties>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>
  <Resources>
    <Resource Language="en-us" />
  </Resources>
  <Applications>
    <Application Id="NightShift" Executable="NightShift.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="$display" Description="Watches streams and makes clips on your PC." BackgroundColor="transparent" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png">
        <uap:DefaultTile Wide310x150Logo="Assets\Wide310x150Logo.png" Square310x310Logo="Assets\Square310x310Logo.png" />
      </uap:VisualElements>
    </Application>
  </Applications>
  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
  </Capabilities>
</Package>
"@
    $utf8 = New-Object System.Text.UTF8Encoding $false
    [IO.File]::WriteAllText((Join-Path $layout "AppxManifest.xml"), $manifest.Trim(), $utf8)
    $outDir = Split-Path -Parent $Stage
    if (-not $outDir) { $outDir = Join-Path $root "dist" }
    $msix = Join-Path $outDir "NightShift-$Edition-$Version.msix"
    if (Test-Path $msix) { Remove-Item $msix -Force }
    & $makeappx pack /d $layout /p $msix /o
    if ($LASTEXITCODE -ne 0) { throw "makeappx failed ($LASTEXITCODE)" }
    Write-Host "Wrote $msix"
}
finally {
    if (Test-Path $layout) { Remove-Item $layout -Recurse -Force -ErrorAction SilentlyContinue }
}
