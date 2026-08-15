using System.Diagnostics;
using System.Runtime.InteropServices;
using PerfOverlay.Models;

namespace PerfOverlay.Services;

/// <summary>
/// 一键内存清理：调用 Win32 EmptyWorkingSet 修剪各进程空闲工作集。
///
/// 安全设计：
///  1) 冷却时间(Cooldown)：防止频繁点击导致系统 IO 抖动；
///  2) 跳过自身进程，避免悬浮窗自身被误清；
///  3) 受保护的系统进程(OpenProcess 失败)自动跳过；
///  4) 全程异步 + 让出线程，不阻塞 UI。
///
/// 权限：EmptyWorkingSet 需要 PROCESS_SET_QUOTA，配合 app.manifest 的 requireAdministrator。
/// </summary>
public sealed class MemoryCleanerService
{
    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>清理操作冷却时间。</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    private DateTime _lastCleanUtc = DateTime.MinValue;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr min, IntPtr max);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    public bool IsInCooldown => CooldownRemaining > TimeSpan.Zero;

    public TimeSpan CooldownRemaining
    {
        get
        {
            var left = Cooldown - (DateTime.UtcNow - _lastCleanUtc);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// 执行内存清理，返回释放的字节数。
    /// </summary>
    /// <exception cref="InvalidOperationException">冷却中。</exception>
    public async Task<MemoryCleanResult> CleanAsync(IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (IsInCooldown)
            throw new InvalidOperationException($"清理冷却中，请 {CooldownRemaining.TotalSeconds:0} 秒后再试");

        _lastCleanUtc = DateTime.UtcNow;
        long released = 0;

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch { processes = Array.Empty<Process>(); }

        int n = processes.Length;
        await Task.Yield();

        for (int i = 0; i < n; i++)
        {
            ct.ThrowIfCancellationRequested();

            using var p = processes[i];
            try
            {
                if (p.Id == Environment.ProcessId) continue; // 跳过自身

                long before = p.WorkingSet64;

                IntPtr h = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                if (h == IntPtr.Zero) continue;
                try
                {
                    // 首选 EmptyWorkingSet；失败时用 SetProcessWorkingSetSize(-1,-1) 修剪到最小
                    if (!EmptyWorkingSet(h))
                        SetProcessWorkingSetSize(h, new IntPtr(-1), new IntPtr(-1));
                }
                finally
                {
                    CloseHandle(h);
                }

                p.Refresh();
                long after = p.WorkingSet64;
                released += Math.Max(0, before - after);
            }
            catch { /* 受保护进程忽略 */ }

            progress?.Report((i + 1) * 100 / n);

            // 每 32 个进程让出一次，避免长时间占用线程
            if ((i & 31) == 0)
                await Task.Yield();
        }

        return new MemoryCleanResult(released);
    }
}
