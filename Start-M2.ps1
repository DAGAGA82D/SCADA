$ErrorActionPreference = 'Stop'
$hostProcess = $station = $null
# 把程式綁成一組，命令視窗被直接關掉時也會一起結束。
Add-Type -Path "$PSScriptRoot\docs\LauncherJob.cs"
$job = New-Object LauncherJob
Push-Location $PSScriptRoot
try {
    # 編譯完不保留 .NET Host 背景程序。
    dotnet build SCADA.slnx --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $hostProcess = Start-Process -FilePath '.\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe' -ArgumentList '--live' -PassThru -WindowStyle Hidden
    $job.Add($hostProcess)
    Start-Sleep -Milliseconds 800
    if ($hostProcess.HasExited) { throw 'Simulator failed to start. Check port 15020.' }
    Write-Host 'M2 running on 127.0.0.1:15020. Close the station to end this demo.'
    $station = Start-Process -FilePath '.\src\Plant.Station\bin\Debug\net10.0-windows\Plant.Station.exe' -WindowStyle Normal -PassThru
    $job.Add($station)
    # 分段等待，按 Ctrl+C 才能中斷並執行下面的收尾。
    while (!$station.WaitForExit(500)) { }
} finally {
    if ($station -and !$station.HasExited) { $null = $station.CloseMainWindow(); $null = $station.WaitForExit(3000) }
    if ($hostProcess -and !$hostProcess.HasExited) { $hostProcess.Kill() }
    $job.Dispose()
    Pop-Location
}
