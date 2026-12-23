<#
.SYNOPSIS
  MonitorWindowMemory.ps1 을 로그인, 절전 복귀, 잠금 해제 시 자동 실행하도록 작업 스케줄러에 등록합니다.

.NOTES
  - 이미 실행 중이면 새 인스턴스는 스크립트의 mutex 와 작업의 IgnoreNew 정책으로 바로 종료됩니다.
    절전 복귀/잠금 해제 트리거는 프로세스가 죽었을 때 다시 살리는 용도입니다.
  - conhost --headless 로 띄워 Windows 터미널이 기본 터미널이어도 콘솔 창이 깜빡이지 않습니다.
  - 제거: .\Install-MonitorWindowMemory.ps1 -Uninstall
#>
param([switch]$Uninstall)

$taskName = 'MonitorWindowMemory'
$script   = Join-Path $PSScriptRoot 'MonitorWindowMemory.ps1'

if ($Uninstall) {
    Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" |
        Where-Object { $_.CommandLine -like '*\MonitorWindowMemory.ps1*' -and $_.ProcessId -ne $PID } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
    Write-Output "removed task '$taskName'"
    return
}

if (-not (Test-Path $script)) { throw "not found: $script" }

$user = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$userXml = [System.Security.SecurityElement]::Escape($user)
$argsXml = [System.Security.SecurityElement]::Escape("--headless powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`"")
# Power-Troubleshooter 이벤트 1 은 S3 절전과 Modern Standby 복귀 모두에서 기록됨
$resumeQuery = [System.Security.SecurityElement]::Escape(
    "<QueryList><Query Id=`"0`" Path=`"System`"><Select Path=`"System`">*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1]]</Select></Query></QueryList>")

$xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>모니터 연결 구성별 창 위치를 기억하고 복구합니다.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>$userXml</UserId>
      <Delay>PT10S</Delay>
    </LogonTrigger>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$resumeQuery</Subscription>
    </EventTrigger>
    <SessionStateChangeTrigger>
      <Enabled>true</Enabled>
      <StateChange>SessionUnlock</StateChange>
      <UserId>$userXml</UserId>
    </SessionStateChangeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>$userXml</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>false</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>conhost.exe</Command>
      <Arguments>$argsXml</Arguments>
    </Exec>
  </Actions>
</Task>
"@

Register-ScheduledTask -TaskName $taskName -Xml $xml -Force | Out-Null
Start-ScheduledTask -TaskName $taskName
Write-Output "registered and started task '$taskName' for $user"
