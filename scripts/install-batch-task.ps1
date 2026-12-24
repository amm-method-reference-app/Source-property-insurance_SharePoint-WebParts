# Registers (or removes) the Windows Task Scheduler entry that runs the command-line batch runner once a day.
# This is the alternative to the SharePoint timer job; use one or the other, not both (a second run is refused while the
# first is Running, but two schedulers are confusing to operate).
# NOT RUN here. schtasks.exe ships with Windows Server 2008 R2.
# Usage:
#   powershell -File scripts\install-batch-task.ps1 -BatchExe C:\PropertyInsurance\PropertyInsurance.Batch.exe -RunAs "DOMAIN\svc-pibatch"
#   powershell -File scripts\install-batch-task.ps1 -Remove -ConfirmPhrase "REMOVE BATCH TASK"
param(
    [string]$BatchExe = 'C:\PropertyInsurance\PropertyInsurance.Batch.exe',
    [string]$RunAs = '',
    [string]$Time = '02:00',
    [string]$TaskName = 'PropertyInsurance Daily Batch',
    [switch]$Remove,
    [string]$ConfirmPhrase = ''
)
$ErrorActionPreference = 'Stop'
if ($Remove) {
    if ($ConfirmPhrase -ne 'REMOVE BATCH TASK') { throw 'Refused: pass -ConfirmPhrase "REMOVE BATCH TASK" to delete the scheduled task.' }
    & schtasks.exe /Delete /TN $TaskName /F
    exit $LASTEXITCODE
}
if (-not (Test-Path $BatchExe)) { throw "Batch executable not found: $BatchExe" }
if (-not $RunAs) { throw 'Pass -RunAs with the service account that may reach the demo database (integrated security). No password is accepted on the command line; schtasks prompts for it.' }
& schtasks.exe /Create /TN $TaskName /TR "`"$BatchExe`" run --all" /SC DAILY /ST $Time /RU $RunAs /RP * /RL LIMITED /F
exit $LASTEXITCODE
