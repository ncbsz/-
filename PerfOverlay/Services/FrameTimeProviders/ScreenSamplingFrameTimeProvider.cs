using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using PerfOverlay.Interop;

namespace PerfOverlay.Services.FrameTimeProviders;

/// <summary>
/// 窗口合成帧率检测（无 PresentMon 时的兜底方案）：通过"逐帧合成检测"估算当前前台窗口 FPS 与 1%/0.1% Low。
///
/// 算法：以 1ms 间隔（配合 timeBeginPeriod(1) 提升系统时钟精度）对前台窗口局部区域截屏并计算像素指纹，
/// 当指纹发生变化即判定"完成了一帧合成"，相邻两次合成之间的间隔即该帧的帧时间。
/// 把每一帧的帧时间送入 FrameTimeStats，从而得到真实的平均 FPS 与 1%/0.1% Low（不再是估算模式下 Low=平均的占位）。
///
/// 固有局限：
///  1) 可分辨上限由采样率决定（理论 ~1000Hz，实际受显示器刷新率与 GDI 回读速度限制）；
///  2) 完全静止的画面（暂停帧）无像素变化 → 读成 0；
///  3) 独占全屏游戏绕过桌面合成，CopyFromScreen 可能取到黑屏 → 读数偏低。
/// 此类场景请使用 PresentMon（真实帧率，含独占全屏）。
///
/// 为避免过度采样自身，采样块主动避开悬浮窗矩形区域。
/// </summary>
public sealed class ScreenSamplingFrameTimeProvider : IFrameTimeProvider, IDisposable
{
    public FrameTimeStats Stats { get; } = new();
    public string SourceDescription => $"窗口合成帧率(估算) · {_targetName}";

    private readonly IntPtr _targetHwnd;
    private readonly string _targetName;
    private readonly Func<Rect?> _getOverlayRect;
    private CancellationTokenSource? _cts;
    private bool _started;
    private bool _timerBoosted;

    // 采样间隔 1ms（配合 timeBeginPeriod(1) 提升系统时钟精度）→ 理论 ~1000Hz 采样上限，
    // 不再人为 60Hz 封顶；实际可分辨帧率由显示器刷新率与 GDI 回读速度决定，CPU 占用相应升高。
    private const int SampleIntervalMs = 1;
    // 单帧间隔超过该值视为"画面静止/暂停"，不计入帧时间（避免把长停顿当成一帧超长帧，污染 1% Low）。
    private const double MaxFrameMs = 1000.0;

    // 单次截屏区域尺寸：只截一个较小的矩形（而非每帧多次截屏），把 GDI 调用从 4 次降为 1 次，
    // 显著提升采样率，从而能检测到高帧率。区域横跨窗口中部以覆盖更多变化内容。
    private const int CaptureMaxW = 256;
    private const int CaptureH = 64;
    private const int GridCols = 4;
    private const int GridRows = 2;
    private const int BlockPx = 8;

    public ScreenSamplingFrameTimeProvider(IntPtr targetHwnd, string targetName, Func<Rect?> getOverlayRect)
    {
        _targetHwnd = targetHwnd;
        _targetName = targetName;
        _getOverlayRect = getOverlayRect;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;
        // 提升系统时钟精度到 1ms，使 Thread.Sleep(1) 真正按 ~1ms 休眠（否则 Windows 默认 ~15ms 粒度，
        // 等于变相把采样间隔锁回 60Hz）。结束时必须还原，避免长期拖高全局时钟分辨率。
        if (TimeBeginPeriod(1) == 0) _timerBoosted = true;
        _cts = new CancellationTokenSource();
        Task.Run(() => SamplingLoop(_cts.Token));
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", SetLastError = true)]
    private static extern uint TimeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod", SetLastError = true)]
    private static extern uint TimeEndPeriod(uint uPeriod);

    private void SamplingLoop(CancellationToken ct)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        uint lastHash = 0;
        long lastFrameTick = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                long now = stopwatch.ElapsedMilliseconds;
                if (SampleFrameHash(out uint hash) && hash != 0)
                {
                    // 像素指纹发生变化 = 完成一次新帧合成。本次与上一帧的间隔即该帧的帧时间。
                    if (lastHash != 0 && hash != lastHash && lastFrameTick > 0)
                    {
                        double intervalMs = now - lastFrameTick;
                        if (intervalMs > 0 && intervalMs <= MaxFrameMs)
                            Stats.AddFrameTime(intervalMs);
                    }
                    if (lastHash != 0 && hash != lastHash)
                        lastFrameTick = now;
                    lastHash = hash;
                }
            }
            catch { /* 截屏异常（如窗口最小化/黑屏）忽略，保持上一读数 */ }

