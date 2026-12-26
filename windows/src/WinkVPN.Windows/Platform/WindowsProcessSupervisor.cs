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

        return () => NativeMethods.CloseHandle(job);
    }

    public bool TryGracefulInterrupt(Process process)
    {
        lock (_consoleLock)
        {
            try
            {
                if (process.HasExited) return true;
                var pid = (uint)process.Id;
                var attached = NativeMethods.AttachConsole(pid);
                if (!attached && Marshal.GetLastWin32Error() != NativeMethods.ERROR_ACCESS_DENIED)
                    return false;
                try
                {
                    return NativeMethods.GenerateConsoleCtrlEvent(NativeMethods.CTRL_BREAK_EVENT, pid);
                }
                finally
                {
                    if (attached) NativeMethods.FreeConsole();
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
