using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

// 啟動腳本用 Add-Type 載入這個檔案。Windows PowerShell 5.1 只支援 C# 5 語法。
// Job Object 是 Windows 的程序群組。腳本結束時，Windows 會收回群組並結束組內所有程式，
// 所以就算命令視窗被直接關掉、finally 沒有執行，也不會有程式留在背景占用連接埠。
public sealed class LauncherJob : IDisposable
{
    const uint KillOnJobClose = 0x2000;
    const int ExtendedLimitInformation = 9;
    const uint CtrlCloseEvent = 2;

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

    delegate bool ConsoleHandler(uint kind);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr security, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleCtrlHandler(ConsoleHandler handler, bool add);

    IntPtr job;
    ConsoleHandler handler; // 保留參考，避免 Windows 呼叫前就被記憶體回收。

    public LauncherJob()
    {
        job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw new Win32Exception();
        var limits = new Limits { Flags = KillOnJobClose };
        if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(Limits))))
            throw new Win32Exception();
    }

    public void Add(Process process)
    {
        if (AssignProcessToJobObject(job, process.Handle)) return;
        var error = new Win32Exception();
        // 已經結束的程式不能加入群組，交給腳本後面的檢查說明原因。
        if (!process.WaitForExit(500)) throw error;
    }

    // 命令視窗被關掉時，先請伺服器存完資料。Windows 約 5 秒後會強制結束腳本，所以只等 4 秒。
    public void StopOnClose(EventWaitHandle stop, Process server)
    {
        handler = kind =>
        {
            if (kind == CtrlCloseEvent)
            {
                stop.Set();
                server.WaitForExit(4000);
            }
            return false; // 其餘照系統原本的方式處理。
        };
        if (!SetConsoleCtrlHandler(handler, true)) throw new Win32Exception();
    }

    public void Dispose()
    {
        if (handler != null) SetConsoleCtrlHandler(handler, false);
        handler = null;
        if (job != IntPtr.Zero) CloseHandle(job);
        job = IntPtr.Zero;
    }
}
