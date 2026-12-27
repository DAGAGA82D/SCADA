# 透過原始碼與展示包的啟動腳本開啟四個程式，驗證關閉時不會強制終止伺服器。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$names = 'Plant.Simulator', 'Scada.Server', 'Plant.Station', 'Scada.Hmi'
if (Get-Process -Name $names -ErrorAction SilentlyContinue) { throw '請先關閉示範程式。' }
$oldHistory = $env:HistoryDirectory
# Windows runner 的 TEMP 可能含 RUNNER~1，與 Get-Process 回報的完整路徑不同。
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { $env:TEMP }
$tempRoot = (Get-Item -LiteralPath $tempRoot).FullName.TrimEnd('\')
$work = Join-Path $tempRoot ('scada-launch-' + [guid]::NewGuid())

function Test-Launcher($directory, $source, $file = 'Start.ps1') {
    $env:HistoryDirectory = Join-Path $work ('history-' + [guid]::NewGuid())
    # 另一個執行空間等待視窗關閉，並保留腳本的警告與錯誤。
    $shell = [PowerShell]::Create()
    $processes = @{}
    try {
        if ($source) {
            $null = $shell.AddCommand("$directory\Start-M3.ps1").AddParameter('WithStation', $true)
        } else {
            $null = $shell.AddCommand("$directory\$file")
        }
        $task = $shell.BeginInvoke()
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if ($task.IsCompleted) {
                $shell.EndInvoke($task)
                throw "啟動腳本提早結束 $($shell.Streams.Error)"
            }
            Start-Sleep -Milliseconds 250
            foreach ($name in $names) {
                $exe = "$directory\$name\$name.exe"
                if ($source) {
                    $target = if ($name -in 'Plant.Station','Scada.Hmi') { 'net10.0-windows' } else { 'net10.0' }
                    $exe = "$directory\src\$name\bin\Debug\$target\$name.exe"
                }
                if (!(Test-Path -LiteralPath $exe)) { continue }
                $expected = (Get-Item -LiteralPath $exe).FullName
                $proc = Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object {
                    $_.Path -and (Get-Item -LiteralPath $_.Path).FullName -eq $expected
                }
                if ($proc) { $processes[$name] = $proc }
            }
            if ($timer.Elapsed.TotalSeconds -gt 120) { throw "未能啟動全部四個程式，已找到 $($processes.Keys)" }
        } until ($processes.Count -eq 4 -and $processes['Scada.Hmi'].MainWindowHandle -ne [IntPtr]::Zero -and
            $processes['Plant.Station'].MainWindowHandle -ne [IntPtr]::Zero)
        $snapshot = Invoke-RestMethod 'http://127.0.0.1:15030/api/latest' -TimeoutSec 3
        if (@($snapshot.readings | Where-Object quality -eq 0).Count -ne 45) { throw '正常讀值不足 45 筆' }
        # Get-Process 必須在程式仍執行時取得控制代碼，結束後才能讀取結束碼。
        $null = $processes['Scada.Server'].Handle
        if (!$processes['Scada.Hmi'].CloseMainWindow()) { throw '無法正常關閉中控室' }
        if (!$task.AsyncWaitHandle.WaitOne(20000)) { throw '啟動腳本未結束' }
        $null = $shell.EndInvoke($task)
        if ($shell.HadErrors -or $shell.Streams.Warning.Count) {
            throw "啟動腳本出現錯誤或警告 $($shell.Streams.Error) $($shell.Streams.Warning)"
        }
        foreach ($proc in $processes.Values) {
            if (!$proc.WaitForExit(5000)) { throw "$($proc.ProcessName) 未結束" }
        }
        if ($processes['Scada.Server'].ExitCode -ne 0) { throw "伺服器非正常結束 $($processes['Scada.Server'].ExitCode)" }
        Write-Output "PASS 啟動、讀值與正常關閉 $directory $(if (!$source) { $file })"
    } finally {
        foreach ($proc in $processes.Values) {
            if (!$proc.HasExited) { Stop-Process -InputObject $proc; $proc.WaitForExit() }
        }
        $shell.Dispose()
    }
}

