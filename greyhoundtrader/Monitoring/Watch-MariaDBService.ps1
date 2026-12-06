# Installed in an administrator/SYSTEM-owned directory and run as SYSTEM.
# Only normal service starts are permitted. Never edits data or recovery logs.
param([switch]$ObserveOnly)
$ErrorActionPreference='Stop'
$statePath=Join-Path $PSScriptRoot 'service-state.json'
function Save-State($value){
    $temporary=$statePath+'.tmp'
    $value|ConvertTo-Json -Depth 3|Set-Content -LiteralPath $temporary -Encoding UTF8
    if(Test-Path -LiteralPath $statePath){[IO.File]::Replace($temporary,$statePath,$null)}
    else{[IO.File]::Move($temporary,$statePath)}
}
$service=Get-Service -Name MariaDB
if($ObserveOnly){[pscustomobject]@{Service='MariaDB';State=$service.Status.ToString();Recovery='Normal Start-Service only'}|ConvertTo-Json;exit}
$rebootMarker=Join-Path $PSScriptRoot 'scheduled-reboot.json'
if(Test-Path -LiteralPath $rebootMarker){
    $preparing=Get-Content -LiteralPath $rebootMarker -Raw|ConvertFrom-Json
    $boot=(Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
    if($preparing.bootUtc -eq $boot -and ([datetime]::UtcNow-[datetime]$preparing.startedUtc).TotalMinutes -lt 10){exit} # Do not race the controlled stop; resume if a reboot is canceled.
    Remove-Item -LiteralPath $rebootMarker # A later boot resumes normal recovery.
}
$now=[datetime]::UtcNow
$state=@{attempts=@();lastError=$null}
if(Test-Path -LiteralPath $statePath){
    try{$saved=Get-Content -LiteralPath $statePath -Raw|ConvertFrom-Json
        $state.attempts=@($saved.attempts|Where-Object {($now-[datetime]$_).TotalMinutes -lt 60})
        $state.lastError=$saved.lastError
    }catch{throw 'Service recovery state is unreadable; refusing unbounded recovery attempts'}
}
if($service.Status -eq 'Stopped' -and $state.attempts.Count -lt 3){
    $last=if($state.attempts.Count){[datetime]$state.attempts[-1]}else{[datetime]::MinValue}
    if(($now-$last).TotalMinutes -ge 5){
        $state.attempts+= $now.ToString('o')
        # Persist before the service start: process death cannot erase an attempt.
        Save-State $state
        try{Start-Service -Name MariaDB;$state.lastError=$null}
        catch{$state.lastError=$_.Exception.GetType().Name}
    }
}
$state.checkedUtc=$now.ToString('o')
$state.serviceState=(Get-Service MariaDB).Status.ToString()
Save-State $state
