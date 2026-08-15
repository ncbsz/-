namespace PerfOverlay.Services.FrameTimeProviders;

/// <summary>
/// 基于最近一段时间窗口内的逐帧帧时间，计算平均 FPS、1% Low、0.1% Low。
/// 1% Low = 将所有帧时间排序后取第 99 百分位帧时间对应的 FPS（数值越低越卡）。
///
/// 设计参考 PresentMonFps 的 FpsCalculator（定长环形缓冲 + (帧数-1)/时间跨度）。
/// 改进为「时间滑动窗口」：
///  - 只保留最近 <see cref="WindowMs"/> 内的帧，旧的卡顿/加载/切换帧自动移出，
///    平均 FPS 反映近期真实表现，不会因一次长卡顿长期虚低（解决"读数不正常"）。
///  - 过滤异常长帧（&gt; <see cref="MaxFrameMs"/>，视为暂停/加载/切场景而非真实渲染帧），
///    避免单帧卡顿污染平均 FPS 与 1%/0.1% Low。
/// 线程安全，可被任意后台线程写入、UI 线程读取。
/// </summary>
public sealed class FrameTimeStats
{
    private readonly object _lock = new();
    // (采集时刻 ms, 帧时间 ms)
    private readonly LinkedList<(long Time, double Ms)> _samples = new();

    /// <summary>滑动窗口长度（毫秒），约覆盖该时长内的帧。</summary>
    private const long WindowMs = 1500;

    /// <summary>超过该帧时间的样本视为「非真实渲染帧」（暂停/加载/切场景），不计入统计。</summary>
    private const double MaxFrameMs = 2000.0;

    public void AddFrameTime(double milliseconds)
    {
        // 跳过非正、NaN 与异常长帧（卡顿/加载），只保留真实渲染帧。
        if (milliseconds <= 0 || double.IsNaN(milliseconds) || milliseconds > MaxFrameMs) return;

        long now = Environment.TickCount64;
        lock (_lock)
        {
            _samples.AddLast((now, milliseconds));
            while (_samples.Count > 0 && now - _samples.First!.Value.Time > WindowMs)
                _samples.RemoveFirst();
        }
    }

    public void Reset()
    {
        lock (_lock) _samples.Clear();
    }

    /// <summary>返回 (平均FPS, 1%LowFPS, 0.1%LowFPS)。样本不足时返回 0。</summary>
    public (double Fps, double Low1, double Low01) GetStats()
    {
        lock (_lock)
        {
            if (_samples.Count < 2) return (0, 0, 0);

            // FPS = 窗口内帧数 / 窗口跨度（秒）。用实际跨度，避免启动初期跨度不足时虚高。
            long span = Environment.TickCount64 - _samples.First!.Value.Time;
            if (span <= 0) span = 1;
            double fps = (_samples.Count - 1) / (span / 1000.0);

            var arr = new double[_samples.Count];
            int i = 0;
            foreach (var s in _samples) arr[i++] = s.Ms;
            Array.Sort(arr);

            double p99  = Percentile(arr, 0.99);
            double p999 = Percentile(arr, 0.999);
            double low1  = p99  > 0 ? 1000.0 / p99  : fps;
            double low01 = p999 > 0 ? 1000.0 / p999 : fps;
            return (fps, low1, low01);
        }
    }

    private static double Percentile(double[] sorted, double q)
    {
        double idx = q * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double frac = idx - lo;
        return sorted[lo] * (1 - frac) + sorted[hi] * frac;
    }
}
