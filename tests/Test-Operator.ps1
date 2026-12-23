$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if (Get-Process -Name Plant.Simulator,Scada.Server,Scada.Hmi,Plant.Station -ErrorAction SilentlyContinue) {
    throw 'Close existing demo first'
}
$sim=$server=$hmi=$null
$oldDirectory=$env:HistoryDirectory
$folder=Join-Path $env:TEMP ([guid]::NewGuid().ToString())
$env:HistoryDirectory=$folder
$descendants=[System.Windows.Automation.TreeScope]::Descendants
$element=[System.Windows.Automation.AutomationElement]

function Find-OperatorElement($root,$key,[switch]$ByName) {
    $property=if($ByName){$element::NameProperty}else{$element::AutomationIdProperty}
    $condition=[System.Windows.Automation.PropertyCondition]::new($property,$key)
    $root.FindFirst($descendants,$condition)
}
function Wait-OperatorElement($key,[switch]$ByName) {
    for($i=0;$i -lt 40;$i++){
        $item=Find-OperatorElement $window $key -ByName:$ByName
        if($item -and $item.Current.IsEnabled -and !$item.Current.IsOffscreen){ return $item }
        Start-Sleep -Milliseconds 200
    }
    throw "Missing UI element $key"
}
function Invoke-OperatorButton($key){
    $button=Wait-OperatorElement $key
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 250
}
function Set-OperatorInput($key,$inputText) {
    $field=Wait-OperatorElement $key
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($inputText)
}
function Test-LoadRequest($value,$expected) {
    Set-OperatorInput 'Desired' $value
    Invoke-OperatorButton 'SendCommand'
    $dialog=$null
    for($i=0;$i -lt 20;$i++) {
        $dialog=Find-OperatorElement $window '確認機組操作' -ByName
        if(!$dialog){
            $match=[System.Windows.Automation.PropertyCondition]::new($element::NameProperty,'確認機組操作')
            $dialog=$element::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children,$match)
        }
        if($dialog -and $dialog.Current.ProcessId -eq $hmi.Id){break}
        Start-Sleep -Milliseconds 200
    }
    if(!$dialog -or $dialog.Current.ProcessId -ne $hmi.Id){throw 'Confirmation dialog not found'}
    $yes=Find-OperatorElement $dialog 'ConfirmSend'
    if(!$yes){throw 'Confirmation button not found'}
    $yes.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    for($i=0;$i -lt 25;$i++){
        $result=Find-OperatorElement $window 'Feedback'
        if($result -and $result.Current.Name.Contains($expected)){return}
        Start-Sleep -Milliseconds 200
    }
    throw "Missing command result for $value MW"
}
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $sim=Start-Process -FilePath .\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe -ArgumentList '--live' -WindowStyle Hidden -PassThru
    $server=Start-Process -FilePath .\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe -WorkingDirectory (Join-Path $PWD 'src\Scada.Server') -WindowStyle Hidden -PassThru
    $hmi=Start-Process -FilePath .\src\Scada.Hmi\bin\Debug\net10.0-windows\Scada.Hmi.exe -PassThru -WindowStyle Normal
    # 最多等 20 秒讓視窗出現，較慢的機器不只需要 3 秒。
    for ($i=0; $i -lt 100; $i++) {
        $hmi.Refresh()
        if ($hmi.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    }
    $window=$element::FromHandle($hmi.MainWindowHandle)
    $null=Wait-OperatorElement '併網運轉' -ByName
    if($sim.HasExited -or $server.HasExited){ throw 'Test services are unavailable' }
    $accounts=Join-Path $folder 'accounts.txt'
    $user=Import-Csv -LiteralPath $accounts -Header Name,Secret -Delimiter ([char]9) | Where-Object Name -eq Supervisor
    if(!$user.Secret){throw 'Missing test account'}
    Invoke-OperatorButton 'LoginButton'
    Set-OperatorInput 'Username' 'Supervisor'
    Set-OperatorInput 'Password' $user.Secret
    $user=$null
    Invoke-OperatorButton 'SignIn'
    Invoke-OperatorButton 'ControlButton'
    Test-LoadRequest '1110' '超出範圍'
    Start-Sleep -Milliseconds 1200
    $latest=Invoke-RestMethod 'http://127.0.0.1:15030/api/latest'
    if(($latest.readings | Where-Object tag -eq 'JIC-301.SP').value -ne 100){throw 'Rejected load changed'}
    Write-Output 'OK T10 rejected 1110 MW'
    Test-LoadRequest '90' '回讀一致'
    Start-Sleep -Milliseconds 1500
    $latest=Invoke-RestMethod 'http://127.0.0.1:15030/api/latest'
    if(($latest.readings | Where-Object tag -eq 'JIC-301.SP').value -ne 90){throw 'Missing load readback'}
    Write-Output 'OK 90 MW readback'
    Invoke-OperatorButton 'AuditButton'
    $null=Wait-OperatorElement '400 超出範圍 30 至 100' -ByName
    $null=Wait-OperatorElement '200 控制器已接受，回讀一致' -ByName
    Write-Output 'OK audit records'
    Invoke-OperatorButton 'LoginButton'
    $null=Wait-OperatorElement '訪客　唯讀' -ByName
    Write-Output 'OK logout'
} finally {
    $user=$null
    $env:HistoryDirectory=$oldDirectory
    foreach($proc in @($hmi,$server,$sim)){
        if($proc -and !$proc.HasExited){Stop-Process -InputObject $proc; $proc.WaitForExit()}
    }
    if(Test-Path -LiteralPath $folder) {
        $resolved=(Resolve-Path -LiteralPath $folder).Path
        if((Split-Path $resolved -Parent) -eq $env:TEMP.TrimEnd('\') -and $resolved -eq $folder){
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    Pop-Location
}
