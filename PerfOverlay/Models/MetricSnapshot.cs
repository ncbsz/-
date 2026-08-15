namespace PerfOverlay.Models;

/// <summary>
/// 一轮采样得到的全部性能指标快照。
/// 所有可空字段表示该传感器在当前硬件上不可用（例如无独显、无温度传感器）。
/// </summary>
public sealed class MetricSnapshot
{
    // ---- CPU ----
    public double CpuUsage { get; set; }          // 整体占用率 0~100
    public double? CpuTemp { get; set; }          // 核心温度 °C
    public double? CpuClock { get; set; }         // 主频 GHz

    // ---- GPU ----
    public double GpuUsage { get; set; }          // 占用率 0~100
    public double? GpuTemp { get; set; }          // 核心温度 °C
    public double GpuMemoryUsedGB { get; set; }   // 已用显存 GB
    public double GpuMemoryTotalGB { get; set; }  // 总显存 GB

    // ---- RAM ----
    public double RamUsedGB { get; set; }
    public double RamTotalGB { get; set; }

    // ---- FPS ----
    public double Fps { get; set; }
    public double Low1Fps { get; set; }           // 1% Low
    public double Low01Fps { get; set; }          // 0.1% Low

    // ---- 磁盘 / 网络 ----
    public double DiskReadMBps { get; set; }
    public double DiskWriteMBps { get; set; }
    public double NetDownMBps { get; set; }
    public double NetUpMBps { get; set; }

    public double RamPercent => RamTotalGB > 0 ? RamUsedGB / RamTotalGB * 100.0 : 0;
    public double GpuMemoryPercent => GpuMemoryTotalGB > 0 ? GpuMemoryUsedGB / GpuMemoryTotalGB * 100.0 : 0;
}
