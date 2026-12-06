# SYSTEM-only scheduled reboot action. A failed database stop cancels the reboot.
param([switch]$ObserveOnly)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
$marker=Join-Path $root 'scheduled-reboot.json'
$resultPath=Join-Path $root 'scheduled-reboot-result.json'
$service=Get-Service MariaDB
if($ObserveOnly){[pscustomobject]@{Service=$service.Status.ToString();Action='Stop MariaDB normally, wait for process exit, flush coordinator file if present, then reboot';StopTimeoutSeconds=180}|ConvertTo-Json;exit}
$boot=(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
$result=@{startedUtc=[datetime]::UtcNow.ToString('o');bootUtc=$boot;rebootRequested=$false}
try{
    if($service.Status -ne 'Running'){throw 'MariaDB is not running; scheduled reboot canceled for inspection'}
    @{bootUtc=$boot;startedUtc=$result.startedUtc} | ConvertTo-Json | Set-Content -LiteralPath $marker -Encoding UTF8
    $databaseProcessId=(Get-CimInstance Win32_Service -Filter "Name='MariaDB'").ProcessId
    $service.Stop()
    $service.WaitForStatus('Stopped',[timespan]::FromSeconds(180))
    $process=Get-Process -Id $databaseProcessId -ErrorAction SilentlyContinue
    if($process -and !$process.WaitForExit(30000)){throw 'MariaDB process has not exited; reboot canceled'}
    # Never open a live database log for writing. This only requests an OS flush
    # after MariaDB has fully stopped, and never changes any recovery-log bytes.
    $coordinator='D:\mariadb\data\tc.log'
    if(Test-Path -LiteralPath $coordinator){
        $stream=[IO.File]::Open($coordinator,[IO.FileMode]::Open,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
        try{$stream.Flush($true)}finally{$stream.Dispose()}
    }
    $result.databaseStoppedUtc=[datetime]::UtcNow.ToString('o')
    $result.rebootRequested=$true
    $result | ConvertTo-Json | Set-Content -LiteralPath $resultPath -Encoding UTF8
    & "$env:SystemRoot\System32\shutdown.exe" /r /f /t 0 /d p:0:0 /c 'Scheduled Sportuno reboot after verified MariaDB shutdown'
    if($LASTEXITCODE -ne 0){throw 'Windows rejected the reboot request'}
}catch{
    $result.error=$_.Exception.Message
    $result.rebootRequested=$false
    $result | ConvertTo-Json | Set-Content -LiteralPath $resultPath -Encoding UTF8
    Remove-Item -LiteralPath $marker -ErrorAction SilentlyContinue
    throw
}
