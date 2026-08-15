using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace PerfOverlay.Services.FrameTimeProviders;

/// <summary>
/// 通过 PresentMon 采集指定进程的真实帧时间（含 1% / 0.1% Low）。
///
/// 实现策略：以「流式 CSV 输出」方式启动 PresentMon.exe 并解析其标准输出，
/// 相比脆弱的 P/Invoke（PresentMonAPI2.dll 导出签名随版本变化），CLI 流式输出
/// 的 CSV 列是稳定、官方文档化的接口，兼容性最好。
///
/// 关键列：MsBetweenPresents（两次 Present 之间的间隔，毫秒），FPS = 1000 / ms。
///
/// 注意：
///  - 任意版本都没有 `--streaming` 参数，旧代码传它会导致 PresentMon 打印用法并直接退出；
///    本实现已移除，并加 `--no_console_stats` 保持 stdout 仅含 CSV、`--terminate_on_proc_exit` 让目标退出即停。
///  - 列名 MsBetweenPresents 在 1.x 与现代 2.x 中均存在，无需额外版本参数。
/// </summary>
public sealed class PresentMonFrameTimeProvider : IFrameTimeProvider, IDisposable
{
    public FrameTimeStats Stats { get; } = new();

    private readonly string _presentMonPath;
    private string? _currentProcessName;
    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private Task? _errTask;
    private bool _disposed;

    public string SourceDescription => $"PresentMon · {(_currentProcessName ?? "全部进程")}";

    public bool HasExited => _process is { HasExited: true };

    public PresentMonFrameTimeProvider(string presentMonPath)
    {
        _presentMonPath = presentMonPath;
    }

    /// <summary>启动 / 重启采集（幂等）。processName 为 null 表示采集全部进程。</summary>
    public void Start(string? processName)
    {
        Stop();
        if (!File.Exists(_presentMonPath))
            throw new FileNotFoundException("未找到 PresentMon.exe", _presentMonPath);

        // PresentMon 的 --process_name 按「可执行文件名（含 .exe 扩展名）」精确匹配，
        // 而 System.Diagnostics.Process.ProcessName 返回的是不带扩展名的进程名（如 "game"）。
        // 若直接传不带扩展名的名字，PresentMon 2.x 匹配不到目标进程：既不采集任何帧，
        // 又会因为 --terminate_on_proc_exit 找不到目标进程而立即退出，导致 FPS 永远读不到。
        // 这里补全省份名（确保以 .exe 结尾）后再下发。
        _currentProcessName = NormalizeExeName(processName);
        var psi = new ProcessStartInfo
        {
            FileName = _presentMonPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // --output_stdout：结果持续写到 stdout（流式，无需 --streaming）；
        // --no_console_stats：不打印交互式统计表，保证 stdout 仅含 CSV；
        // --terminate_on_proc_exit：目标进程退出时自动结束本会话。
        psi.ArgumentList.Add("--output_stdout");
        psi.ArgumentList.Add("--no_console_stats");
        psi.ArgumentList.Add("--terminate_on_proc_exit");
        if (!string.IsNullOrWhiteSpace(_currentProcessName))
        {
            psi.ArgumentList.Add("--process_name");
            psi.ArgumentList.Add(_currentProcessName);
        }

        _process = Process.Start(psi) ?? throw new InvalidOperationException("启动 PresentMon 失败");
        _cts = new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoop(_cts.Token));
        // 异步排空 stderr，避免子进程因缓冲写满而阻塞。
        _errTask = Task.Run(() => DrainErrors(_cts.Token));
    }

    /// <summary>接口约定的无参启动：采集全部进程。</summary>
    public void Start() => Start(null);

    public void Stop()
    {
        _cts?.Cancel();
        try { _process?.Kill(entireProcessTree: true); } catch { /* ignore */ }
        _process = null;
    }

    private void ReadLoop(CancellationToken ct)
    {
        if (_process is null) return;
        var headerParsed = false;
        var msBetweenIdx = -1;

        string? line;
        while (!ct.IsCancellationRequested && (line = _process.StandardOutput.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (!headerParsed)
            {
                // 某些版本可能在 CSV 表头前输出一句状态/版本信息，因此不假设首行即表头，
                // 扫描到包含目标列的表头行为止。
                var header = SplitCsv(line);
                msBetweenIdx = IndexOf(header, "MsBetweenPresents");
                if (msBetweenIdx >= 0)
                {
                    headerParsed = true;
                    continue;
                }
                continue;
            }

            var cols = SplitCsv(line);
            if (msBetweenIdx < 0 || msBetweenIdx >= cols.Length) continue;

            if (double.TryParse(cols[msBetweenIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)
                && ms > 0)
            {
                Stats.AddFrameTime(ms);
            }
        }
    }

    private void DrainErrors(CancellationToken ct)
    {
        try
        {
            var stream = _process?.StandardError;
            if (stream is null) return;
            while (!ct.IsCancellationRequested && stream.ReadLine() is not null) { /* discard */ }
        }
        catch { /* ignore */ }
    }

    private static string[] SplitCsv(string line)
        => line.Split(',', StringSplitOptions.TrimEntries);

    /// <summary>
    /// 将进程名规整为 PresentMon 期望的「可执行文件名（含 .exe）」。
    /// 接收来自 Process.ProcessName（无扩展名）或完整路径，统一返回 "name.exe"。
    /// 返回 null 表示无有效名称（采集全部进程）。
    /// </summary>
    private static string? NormalizeExeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var file = Path.GetFileName(name.Trim());
        if (file.Length == 0) return null;
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            file += ".exe";
        return file;
    }

    private static int IndexOf(string[] header, string name)
    {
        for (int i = 0; i < header.Length; i++)
            if (string.Equals(header[i], name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _process?.Dispose();
        _cts?.Dispose();
    }
}
