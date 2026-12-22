$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (Get-Process -Name Plant.Simulator,Scada.Server,Scada.Hmi,Plant.Station -ErrorAction SilentlyContinue) { throw 'Close existing demo first' }
$sim=$server=$station=$hmi=$null
$oldDirectory=$env:HistoryDirectory
$env:HistoryDirectory=Join-Path $env:TEMP ([guid]::NewGuid().ToString())
function Start-TestSim {Start-Process -FilePath .\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe -ArgumentList '--live' -WindowStyle Hidden -PassThru}
# 工作目錄與 Start-M3.ps1 相同，伺服器才會讀到 appsettings.json。
function Start-TestServer {Start-Process -FilePath .\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe -WorkingDirectory (Join-Path $PWD 'src\Scada.Server') -WindowStyle Hidden -PassThru}
function Find-Ui($proc,$name){
    $proc.Refresh()
    $window=[System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
    $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name)
    $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
}
function Invoke-StationButton($name){
    $button=Find-Ui $station $name
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 900
}
function Confirm-State($name){
    for($i=0;$i -lt 14;$i++){
        if(Find-Ui $hmi $name){Write-Output "OK $name";return}
        Start-Sleep -Milliseconds 500
    }
    throw "Missing $name"
}
try{
    $sim=Start-TestSim
    $server=Start-TestServer
    $station=Start-Process -FilePath .\src\Plant.Station\bin\Debug\net10.0-windows\Plant.Station.exe -PassThru -WindowStyle Normal
    $hmi=Start-Process -FilePath .\src\Scada.Hmi\bin\Debug\net10.0-windows\Scada.Hmi.exe -PassThru -WindowStyle Normal
    Start-Sleep -Seconds 3
    $base='http://127.0.0.1:15030/api'
    if ((Invoke-RestMethod "$base/latest").readings.Count -ne 45) {throw "Missing readings"}
    # appsettings.json 的 AllowedHosts 生效時，非本機主機名稱會被拒絕。
    if ((curl.exe -s -o NUL -w '%{http_code}' -H 'Host: example.com' "$base/latest") -ne '400') {throw "AllowedHosts not applied"}
    Write-Output "OK AllowedHosts"
    Confirm-State '併網運轉'
    Invoke-StationButton '10 ×'
    Invoke-StationButton 'T04　兩台給水泵失效'
    Confirm-State '已跳機'
    Confirm-State '汽鼓水位過低'
    Invoke-StationButton '重置至滿載'
    Confirm-State '併網運轉'
    Stop-Process -InputObject $sim
    Confirm-State '失效'
    Start-Sleep -Seconds 1
    if (@((Invoke-RestMethod "$base/latest").readings | Where-Object quality -eq 1).Count -ne 45) {throw "Expected all readings invalid"}
    $sim=Start-TestSim
    Confirm-State '併網運轉'
    Stop-Process -InputObject $server
    Confirm-State '即時資料失效　正在等待伺服器'
    $server=Start-TestServer
    Confirm-State '併網運轉'
    $history=Invoke-RestMethod "$base/history/JT-301"
    if ($history.value -notcontains 0 -or $history.quality -notcontains 1) {throw "Missing history"}
    $history | ConvertTo-Json -Compress
}finally{
    $env:HistoryDirectory=$oldDirectory
    if($station -and !$station.HasExited){$station.CloseMainWindow()}
    if($hmi -and !$hmi.HasExited){$hmi.CloseMainWindow()}
    if($sim -and !$sim.HasExited){Stop-Process -InputObject $sim}
    if($server -and !$server.HasExited){Stop-Process -InputObject $server}
}
