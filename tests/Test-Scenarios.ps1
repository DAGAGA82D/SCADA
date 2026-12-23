# 先 dotnet build，再以 Windows PowerShell 執行。
# T09 與 T11 直接送 Modbus 命令，其餘指令由教官站 UI 發出。
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (Get-Process -Name Plant.Simulator,Scada.Server,Scada.Hmi,Plant.Station -ErrorAction SilentlyContinue) {
    throw '請先關閉執行中的示範程式。'
}
$root = Split-Path $PSScriptRoot -Parent
$base = 'http://127.0.0.1:15030/api'
$sim = $server = $station = $null
$oldDirectory = $env:HistoryDirectory
$folder = Join-Path $env:TEMP ("scada-scenarios-" + [guid]::NewGuid())
$env:HistoryDirectory = $folder
function Start-ScenarioServer {
    Start-Process -FilePath "$root\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe" -WorkingDirectory "$root\src\Scada.Server" -WindowStyle Hidden -PassThru
}
# 傳入 $watch 時，從該碼錶的起點計時，而不是從呼叫本函式開始。
function Wait-Scenario($label,[scriptblock]$check,$seconds=10,$watch=[Diagnostics.Stopwatch]::StartNew()) {
    $reason = ''
    do {
        foreach ($proc in $sim,$server,$station) {
            if ($proc -and $proc.HasExited) { throw "$label 程序意外結束 PID $($proc.Id)" }
        }
        try {
            if (& $check) {
                # 查詢本身也花時間，條件成立時再核對一次，超過期限就不算通過。
                $elapsed = $watch.Elapsed.TotalSeconds
                if ($elapsed -gt $seconds) { throw "$label 花了 $($elapsed.ToString('0.00')) 秒，超過 $seconds 秒" }
                Write-Output "OK $label（$($elapsed.ToString('0.00')) 秒）"
                return
            }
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
# 送出一個 Modbus TCP 請求，傳回回應內容（功能碼起算）。模擬繞過 SCADA 的程式。
function Send-Modbus([byte]$unit,[byte[]]$request) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $client.ReceiveTimeout = 2000
        $client.Connect('127.0.0.1',15020)
        $stream = $client.GetStream()
        # 標頭七個位元組：交易序號、協定（固定 0）、後續長度、站號。
        [byte[]]$frame = @(0,1,0,0,0,($request.Length + 1),$unit) + $request
        $stream.Write($frame,0,$frame.Length)
        $reader = New-Object System.IO.BinaryReader($stream)
        $header = $reader.ReadBytes(7)
        if ($header.Length -ne 7) { throw '控制器沒有回應' }
        $reply = $reader.ReadBytes($header[5] - 1)
        if ($reply[0] -ne $request[0]) { throw "控制器回傳 Modbus 例外碼 $($reply[1])" }
        return $reply
    } finally { $client.Close() }
}
# 用 FC16 一次寫入命令區 100 到 102（序號、指令碼、參數），再用 FC04 讀回結果碼。
function Send-ModbusCommand($unit,$sequence,$code,$value) {
    $null = Send-Modbus $unit @(16, 0,100, 0,3, 6,
        ($sequence -shr 8),($sequence -band 255), ($code -shr 8),($code -band 255), ($value -shr 8),($value -band 255))
    $reply = Send-Modbus $unit @(4, 0,100, 0,2)
    if (($reply[2] * 256 + $reply[3]) -ne $sequence) { throw '控制器回報的命令序號不符' }
    return $reply[4] * 256 + $reply[5]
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

    # 直接送命令（站 1、指令碼 97、參數 9），計時起點才會貼近控制器接受故障的那一刻。
    # 送出前就按下碼錶，只會多算幾毫秒，不會少算。教官站的 T09 按鍵由 Test-Buttons.ps1 測試。
    $faultWatch = [Diagnostics.Stopwatch]::StartNew()
    $result = Send-ModbusCommand 1 901 97 9
    if ($result -ne 0) { throw "T09 故障命令未被接受，結果碼 $result" }
    # 驗收標準：3 秒內標示資料失效。
    Wait-Scenario 'T09 僅電氣站失效' {
        $d = Get-ScenarioData
        $bad = @($d.Values | Where-Object quality -eq 1)
        $bad.Count -eq 9 -and @($bad | Where-Object station -ne 3).Count -eq 0 -and $d['JT-301'].quality -eq 1
    } 3 $faultWatch
    # 警報表的條件是「3 秒無回應」，因此警報不可能在 3 秒前就保證出現。
    # SCADA 每秒採集一次，最多再晚一個週期才判斷得到，所以上限是 3 + 1 = 4 秒。
    Wait-Scenario 'T09 發出通訊警報' { Test-ScenarioAlarm 'COMM_3' } 4 $faultWatch
    Wait-Scenario 'T09 電氣站自動恢復' {
        $d = Get-ScenarioData
        $d['JT-301'].quality -eq 0 -and (Test-ScenarioAlarm 'COMM_3' '已恢復但未確認')
    } 15

    # T11：繞過 SCADA，直接對站 3 寫入 1110 MW（指令碼 20，倍率 10，所以參數是 11100）。
    if ((Test-ScenarioAlarm 'REJECT_3') -or (Test-ScenarioAlarm 'REJECT_3' '已恢復但未確認')) {
        throw 'T11 開始前已有未授權寫入警報，無法判斷是否由本次寫入引起'
    }
    $result = Send-ModbusCommand 3 902 20 11100
    if ($result -ne 1) { throw "T11 結果碼應為 1（超出範圍），實際為 $result" }
    Write-Output 'OK T11 控制器回傳結果碼 1'
    # 拒絕次數只在增加的那一輪算異常，約一秒後就變成「已恢復但未確認」，兩種狀態都代表警報出現過。
    Wait-Scenario 'T11 出現未授權寫入警報' {
        (Test-ScenarioAlarm 'REJECT_3') -or (Test-ScenarioAlarm 'REJECT_3' '已恢復但未確認')
    }
    # 警報出現時，SCADA 已在寫入後重新採集過，這時的設定值不是舊資料。
    $setpoint = (Get-ScenarioData)['JIC-301.SP']
    if ($setpoint.quality -ne 0 -or $setpoint.value -ne 100) { throw "T11 負載設定值應維持 100 MW，實際為 $($setpoint.value)" }
    Write-Output 'OK T11 負載設定值維持 100 MW'
} finally {
    $env:HistoryDirectory = $oldDirectory
    if ($station -and !$station.HasExited) {
        [void]$station.CloseMainWindow()
        if (!$station.WaitForExit(3000)) { Stop-Process -InputObject $station }
    }
    foreach ($proc in $server,$sim) {
        if ($proc -and !$proc.HasExited) { Stop-Process -InputObject $proc; $proc.WaitForExit() }
    }
    # 只刪除這次測試建立的資料夾，裡面有測試密碼。程序結束後檔案才不會被占用。
    if (Test-Path -LiteralPath $folder) {
        $resolved = (Resolve-Path -LiteralPath $folder).Path
        if ((Split-Path $resolved -Parent) -eq $env:TEMP.TrimEnd('\') -and $resolved -eq $folder) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
