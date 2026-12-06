[CmdletBinding()]
param([string]$SourceDirectory=$PSScriptRoot,[switch]$ConfigureControlledReboot)
$ErrorActionPreference='Stop'
$principal=New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Run this installer as Windows administrator'}
$protected=Join-Path $env:ProgramData 'SportunoRecovery'
New-Item -ItemType Directory -Path $protected -Force | Out-Null
if((Get-Item -LiteralPath $protected).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Recovery directory must not be a reparse point'}
if(Get-ChildItem -LiteralPath $protected -Recurse -Force|Where-Object {$_.Attributes -band [IO.FileAttributes]::ReparsePoint}){throw 'Recovery directory contains a reparse point'}
& "$env:SystemRoot\System32\takeown.exe" /F $protected /A /R /D Y | Out-Null
if($LASTEXITCODE -ne 0){throw 'Failed to assign administrator ownership'}
# Apply inheritance flags to the directory, not as explicit inherit-only ACEs
# on executable files. Children receive ordinary effective read/execute access.
& "$env:SystemRoot\System32\icacls.exe" $protected /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' /Q | Out-Null
if($LASTEXITCODE -ne 0){throw 'Failed to restrict recovery file permissions'}
foreach($child in Get-ChildItem -LiteralPath $protected -Force){
    & "$env:SystemRoot\System32\icacls.exe" $child.FullName /reset /T /Q | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Failed to apply inherited recovery file permissions'}
}
foreach($name in @('Watch-MariaDBService.ps1','Restart-TraderMachine.ps1')){
    Copy-Item -LiteralPath (Join-Path $SourceDirectory $name) -Destination (Join-Path $protected $name) -Force
}
# Administrators owns the executable directory; the unelevated account cannot
# rewrite code that the scheduled SYSTEM task will execute.
& "$env:SystemRoot\System32\icacls.exe" $protected /setowner '*S-1-5-32-544' /T /Q | Out-Null
if($LASTEXITCODE -ne 0){throw 'Failed to set administrator ownership'}
& "$env:SystemRoot\System32\sc.exe" failure MariaDB reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
if($LASTEXITCODE -ne 0){throw 'Failed to configure service restart policy'}
$action=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument ('-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $protected 'Watch-MariaDBService.ps1')+'"')
$boot=New-ScheduledTaskTrigger -AtStartup
$repeat=New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(2) -RepetitionInterval (New-TimeSpan -Minutes 2)
$settings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName 'Sportuno - MariaDB Normal Recovery' -Action $action -Trigger @($boot,$repeat) -Settings $settings -User 'SYSTEM' -RunLevel Highest -Description 'Bounded normal MariaDB service restarts only. Never edits database/recovery files.' -Force | Out-Null
Start-ScheduledTask -TaskName 'Sportuno - MariaDB Normal Recovery'
$taskNames=@('Sportuno - MariaDB Normal Recovery')
if($ConfigureControlledReboot){
$rebootTask=Get-ScheduledTask -TaskName 'RacingTrader - Daily 08.00 Reboot'
if(!(Test-Path -LiteralPath (Join-Path $protected 'reboot-task-before.xml'))){
    Export-ScheduledTask -TaskName $rebootTask.TaskName | Set-Content -LiteralPath (Join-Path $protected 'reboot-task-before.xml') -Encoding UTF8
}
$rebootAction=New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument ('-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File "'+(Join-Path $protected 'Restart-TraderMachine.ps1')+'"')
$system=New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
$rebootSettings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10) -StartWhenAvailable
# Preserve the existing schedule; change only the shutdown action and identity.
Set-ScheduledTask -TaskName $rebootTask.TaskName -Action $rebootAction -Principal $system -Settings $rebootSettings | Out-Null
$taskNames+=$rebootTask.TaskName
}
$scheduler=New-Object -ComObject 'Schedule.Service';$scheduler.Connect()
foreach($name in $taskNames){
    $scheduler.GetFolder('\').GetTask($name).SetSecurityDescriptor('O:BAG:BAD:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGX;;;BU)',0)
}
