$WithStation = $true
$ErrorActionPreference = 'Stop'
$sim = $server = $station = $null
Push-Location $PSScriptRoot
try {


    $sim = Start-Process -FilePath '.\Plant.Simulator\Plant.Simulator.exe' -ArgumentList '--live' -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 800
    if ($sim.HasExited) { throw 'Simulator failed to start. Check port 15020.' }
    $server = Start-Process -FilePath '.\Scada.Server\Scada.Server.exe' -WindowStyle Hidden -PassThru -WorkingDirectory "$PSScriptRoot\Scada.Server"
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
        $station = Start-Process -FilePath '.\Plant.Station\Plant.Station.exe' -WindowStyle Normal -PassThru
    }
    Write-Host 'Close the overview to end this demo.'
    Start-Process -FilePath '.\Scada.Hmi\Scada.Hmi.exe' -WindowStyle Normal -Wait
} finally {
    if ($station -and !$station.HasExited) { $null = $station.CloseMainWindow() }
    if ($server -and !$server.HasExited) { $server.Kill() }
    if ($sim -and !$sim.HasExited) { $sim.Kill() }
    Pop-Location
}
