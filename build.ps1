# Builds bin\Release\NightShift.exe using the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
if (-not (Test-Path (Join-Path $PSScriptRoot 'NightShift.ico'))) {
    & (Join-Path $PSScriptRoot 'tools\make-icon.ps1')
}
dotnet build (Join-Path $PSScriptRoot 'NightShift.csproj') --configuration Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit code $LASTEXITCODE)." }
"Built: $(Join-Path $PSScriptRoot 'bin\Release\NightShift.exe')"
