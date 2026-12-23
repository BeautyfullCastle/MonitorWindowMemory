<#
.SYNOPSIS
  모니터 연결 구성(시그니처)별로 창 위치를 기억했다가,
  같은 구성으로 돌아오면 자동으로 복구하는 백그라운드 스크립트.

.NOTES
  - "설정 > 디스플레이 > 모니터 연결을 기준으로 창 위치 기억"이 이미 켜져 있어도
    타이밍 문제로 안 붙는 경우를 보완하기 위한 스크립트입니다.
  - Win32 호출은 같은 폴더의 MonitorWindowMemory.cs 에 있습니다.
  - 창은 HWND + PID 로 식별하므로 같은 로그인 세션 안에서 살아 있는 창만 복구합니다.
    재부팅 후 새로 뜬 앱의 창은 대상이 아닙니다.
  - 관리자 권한으로 실행된 창은 UIPI 때문에 옮기지 못합니다.
  - 실행: conhost.exe --headless powershell.exe -NoProfile -STA -ExecutionPolicy Bypass -File MonitorWindowMemory.ps1
  - 로그인/절전 복귀 시 자동 실행 등록은 Install-MonitorWindowMemory.ps1 을 사용합니다.
  - 상태: %LOCALAPPDATA%\MonitorWindowMemory\layouts.txt, 로그: 같은 폴더의 log.txt
#>

$mutex = New-Object System.Threading.Mutex($false, 'Local\MonitorWindowMemory')
# 이전 인스턴스가 강제 종료됐으면 예외와 함께 소유권을 넘겨받음
try { $owned = $mutex.WaitOne(0) } catch [System.Threading.AbandonedMutexException] { $owned = $true }
if (-not $owned) { exit }

Add-Type -AssemblyName System.Windows.Forms
Add-Type -ReferencedAssemblies System.Windows.Forms -Path (Join-Path $PSScriptRoot 'MonitorWindowMemory.cs')

# ---------- 설정 ----------
$stateDir  = Join-Path $env:LOCALAPPDATA "MonitorWindowMemory"
$stateFile = Join-Path $stateDir "layouts.txt"
$logFile   = Join-Path $stateDir "log.txt"
if (-not (Test-Path $stateDir)) { New-Item -ItemType Directory -Path $stateDir | Out-Null }

$TickMs          = 500
$SaveEveryTicks  = 10                 # 5초마다 저장
$RestoreDelaysMs = 2000, 6000, 12000  # 모니터 재인식이 늦게 끝나는 경우까지 여러 번 시도
$SleepGapMs      = 10000              # 틱 간격이 이보다 벌어지면 절전에서 돌아온 것으로 간주
$MaxLogBytes     = 1MB

$script:layouts     = @{}   # 시그니처 -> @{ HWND -> WindowInfo }
$script:lastWritten = $null
$script:pending     = New-Object System.Collections.Generic.List[datetime]
$script:suspended   = $false
$script:tick        = 0
$script:lastTick    = [datetime]::Now

# ---------- 상태 파일 ----------
function Write-Log([string]$message) {
    if ((Test-Path $logFile) -and (Get-Item $logFile).Length -gt $MaxLogBytes) { Remove-Item $logFile }
    Add-Content -Path $logFile -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f [datetime]::Now, $message) -Encoding UTF8
}

function Read-State {
    if (-not (Test-Path $stateFile)) { return }
    $sig = $null
    foreach ($line in [IO.File]::ReadAllLines($stateFile)) {
        if ($line.StartsWith('#')) {
            $sig = $line.Substring(1)
            $script:layouts[$sig] = @{}
            continue
        }
        $window = if ($sig -and $line) { [MWM.WindowInfo]::Parse($line) }
        if ($window) { $script:layouts[$sig][$window.Handle] = $window }
    }
}