# 命令視窗被關掉時，腳本來不及執行 finally。
# Window 按下視窗的關閉鈕，伺服器應先收到停止通知。Kill 強制結束腳本，只靠程序群組收尾。
function Test-ConsoleClose($script, $mode, $arguments = '', $expected = $names) {
    $env:HistoryDirectory = Join-Path $work ('history-' + [guid]::NewGuid())
    # 指定 conhost 才有獨立的命令視窗，不受預設終端機設定影響。
    # 最小化可避免滑鼠點到視窗。點到會進入選取狀態，暫停輸出，啟動也會跟著停住。
    $console = Start-Process conhost.exe -ArgumentList "powershell -NoProfile -ExecutionPolicy Bypass -File `"$script`" $arguments" -WindowStyle Minimized -PassThru
    $launcher = $stop = $null
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if ($console.HasExited) { throw '啟動腳本提早結束' }
            if ($timer.Elapsed.TotalSeconds -gt 120) { throw "未能啟動全部程式，已找到 $($running.ProcessName)" }
            Start-Sleep -Milliseconds 250
            $running = @(Get-Process -Name $expected -ErrorAction SilentlyContinue)
            $windows = @($running | Where-Object { $_.ProcessName -in 'Plant.Station','Scada.Hmi' -and $_.MainWindowHandle -eq [IntPtr]::Zero })
        } until ($running.Count -eq $expected.Count -and !$windows)
        $id = (Get-CimInstance Win32_Process -Filter "ParentProcessId=$($console.Id) AND Name='powershell.exe'").ProcessId
        $launcher = Get-Process -Id $id
        if ($mode -eq 'Window') {
            $line = (Get-CimInstance Win32_Process -Filter "Name='Scada.Server.exe'").CommandLine
            if ($line -notmatch '--StopEventName=(\S+)') { throw '找不到停止事件名稱' }
            $stop = [Threading.EventWaitHandle]::OpenExisting($Matches[1])
            if (!$launcher.CloseMainWindow()) { throw '無法關閉命令視窗' }
        } else {
            Stop-Process -InputObject $launcher
        }
        foreach ($proc in $running) {
            if (!$proc.WaitForExit(8000)) { throw "關閉命令視窗後 $($proc.ProcessName) 仍在執行" }
        }
        # 被群組強制結束的程式，結束碼也是 0，所以改查伺服器是否收到停止通知。
        if ($stop -and !$stop.WaitOne(0)) { throw '關閉命令視窗時，伺服器沒有收到停止通知' }
        Write-Output "PASS 關閉命令視窗後沒有殘留程式 $mode $script"
    } finally {
        if ($stop) { $stop.Dispose() }
        # 測試開始前已確認沒有同名程式，留下的都是這次啟動的。清理失敗不可蓋掉真正的錯誤。
        $left = @($launcher, $console) + @(Get-Process -Name $names -ErrorAction SilentlyContinue) | Where-Object { $_ }
        $left | Stop-Process -ErrorAction SilentlyContinue
        foreach ($proc in $left) { $null = $proc.WaitForExit(5000) }
    }
}

try {
    New-Item -ItemType Directory -Path $work | Out-Null
    Test-Launcher $root $true
    Test-ConsoleClose "$root\Start-M3.ps1" 'Window' '-WithStation'
    Test-ConsoleClose "$root\Start-M3.ps1" 'Kill' '-WithStation'
    Test-ConsoleClose "$root\Start-M2.ps1" 'Kill' '' ('Plant.Simulator', 'Plant.Station')
    & "$root\Publish.ps1" -OutputDirectory $work
    $zip = "$work\SCADA-win-x64.zip"
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ((Get-Content "$zip.sha256" -Raw).Trim() -ne "$hash  SCADA-win-x64.zip") { throw '校驗檔與 ZIP 不符' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$work\解壓 測試")
    Test-Launcher "$work\解壓 測試" $false
    Test-Launcher "$work\解壓 測試" $false '啟動中控室.cmd'
    Test-ConsoleClose "$work\解壓 測試\Start.ps1" 'Window'
} finally {
    $env:HistoryDirectory = $oldHistory
    if ((Test-Path -LiteralPath $work) -and (Resolve-Path -LiteralPath $work).Path -eq $work -and
        (Split-Path $work -Parent) -eq $tempRoot) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
