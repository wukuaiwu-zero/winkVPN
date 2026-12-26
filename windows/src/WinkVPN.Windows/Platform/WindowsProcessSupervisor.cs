using System.Diagnostics;
using System.Runtime.InteropServices;
using WinkVPN.Core.Runner;

namespace WinkVPN.Windows.Platform;

public sealed class WindowsProcessSupervisor : IProcessSupervisor
{
    private readonly object _consoleLock = new();

    public Action StartManagedCore(Process process)
    {
        var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
            throw new InvalidOperationException($"创建 JobObject 失败 (err={Marshal.GetLastWin32Error()})");

        var limits = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            NativeMethods.CloseHandle(job);
            throw new InvalidOperationException($"配置 JobObject 失败 (err={Marshal.GetLastWin32Error()})");
        }

        if (!process.Start())
        {
            NativeMethods.CloseHandle(job);
            throw new InvalidOperationException("启动 sing-box 进程失败");
        }

        if (!NativeMethods.AssignProcessToJobObject(job, process.Handle))
        {
            NativeMethods.CloseHandle(job);
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new InvalidOperationException($"无法托管 sing-box 进程 (err={Marshal.GetLastWin32Error()})");
        }

        // Guard CloseHandle with Interlocked.Exchange so the release callback is strictly idempotent.
        var handle = job;
        return () =>
        {
            var h = Interlocked.Exchange(ref handle, IntPtr.Zero);
            if (h != IntPtr.Zero) NativeMethods.CloseHandle(h);
        };
    }

    public bool TryGracefulInterrupt(Process process)
    {
        lock (_consoleLock)
        {
            try
            {
                if (process.HasExited) return true;
                var pid = (uint)process.Id;
                // Only signal if we successfully attach exclusively to the child's console;
                // never send Ctrl events into an inherited parent console (ERROR_ACCESS_DENIED).
                if (!NativeMethods.AttachConsole(pid))
                    return false;
                try
                {
                    // Ignore CTRL+C in our own process while broadcasting CTRL_C_EVENT to sing-box's console.
                    NativeMethods.SetConsoleCtrlHandler(IntPtr.Zero, true);
                    try
                    {
                        return NativeMethods.GenerateConsoleCtrlEvent(NativeMethods.CTRL_C_EVENT, 0);
                    }
                    finally
                    {
                        NativeMethods.FreeConsole();
                        NativeMethods.SetConsoleCtrlHandler(IntPtr.Zero, false);
                    }
                }
                catch
                {
                    try { NativeMethods.FreeConsole(); } catch { }
                    try { NativeMethods.SetConsoleCtrlHandler(IntPtr.Zero, false); } catch { }
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