function Write-State {
    $builder = New-Object System.Text.StringBuilder
    foreach ($sig in $script:layouts.Keys) {
        [void]$builder.AppendLine("#$sig")
        foreach ($window in $script:layouts[$sig].Values) { [void]$builder.AppendLine($window.ToLine()) }
    }
    $text = $builder.ToString()
    if ($text -ne $script:lastWritten) {
        [IO.File]::WriteAllText($stateFile, $text)
        $script:lastWritten = $text
    }
}

# ---------- 저장/복구 ----------
function Save-Layout {
    $sig = [MWM.Native]::GetSignature()
    $windows = [MWM.Native]::GetWindows()
    # 수집 도중 구성이 바뀌었으면 섞인 배치이므로 버림
    if ($sig -ne [MWM.Native]::GetSignature()) { return }
    $entries = @{}
    foreach ($window in $windows) { $entries[$window.Handle] = $window }
    $script:layouts[$sig] = $entries
    Write-State
}

function Restore-Layout {
    $sig = [MWM.Native]::GetSignature()
    if (-not $script:layouts.ContainsKey($sig)) { return }
    $foreground = [MWM.Native]::GetForegroundWindow()
    $moved = 0
    foreach ($entry in $script:layouts[$sig].Values) {
        if ([MWM.Native]::Restore($entry)) { $moved++ }
    }
    if ($moved -eq 0) { return }
    # 최대화 복원은 창을 활성화하므로 원래 전경 창을 되돌림
    [void][MWM.Native]::SetForegroundWindow($foreground)
    Write-Log "restored $moved window(s) for [$sig]"
}

# 복구가 끝날 때까지 저장을 멈춰 흐트러진 배치가 정상 레이아웃을 덮어쓰지 않게 함
function Request-Restore([string]$reason) {
    $now = [datetime]::Now
    $script:pending.Clear()
    foreach ($delay in $RestoreDelaysMs) { $script:pending.Add($now.AddMilliseconds($delay)) }
    Write-Log "$reason, signature [$([MWM.Native]::GetSignature())]"
}

# ---------- 메인 루프 ----------
function Receive-Events([double]$gapMs) {
    if ($events.Suspending) {
        $events.Suspending = $false
        if ($script:pending.Count -eq 0 -and -not $script:suspended) { Save-Layout }
        $script:suspended = $true
        Write-Log "suspending"
    }
    if ($events.Resumed -or $gapMs -gt $SleepGapMs) {
        $events.Resumed = $false
        Request-Restore "resumed"
    }
    if ($events.DisplayChanged) {
        $events.DisplayChanged = $false
        Request-Restore "display changed"
    }
}

function Invoke-Pending {
    if ([datetime]::Now -lt $script:pending[0]) { return }
    $script:pending.RemoveAt(0)
    Restore-Layout
    if ($script:pending.Count -gt 0) { return }
    $script:suspended = $false
    $script:tick = 0
}

function Invoke-Tick {
    $now = [datetime]::Now
    Receive-Events ($now - $script:lastTick).TotalMilliseconds
    $script:lastTick = $now
    if ($script:pending.Count -gt 0) { Invoke-Pending; return }
    if ($script:suspended) { return }
    $script:tick++
    if ($script:tick -lt $SaveEveryTicks) { return }
    $script:tick = 0
    Save-Layout
}

if (-not [MWM.Native]::EnableDpi()) { Write-Log "warning: per-monitor DPI awareness unavailable" }
try { Read-State } catch { Write-Log "state file ignored: $($_.Exception.Message)" }
$events = New-Object MWM.EventWindow
Write-Log "started (pid $PID), signature [$([MWM.Native]::GetSignature())]"
# 이미 흐트러진 상태에서 재시작됐을 수 있으므로 저장 전에 한 번 복구
Request-Restore "startup"

$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = $TickMs
# 틱 예외가 메시지 루프를 끝내지 않도록 기록만 하고 다음 틱에 다시 시도함
$timer.Add_Tick({ try { Invoke-Tick } catch { Write-Log "error: $($_.Exception.Message)" } })
$timer.Start()

[System.Windows.Forms.Application]::Run()