            try { Thread.Sleep(SampleIntervalMs); }
            catch (ThreadInterruptedException) { break; }
        }
    }

    /// <returns>是否成功取得采样区域；false 表示目标窗口不可采。</returns>
    private bool SampleFrameHash(out uint hash)
    {
        hash = 0;
        if (!NativeMethods.GetWindowRect(_targetHwnd, out var r)) return false;
        var rect = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        int capW = Math.Min((int)rect.Width, CaptureMaxW);
        int capH = Math.Min((int)rect.Height, CaptureH);
        if (capW < BlockPx || capH < BlockPx || !NativeMethods.IsWindowVisible(_targetHwnd))
            return false;

        // 采样矩形置于窗口中部，并避开悬浮窗（其自身数字变化会伪造帧）。
        int capX = (int)(rect.X + (rect.Width - capW) / 2);
        int capY = (int)(rect.Y + (rect.Height - capH) / 2);
        var cap = new Rect(capX, capY, capW, capH);
        var overlay = _getOverlayRect();
        if (overlay is { } ov && cap.IntersectsWith(ov))
        {
            // 上移避开；若移到窗口外则改下移。
            int shiftedY = (int)(ov.Top - capH - 4);
            capY = shiftedY >= rect.Y ? shiftedY : (int)(ov.Bottom + 4);
            cap = new Rect(capX, capY, capW, capH);
        }

        // 关键优化：整段采样只做一次 CopyFromScreen，后续指纹计算全部基于内存位图，
        // 把原本 4 次 GDI 截屏的耗时压到 1 次，采样率从约 22Hz 提升到数百 Hz。
        using var bmp = new Bitmap(capW, capH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(capX, capY, 0, 0, new System.Drawing.Size(capW, capH));

        var data = bmp.LockBits(new Rectangle(0, 0, capW, capH), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            int bytes = stride * capH;
            var buf = new byte[bytes];
            Marshal.Copy(data.Scan0, buf, 0, bytes);

            uint combined = 0;
            for (int i = 0; i < GridCols; i++)
            {
                for (int j = 0; j < GridRows; j++)
                {
                    int px = (capW - BlockPx) * i / (GridCols - 1);
                    int py = (capH - BlockPx) * j / (GridRows - 1);
                    uint h = BlockHash(buf, stride, px, py);
                    combined = combined * 31 + h + 1;
                }
            }
            hash = combined;
            return true;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>在已截屏的内存位图上，对一小块 8x8 像素计算指纹。</summary>
    private static uint BlockHash(byte[] buf, int stride, int px, int py)
    {
        uint h = 0;
        for (int y = 0; y < BlockPx; y++)
        {
            int row = (py + y) * stride;
            for (int x = 0; x < BlockPx; x++)
            {
                int idx = row + (px + x) * 4;
                h ^= (uint)(buf[idx] | (buf[idx + 1] << 8) | (buf[idx + 2] << 16) | (buf[idx + 3] << 24));
                h = (h << 3) | (h >> 29);
            }
        }
        return h;
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { /* ignore */ }
        _cts = null;
        if (_timerBoosted) { TimeEndPeriod(1); _timerBoosted = false; }
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
