using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using PerfOverlay.Interop;

namespace PerfOverlay.Services.FrameTimeProviders;

/// <summary>
/// 前台窗口 FPS 路由提供器：自动锁定"当前前台进程"，并选择最准确的数据源。
///
/// 数据源选择（按优先级）：
///  1) 若程序目录存在 PresentMon.exe：以其 ETW 追踪目标进程的 Present() 调用，
///     解析 MsBetweenPresents → 真实渲染帧率（最准确，含 1% / 0.1% Low）。
///  2) 否则降级为<see cref="ScreenSamplingFrameTimeProvider"/>：对前台窗口截屏采样画面变化，
///     估算帧率（真实测量但带固有局限，已在 UI 明确标注"估算"）。
///
/// 目标进程通过前台窗口句柄发现：GetForegroundWindow → GetWindowThreadProcessId → 进程名。
/// 自身（PerfOverlay）作为前台时保留上一目标，避免自采样。
/// </summary>
public sealed class ForegroundFrameTimeProvider : IFrameTimeProvider, IDisposable
{
    public FrameTimeStats Stats => _active?.Stats ?? _emptyStats;

    public string SourceDescription { get; private set; } = "等待前台窗口…";
    public string TargetName => _targetName;
    // 当前两类数据源（PresentMon 的 MsBetweenPresents、窗口合成逐帧检测）均产出逐帧帧时间，
    // 1%/0.1% Low 真实可用，故不再当作"仅平均帧率的估算"。
    public bool IsEstimate => false;

    /// <summary>数据源切换时触发（供 UI 弹出提示）。参数为可空，null 表示静默。</summary>
    public event Action<string>? StatusChanged;

    private readonly string _presentMonPath;
    private readonly int _ownPid;
    private readonly FrameTimeStats _emptyStats = new();
    private readonly CancellationTokenSource _cts = new();

    private IFrameTimeProvider? _active;
    private PresentMonFrameTimeProvider? _presentMon;
    private ScreenSamplingFrameTimeProvider? _sampler;
    private IntPtr _overlayHwnd;

    private int _targetPid;
    private string _targetName = "";
    private bool _started;

    public ForegroundFrameTimeProvider(string presentMonPath)
    {
        _presentMonPath = presentMonPath;
        _ownPid = Environment.ProcessId;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        // 在 UI 线程取得悬浮窗句柄（供采样器避开自身），后台线程仅用 GetWindowRect 读取。
        if (Application.Current?.MainWindow is { } mw)
            _overlayHwnd = new WindowInteropHelper(mw).Handle;

        Task.Run(() => MonitorLoop(_cts.Token));
    }

    private async Task MonitorLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { UpdateTarget(); }
            catch { /* 前台查询失败忽略，下一轮重试 */ }

            try { await Task.Delay(1000, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void UpdateTarget()
    {
        var (pid, name, hwnd) = GetForegroundProcess();
        bool hasPresentMon = File.Exists(_presentMonPath);

        // 前台是自身/桌面/无效：若上一目标仍在运行则保留，否则提示无目标。
        if (pid <= 0 || pid == _ownPid)
        {
            if (_targetPid > 0 && IsRunning(_targetPid))
                return;

            if (_active is not null || _targetPid != 0)
                SwitchTo("未检测到前台游戏窗口");
            _targetPid = 0;
            _targetName = "";
            return;
        }

        // PresentMon 会话意外退出 → 重新决策（例如降级为采样）。
        if (_active is PresentMonFrameTimeProvider activePm && activePm.HasExited)
            SwitchTo(null);

        // 目标未变化且当前数据源仍有效 → 不重建。
        if (pid == _targetPid && _active is not null)
            return;

        _targetPid = pid;
        _targetName = name;
        SwitchTo(null);

        if (hasPresentMon)
        {
            try
            {
                var pm = new PresentMonFrameTimeProvider(_presentMonPath);
                pm.Start(name);
                _presentMon = pm;
                _active = pm;
                SourceDescription = pm.SourceDescription;
                RaiseStatus($"已接入 PresentMon 监控：{name}");
                return;
            }
            catch
            {
                _presentMon?.Dispose();
                _presentMon = null;
            }
        }

        // 降级：画面采样估算
        var sampler = new ScreenSamplingFrameTimeProvider(hwnd, name, GetOverlayRect);
        sampler.Start();
        _sampler = sampler;
        _active = sampler;
        SourceDescription = sampler.SourceDescription;
        RaiseStatus($"无 PresentMon，启用画面采样估算：{name}");
    }

    private void SwitchTo(string? desc)
    {
        _presentMon?.Stop();
        _presentMon?.Dispose();
        _presentMon = null;
        _sampler?.Stop();
        _sampler?.Dispose();
        _sampler = null;
        _active = null;
        if (desc is not null) SourceDescription = desc;
    }

    private void RaiseStatus(string msg)
        => StatusChanged?.Invoke(msg);

    private static bool IsRunning(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; }
        catch { return false; }
    }

    private static (int Pid, string Name, IntPtr Hwnd) GetForegroundProcess()
    {
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return (0, "", IntPtr.Zero);

        NativeMethods.GetWindowThreadProcessId(hwnd, out int pid);
        if (pid <= 0) return (0, "", IntPtr.Zero);

        try
        {
            using var p = Process.GetProcessById(pid);
            // 跳过自身（按进程名前缀防误判）
            if (p.ProcessName.StartsWith("PerfOverlay", StringComparison.OrdinalIgnoreCase))
                return (0, "", IntPtr.Zero);
            return (pid, p.ProcessName, hwnd);
        }
        catch
        {
            return (0, "", IntPtr.Zero);
        }
    }

    private Rect? GetOverlayRect()
    {
        if (_overlayHwnd == IntPtr.Zero) return null;
        if (!NativeMethods.GetWindowRect(_overlayHwnd, out var r)) return null;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    public void Stop() => SwitchTo("已停止");

    public void Dispose()
    {
        _cts.Cancel();
        Stop();
        _cts.Dispose();
    }
}
