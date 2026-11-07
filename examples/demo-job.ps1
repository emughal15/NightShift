<#
  demo-job.ps1 - a pretend render for trying NightShift (and for its tests). Uses no GPU.
  Prints "Step 3/10" lines and remembers finished steps, so after a pause it carries on
  where it stopped, like a real resumable render.
  Example: powershell -File demo-job.ps1 -Name demo -Steps 10 -Seconds 3
#>
param(
    [string]$Name = 'demo',      # which demo (each name keeps its own progress)
    [int]$Steps = 10,            # how many steps the pretend render has
    [double]$Seconds = 3,        # how long each step takes
    [int]$FailAt = 0             # fail once, right after this step (0 = never), to try the retry
)
$dir = Join-Path $env:TEMP "nightshift-demo\$Name"                  # where this demo keeps its progress
New-Item -ItemType Directory -Force $dir | Out-Null                 # make that folder if needed
$log = Join-Path $dir 'demo.log'                                    # the demo's own log file
function Say($m) {                                                  # print a line and add it to the log
    $line = '{0}  {1}' -f (Get-Date -Format 'HH:mm:ss'), $m
    Write-Output $line
    Add-Content $log $line
}
Say "=== $Name : $Steps steps ==="
for ($i = 1; $i -le $Steps; $i++) {                                 # each step
    $mark = Join-Path $dir "step$i.done"                            # a file that says "this step is finished"
    if (Test-Path $mark) { Say "Step $i/$Steps already done, skipping"; continue }   # resuming: skip it
    Start-Sleep -Milliseconds ([int]($Seconds * 1000))              # pretend to work
    New-Item -ItemType File -Force $mark | Out-Null                 # mark it finished
    Say "Step $i/$Steps done"
    if ($i -eq $FailAt -and -not (Test-Path (Join-Path $dir 'failed-once'))) {   # pretend crash, only the first time
        New-Item -ItemType File -Force (Join-Path $dir 'failed-once') | Out-Null
        Say "Pretend crash after step $i (this happens once)"
        exit 1
    }
}
Say "DONE"
exit 0
