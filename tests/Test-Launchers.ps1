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

# 直接關閉命令視窗時，腳本會被系統終止而來不及收尾。這裡用強制結束腳本來模擬。
function Test-ConsoleClose($script, $arguments = '') {
    $env:HistoryDirectory = Join-Path $work ('history-' + [guid]::NewGuid())
    $launcher = Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$script`" $arguments" -WindowStyle Hidden -PassThru
    try {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            if ($launcher.HasExited) { throw '啟動腳本提早結束' }
            if ($timer.Elapsed.TotalSeconds -gt 120) { throw '未能啟動全部四個程式' }
            Start-Sleep -Milliseconds 250
            $running = @(Get-Process -Name $names -ErrorAction SilentlyContinue)
        } until ($running.Count -eq 4 -and ($running | Where-Object ProcessName -eq 'Scada.Hmi').MainWindowHandle -ne [IntPtr]::Zero)
        Stop-Process -InputObject $launcher
        foreach ($proc in $running) {
            if (!$proc.WaitForExit(5000)) { throw "關閉命令視窗後 $($proc.ProcessName) 仍在執行" }
        }
        Write-Output "PASS 關閉命令視窗後沒有殘留程式 $script"
    } finally {
        if (!$launcher.HasExited) { Stop-Process -InputObject $launcher }
        # 測試開始前已確認沒有同名程式，留下的都是這次啟動的。
        Get-Process -Name $names -ErrorAction SilentlyContinue | Stop-Process
    }
}

try {
    New-Item -ItemType Directory -Path $work | Out-Null
    Test-Launcher $root $true
    Test-ConsoleClose "$root\Start-M3.ps1" '-WithStation'
    & "$root\Publish.ps1" -OutputDirectory $work
    $zip = "$work\SCADA-win-x64.zip"
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash
    if ((Get-Content "$zip.sha256" -Raw).Trim() -ne "$hash  SCADA-win-x64.zip") { throw '校驗檔與 ZIP 不符' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, "$work\解壓 測試")
    Test-Launcher "$work\解壓 測試" $false
    Test-Launcher "$work\解壓 測試" $false '啟動中控室.cmd'
    Test-ConsoleClose "$work\解壓 測試\Start.ps1"
} finally {
    $env:HistoryDirectory = $oldHistory
    if ((Test-Path -LiteralPath $work) -and (Resolve-Path -LiteralPath $work).Path -eq $work -and
        (Split-Path $work -Parent) -eq $tempRoot) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
