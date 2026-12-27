param([switch]$WithStation)
$ErrorActionPreference = 'Stop'
$sim = $server = $station = $hmi = $null
# 具名事件用來通知伺服器正常停止。名稱每次不同，只有目前使用者的程式能觸發。
$stopName = 'Local\ScadaStop-' + [guid]::NewGuid()
$stopEvent = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::ManualReset, $stopName)
# Job Object 把程式綁成一組。直接關掉命令視窗時 finally 不會執行，
# 但 Windows 會收回這個腳本持有的群組，並結束組內所有程式，不會留在背景占用連接埠。
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public sealed class ScadaJob : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    IntPtr job;
    public ScadaJob()
    {
        job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        // 0x2000 = KILL_ON_JOB_CLOSE；9 = JobObjectExtendedLimitInformation。
        var limits = new Limits { Flags = 0x2000 };
        if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(typeof(Limits)))) throw new Win32Exception();
    }
    public void Add(IntPtr process)
    {
        if (!AssignProcessToJobObject(job, process)) throw new Win32Exception();
    }
    public void Dispose()
    {
        if (job != IntPtr.Zero) CloseHandle(job);
        job = IntPtr.Zero;
    }
}
'@
$job = New-Object ScadaJob
Push-Location $PSScriptRoot
try {
    # 編譯完不保留 .NET Host 背景程序。
    dotnet build SCADA.slnx --disable-build-servers
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $sim = Start-Process -FilePath '.\src\Plant.Simulator\bin\Debug\net10.0\Plant.Simulator.exe' -ArgumentList '--live' -WindowStyle Hidden -PassThru
    $job.Add($sim.Handle)
    Start-Sleep -Milliseconds 800
    if ($sim.HasExited) { throw 'Simulator failed to start. Check port 15020.' }
    $server = Start-Process -FilePath '.\src\Scada.Server\bin\Debug\net10.0\Scada.Server.exe' -ArgumentList "--StopEventName=$stopName" -WindowStyle Hidden -PassThru -WorkingDirectory "$PSScriptRoot\src\Scada.Server"
    $job.Add($server.Handle)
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
        $job.Add($station.Handle)
    }
    Write-Host 'Close the overview to end this demo.'
    $hmi = Start-Process -FilePath '.\src\Scada.Hmi\bin\Debug\net10.0-windows\Scada.Hmi.exe' -WindowStyle Normal -PassThru
    $job.Add($hmi.Handle)
    # 分段等待，按 Ctrl+C 才能中斷並執行下面的收尾。
    while (!$hmi.WaitForExit(500)) { }
} finally {
    if ($station -and !$station.HasExited) { $null = $station.CloseMainWindow() }
    if ($server -and !$server.HasExited) {
        # 先請伺服器把還沒寫入的歷史與警報存完，最多等 5 秒，仍未結束才強制終止。
        $null = $stopEvent.Set()
        if (!$server.WaitForExit(5000)) {
            Write-Warning '伺服器未在 5 秒內停止，已強制終止，最後幾筆資料可能遺失。'
            $server.Kill()
        }
    }
    if ($sim -and !$sim.HasExited) { $sim.Kill() }
    # 等教官站自己關完視窗。最多等 3 秒，仍未結束就由下一行收回群組時終止。
    if ($station) { $null = $station.WaitForExit(3000) }
    $job.Dispose()
    $stopEvent.Dispose()
    Pop-Location
}
