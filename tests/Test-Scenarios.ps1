# 先 dotnet build，再以 Windows PowerShell 執行。所有指令由教官站 UI 發出。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (Get-Process -Name Plant.Simulator,Scada.Server,Scada.Hmi,Plant.Station -ErrorAction SilentlyContinue) {
    throw '請先關閉執行中的示範程式。'
}
$root = Split-Path $PSScriptRoot -Parent
$base = 'http://127.0.0.1:15030/api'
$sim = $server = $station = $null
$oldDirectory = $env:HistoryDirectory
$env:HistoryDirectory = Join-Path $env:TEMP ("scada-scenarios-" + [guid]::NewGuid())
function Start-ScenarioServer {
    Start-Process -FilePath "$root\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe" -WorkingDirectory "$root\src\Scada.Server" -WindowStyle Hidden -PassThru
}
function Wait-Scenario($label,[scriptblock]$check,$seconds=10) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $reason = ''
    do {
        foreach ($proc in $sim,$server,$station) {
            if ($proc -and $proc.HasExited) { throw "$label 程序意外結束 PID $($proc.Id)" }
        }
        try {
            if (& $check) { Write-Output "OK $label"; return }
        } catch [System.Net.WebException] {
            $reason = $_.Exception.Message
        }
        Start-Sleep -Milliseconds 180
    } while ($watch.Elapsed.TotalSeconds -lt $seconds)
    throw "$label 逾時 $reason"
}
function Find-StationControl($property,$name) {
    $station.Refresh()
    if (!$station.MainWindowHandle.ToInt64()) { return }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($station.MainWindowHandle)
    $condition = [System.Windows.Automation.PropertyCondition]::new($property,$name)
    $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-ScenarioButton($name) {
    $property = [System.Windows.Automation.AutomationElement]::NameProperty
    Wait-Scenario "教官站可操作 $name" { (Find-StationControl $property $name).Current.IsEnabled }
    $button = Find-StationControl $property $name
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 600
}
function Get-ScenarioData {
    $snapshot = Invoke-RestMethod "$base/latest" -TimeoutSec 2
    if ($snapshot.readings.Count -ne 45) { throw '點位數量不符' }
    $tags = @{}
    foreach ($reading in $snapshot.readings) { $tags[$reading.tag] = $reading }
    return $tags
}
function Test-ScenarioAlarm($tag,$state='未確認') {
    $alarms = Invoke-RestMethod "$base/alarms" -TimeoutSec 2
    return @($alarms | Where-Object { $_.tag -eq $tag -and $_.state -eq $state }).Count -gt 0
}
function Confirm-Running {
    Wait-Scenario '滿載併網' {
        $data = Get-ScenarioData
        $data['FIRST_OUT'].value -eq 0 -and $data['XS-301'].value -eq 1 -and $data['JT-301'].value -gt 99 -and $data['SPEED'].value -eq 1
    }
}
try {
    $sim = Start-Process -FilePath "$root\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe" -ArgumentList '--live' -WindowStyle Hidden -PassThru
    $server = Start-ScenarioServer
    $station = Start-Process -FilePath "$root\src\Plant.Station\bin\Debug\net10.0-windows\Plant.Station.exe" -PassThru -WindowStyle Normal
    Confirm-Running

    # 保持 1 倍速，讓每秒採集能觀察短暫偏差。
    Invoke-ScenarioButton 'T05　水位傳送器卡住'
    Wait-Scenario 'T05 中值跟隨正常傳送器，出現偏差警報且未跳機' {
        $d = Get-ScenarioData
        $d['DEVIATION'].value -eq 1 -and $d['FIRST_OUT'].value -eq 0 -and
            $d['LT-101'].value -eq $d['LT-101B'].value -and
            [Math]::Abs($d['LT-101'].value - $d['LT-101A'].value) -gt 50 -and
            (Test-ScenarioAlarm 'LT-101A/B/C')
    } 18
    Invoke-ScenarioButton '重置至滿載'
    Confirm-Running

    Invoke-ScenarioButton '5 ×'
    Invoke-ScenarioButton 'T06　冷凝器真空惡化'
    Wait-Scenario 'T06 冷凝器先高壓警報' {
        $d = Get-ScenarioData
        $d['PT-201'].value -ge 12 -and $d['FIRST_OUT'].value -eq 0 -and (Test-ScenarioAlarm 'PT-201')
    }
    Wait-Scenario 'T06 冷凝器高壓跳機' {
        $d = Get-ScenarioData
        $d['PT-201'].value -ge 25 -and $d['FIRST_OUT'].value -eq 10 -and $d['XS-201'].value -eq 1 -and (Test-ScenarioAlarm 'XS-201')
    }
    Invoke-ScenarioButton '重置至滿載'
    Confirm-Running
    Wait-Scenario 'T06 已恢復未確認' { Test-ScenarioAlarm 'XS-201' '已恢復但未確認' }

    Stop-Process -InputObject $server
    if (!$server.WaitForExit(5000)) { throw 'SCADA 伺服器尚未停止' }
    $server = $null
    Invoke-ScenarioButton '10 ×'
    Invoke-ScenarioButton 'T04　兩台給水泵失效'
    Wait-Scenario 'T08 SCADA 停機期間，教官站已顯示水位過低跳機' {
        $state = Find-StationControl ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) 'State'
        $state.Current.Name -like '*已跳機*汽鼓水位過低*'
    }
    $server = Start-ScenarioServer
    Wait-Scenario 'T08 重新啟動 SCADA，首出與全機連鎖仍保留' {
        $d = Get-ScenarioData
        $d['FIRST_OUT'].value -eq 1 -and $d['XS-101'].value -eq 1 -and $d['XS-201'].value -eq 1 -and
            $d['XS-301'].value -eq 0 -and $d['JT-301'].value -eq 0 -and (Test-ScenarioAlarm 'XS-101')
    }
    Invoke-ScenarioButton '重置至滿載'
    Confirm-Running

    Invoke-ScenarioButton 'T09　電氣站斷線 12 秒'
    Wait-Scenario 'T09 僅電氣站失效且發出通訊警報' {
        $d = Get-ScenarioData
        $bad = @($d.Values | Where-Object quality -eq 1)
        $bad.Count -eq 9 -and @($bad | Where-Object station -ne 3).Count -eq 0 -and
            $d['JT-301'].quality -eq 1 -and (Test-ScenarioAlarm 'COMM_3')
    } 5
    Wait-Scenario 'T09 電氣站自動恢復' {
        $d = Get-ScenarioData
        $d['JT-301'].quality -eq 0 -and (Test-ScenarioAlarm 'COMM_3' '已恢復但未確認')
    } 15
} finally {
    Write-Output "測試資料夾 $env:HistoryDirectory"
    $env:HistoryDirectory = $oldDirectory
    if ($station -and !$station.HasExited) {
        [void]$station.CloseMainWindow()
        if (!$station.WaitForExit(3000)) { Stop-Process -InputObject $station }
    }
    foreach ($proc in $server,$sim) {
        if ($proc -and !$proc.HasExited) { Stop-Process -InputObject $proc }
    }
}
