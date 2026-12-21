$ErrorActionPreference = 'Stop'
$hostProcess = $null
Push-Location $PSScriptRoot
try {
    dotnet build SCADA.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $hostProcess = Start-Process -FilePath '.\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe' -ArgumentList '--live' -PassThru -WindowStyle Hidden
    Start-Sleep -Milliseconds 800
    if ($hostProcess.HasExited) { throw 'Simulator failed to start. Check port 15020.' }
    Write-Host 'M2 running on 127.0.0.1:15020. Close the station to end this demo.'
    Start-Process -FilePath '.\src\Plant.Station\bin\Debug\net10.0-windows\Plant.Station.exe' -WindowStyle Normal -Wait
} finally {
    if ($hostProcess -and !$hostProcess.HasExited) { $hostProcess.Kill() }
    Pop-Location
}
