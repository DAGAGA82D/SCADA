# 展示包冒煙測試：啟動發佈後的模擬器與伺服器，確認能採集到 45 筆正常讀值，並能正常停止。
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Plant.Simulator,Scada.Server -ErrorAction SilentlyContinue) { throw '請先關閉執行中的示範程式。' }
$Package = (Resolve-Path $Package).Path
$oldDirectory = $env:HistoryDirectory
$folder = Join-Path ([IO.Path]::GetTempPath()) ('scada-package-' + [guid]::NewGuid())
$env:HistoryDirectory = $folder
$sim = $server = $null
$stopName = 'Local\ScadaStop-' + [guid]::NewGuid()
$stopEvent = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::ManualReset, $stopName)
try {
    $sim = Start-Process "$Package\Plant.Simulator\Plant.Simulator.exe" '--live' -WindowStyle Hidden -PassThru
    $server = Start-Process "$Package\Scada.Server\Scada.Server.exe" "--StopEventName=$stopName" -WorkingDirectory "$Package\Scada.Server" -WindowStyle Hidden -PassThru
    $good = 0
    for ($i = 0; $i -lt 60 -and $good -ne 45; $i++) {
        Start-Sleep -Milliseconds 500
        if ($sim.HasExited -or $server.HasExited) { throw '展示包程式意外結束' }
        try { $good = @((Invoke-RestMethod 'http://127.0.0.1:15030/api/latest' -TimeoutSec 2).readings | Where-Object quality -eq 0).Count }
        catch { continue }
    }
    if ($good -ne 45) { throw "只收到 $good 筆正常讀值" }
    Write-Output 'OK 展示包收到 45 筆正常讀值'
    # 與 Start.ps1 相同的停止方式：伺服器要在 5 秒內自行結束，不靠強制終止。
    $null = $stopEvent.Set()
    if (!$server.WaitForExit(5000)) { throw '伺服器收到停止訊號後，5 秒內沒有結束' }
    Write-Output 'OK 伺服器收到訊號後正常停止'
} finally {
    $env:HistoryDirectory = $oldDirectory
    foreach ($proc in $server, $sim) { if ($proc -and !$proc.HasExited) { Stop-Process -InputObject $proc; $proc.WaitForExit() } }
    $stopEvent.Dispose()
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
