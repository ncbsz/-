namespace PerfOverlay.Services.FrameTimeProviders;

/// <summary>
/// 帧时间采集器抽象。实现可来自：
///  - ForegroundFrameTimeProvider：自动锁定前台窗口，优先用 PresentMon 采集真实帧率，
///    无 PresentMon 时降级为画面采样估算；
///  - PresentMonFrameTimeProvider：通过 PresentMon 采集游戏帧时间（含 1%/0.1% Low）；
///  - ScreenSamplingFrameTimeProvider：截屏采样画面变化，估算帧率（无 PresentMon 时的兜底）。
/// </summary>
public interface IFrameTimeProvider
{
    /// <summary>当前统计（可直接读取 Avg FPS / 1% Low / 0.1% Low）。</summary>
    FrameTimeStats Stats { get; }

    /// <summary>启动采集（幂等）。</summary>
    void Start();

    /// <summary>停止采集。</summary>
    void Stop();
}
