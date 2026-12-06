param([string]$Runtime = 'D:\Sportuno\CancellationAlerts',
      [string]$StateDirectory = 'D:\CodexData\cancellation-alerts',
      [string]$Python = '')
$ErrorActionPreference='Stop'
if(!$Python){$Python=(& python -c 'import sys; print(sys.executable)').Trim()}
$pythonw=Join-Path (Split-Path $Python) 'pythonw.exe'
if(!(Test-Path -LiteralPath $pythonw)){throw 'pythonw.exe is required for hidden startup'}
New-Item -ItemType Directory -Path $Runtime -Force | Out-Null
$configPath=Join-Path $Runtime 'config.json'
if(!(Test-Path -LiteralPath $configPath)){
    @{
        stateDirectory=$StateDirectory
        telegramFile='D:\Dropbox\SportunoPF\projectvariables\SPRacing.Telegram.env'
        mariaClient='C:\Program Files\MariaDB 12.3\bin\mariadb.exe'
        startUtc=[datetime]::UtcNow.ToString('o')
        monitorStorageHealth=$true
        apps=@(
            @{name='Racing';settingsFile='D:\Dropbox\SportunoPF\projectvariables\SPRacing.env';prefix='SPRACING';databaseKey='SPRACING_RACING_DATABASE';defaultDatabase='randg';recoverApplication=$true;baseUrl='http://127.0.0.1:5187';launcher='D:\Dropbox\BetfairBetdaq\SportunoPF\racingtrader\Start-RacingTrader-Web.ps1';pauseFile=(Join-Path $StateDirectory 'PAUSE-APP-RECOVERY')},
            @{name='Greyhounds';settingsFile='D:\Dropbox\SportunoPF\projectvariables\GreyhoundTrader.env';prefix='GREYHOUNDTRADER';databaseKey='GREYHOUNDTRADER_DATABASE';defaultDatabase='greyhoundtrader';recoverApplication=$true;baseUrl='http://127.0.0.1:5287';launcher='D:\Dropbox\BetfairBetdaq\SportunoPF\greyhoundtrader\Start-GreyhoundTrader-Web.ps1';pauseFile=(Join-Path $StateDirectory 'PAUSE-APP-RECOVERY')}
        )
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $configPath -Encoding utf8
}
# Verify read access before replacing a running observer. No Telegram sends here.
& $Python "$PSScriptRoot\cancellation_alerts.py" --config $configPath --read-only
if($LASTEXITCODE -ne 0){Write-Warning 'Storage preflight is unavailable; monitor will report the outage and gate application startup on successful storage reads.'}
$taskName='Sportuno - Cancellation Telegram Alerts'
if(Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue){
    Stop-ScheduledTask -TaskName $taskName
    $deadline=[datetime]::UtcNow.AddSeconds(10)
    while((Get-ScheduledTask -TaskName $taskName).State -eq 'Running'){
        if([datetime]::UtcNow -gt $deadline){throw 'Previous observer has not stopped; refusing overlapping startup'}
        Start-Sleep -Milliseconds 250
    }
    Start-Sleep -Milliseconds 250
}
Copy-Item -LiteralPath "$PSScriptRoot\cancellation_alerts.py" -Destination (Join-Path $Runtime 'cancellation_alerts.py') -Force
$action=New-ScheduledTaskAction -Execute $pythonw -Argument ('"'+(Join-Path $Runtime 'cancellation_alerts.py')+'" --config "'+$configPath+'"') -WorkingDirectory $Runtime
$user=[Security.Principal.WindowsIdentity]::GetCurrent().Name
$trigger=New-ScheduledTaskTrigger -AtLogOn -User $user
$principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
$settings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit ([timespan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Read-only observer of committed racing/greyhound cancellations; durable Telegram notices to SPORTUNO ALERT.' -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
Write-Output "Started $taskName; status: $StateDirectory\status.json"
