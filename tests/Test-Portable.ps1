#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $PackagedFolder = (Join-Path $PSScriptRoot '..\dist\NightShift-Portable')
)

$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $PackagedFolder).Path
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
$copy = Join-Path $temp ('Night Shift Test ' + [guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetDirectoryName($copy) -ne $temp) { throw 'Invalid temporary test path.' }

try {
    Copy-Item -LiteralPath $source -Destination $copy -Recurse
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $copy 'NightShift.exe'))
    $start.Arguments = '--self-check'
    $start.WorkingDirectory = $copy
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8

    # Keep Windows utilities available. Clear environment settings that can redirect bundled tooling.
    foreach ($name in @($start.Environment.Keys)) {
        if ($name -match '^(PYTHON|DOTNET_|NODE_|FFMPEG|HF_|HUGGINGFACE_)') {
            $start.Environment.Remove($name) | Out-Null
        }
    }
    $start.Environment['PATH'] = Join-Path $env:SystemRoot 'System32'
    $start.Environment['HF_HUB_OFFLINE'] = '1'
    $start.Environment['TEMP'] = $copy
    $start.Environment['TMP'] = $copy

    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(600000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw 'The portable self-check timed out.'
        }
        $stdout = $output.GetAwaiter().GetResult()
        $stderr = $errors.GetAwaiter().GetResult()
        if ($stdout) { Write-Host $stdout.TrimEnd() }
        if ($stderr) { Write-Host $stderr.TrimEnd() }
        if ($process.ExitCode -ne 0 -or $stdout -notmatch 'PORTABLE SELF-CHECK: OK') {
            throw "Portable self-check failed with exit code $($process.ExitCode)."
        }
    } finally {
        $process.Dispose()
    }
} finally {
    if (Test-Path -LiteralPath $copy) { Remove-Item -LiteralPath $copy -Recurse -Force }
}
