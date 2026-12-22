param([switch]$WithStation)
$ErrorActionPreference = 'Stop'
$sim = $server = $station = $null
Push-Location $PSScriptRoot
try {
    dotnet build SCADA.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $sim = Start-Process -FilePath '.\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe' -ArgumentList '--live' -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 800
    if ($sim.HasExited) { throw 'Simulator failed to start. Check port 15020.' }
    $server = Start-Process -FilePath '.\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe' -WindowStyle Hidden -PassThru -WorkingDirectory "$PSScriptRoot\src\Scada.Server"
    $ready = $false
    for ($attempt = 0; $attempt -lt 20; $attempt++) {
        Start-Sleep -Milliseconds 400
        if ($server.HasExited) { throw 'Server failed to start. Check port 15030.' }
        try {
            $snapshot = Invoke-RestMethod 'http://127.0.0.1:15030/api/latest' -TimeoutSec 2
            if ($snapshot.readings.Count -eq 45) { $ready = $true; break }
        } catch { continue }
    }
    if (!$ready) { throw 'SCADA server did not publish data.' }
    if ($WithStation) {
        $station = Start-Process -FilePath '.\src\Plant.Station\bin\Debug\net10.0-windows\Plant.Station.exe' -WindowStyle Normal -PassThru
    }
    Write-Host 'Close the overview to end this demo.'
    Start-Process -FilePath '.\src\Scada.Hmi\bin\Debug\net10.0-windows\Scada.Hmi.exe' -WindowStyle Normal -Wait
} finally {
    if ($station -and !$station.HasExited) { $null = $station.CloseMainWindow() }
    if ($server -and !$server.HasExited) { $server.Kill() }
    if ($sim -and !$sim.HasExited) { $sim.Kill() }
    Pop-Location
}
