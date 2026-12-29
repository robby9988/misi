using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Windows x64 JOBOBJECT_EXTENDED_LIMIT_INFORMATION and process creation.
public static class LimitedJob
{
    [StructLayout(LayoutKind.Sequential)]
    struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public ulong MinSet, MaxSet;
        public uint MaxProcesses;
        public ulong Affinity;
        public uint Priority, Scheduling;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public ulong ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public uint Pid, Tid;
    }

    [StructLayout(LayoutKind.Sequential, Size = 104)]
    struct StartupInfo { public int Size; }

    [StructLayout(LayoutKind.Sequential)]
    struct Accounting
    {
        public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
        public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool QueryInformationJobObject(IntPtr job, int kind, out Limits limits, int size, IntPtr length);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool QueryInformationJobObject(IntPtr job, int kind, out Accounting stats, int size, IntPtr length);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string exe, System.Text.StringBuilder command, IntPtr pa, IntPtr ta,
        bool inherit, uint flags, IntPtr env, string cwd, ref StartupInfo startup, out ProcessInfo info);
    [DllImport("kernel32", SetLastError = true)]
    static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32")]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("user32")]
    static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")]
    static extern bool GetClientRect(IntPtr window, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    public static int WindowWidth { get; private set; }
    public static int WindowHeight { get; private set; }

    // Each ICO directory entry points to one image embedded in the apphost resources.
    public static int VerifyIcon(string executable, string icon)
    {
        var image = File.ReadAllBytes(executable);
        var ico = File.ReadAllBytes(icon);
        int count = BitConverter.ToUInt16(ico, 4);
        if (count == 0) throw new InvalidDataException("Empty icon");
        for (int index = 0; index < count; ++index)
        {
            int entry = 6 + index * 16;
            int size = BitConverter.ToInt32(ico, entry + 8);
            int offset = BitConverter.ToInt32(ico, entry + 12);
            if (size <= 0 || image.AsSpan().IndexOf(ico.AsSpan(offset, size)) < 0)
                throw new InvalidDataException("Missing embedded brand image " + index);
        }
        return count;
    }

    static void VerifyWindow(uint pid)
    {
        using var process = Process.GetProcessById((int)pid);
        var timer = Stopwatch.StartNew();
        while (!process.WaitForExit(50) && timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            process.Refresh();
            var window = process.MainWindowHandle;
            if (window != IntPtr.Zero && IsWindowVisible(window) && GetClientRect(window, out var rect)
                && rect.Right > 0 && rect.Bottom > 0)
            {
                WindowWidth = rect.Right;
                WindowHeight = rect.Bottom;
                return;
            }
        }
        throw new InvalidOperationException("No visible WinUI window with a nonempty client area");
    }

    static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static ulong Run(string exe, string args, string cwd, bool requireWindow = false)
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        var job = CreateJobObject(IntPtr.Zero, null);
        Check(job != IntPtr.Zero);
        var info = new ProcessInfo();
        try
        {
            // AFFINITY | JOB_MEMORY | KILL_ON_JOB_CLOSE
            var limits = new Limits { Flags = 0x2210, Affinity = 3, JobMemory = 4UL << 30 };
            int size = Marshal.SizeOf<Limits>();
            Check(SetInformationJobObject(job, 9, ref limits, size));
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
            var command = new System.Text.StringBuilder("\"" + exe + "\" " + args);
            Check(CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero, cwd, ref startup, out info));
            if (!AssignProcessToJobObject(job, info.Process))
            {
                var error = new Win32Exception(Marshal.GetLastWin32Error());
                TerminateProcess(info.Process, 1);
                throw error;
            }
            Check(ResumeThread(info.Thread) != uint.MaxValue);
            if (requireWindow) VerifyWindow(info.Pid);
            if (WaitForSingleObject(info.Process, 120000) != 0) throw new TimeoutException(exe);
            Check(GetExitCodeProcess(info.Process, out uint code));
            if (code != 0) throw new InvalidOperationException(exe + " exited " + code);
            Check(QueryInformationJobObject(job, 1, out Accounting stats, Marshal.SizeOf<Accounting>(), IntPtr.Zero));
            if (stats.ActiveProcesses != 0) throw new InvalidOperationException("Job has surviving children");
            Check(QueryInformationJobObject(job, 9, out Limits actual, size, IntPtr.Zero));
            if (actual.JobMemory != limits.JobMemory || actual.Affinity != limits.Affinity ||
                (actual.Flags & limits.Flags) != limits.Flags || actual.PeakJobMemory == 0)
                throw new InvalidOperationException("Job limits or peak unavailable");
            return actual.PeakJobMemory;
        }
        finally
        {
            if (info.Thread != IntPtr.Zero) CloseHandle(info.Thread);
            if (info.Process != IntPtr.Zero) CloseHandle(info.Process);
            CloseHandle(job);
        }
    }
}
