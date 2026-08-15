using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using PerfOverlay.Models;

namespace PerfOverlay.Services;

/// <summary>
/// 硬件监控服务：封装 LibreHardwareMonitorLib，读取 CPU / GPU / 内存 / 磁盘传感器。
/// 注意：传感器名称因厂商/驱动而异，此处使用「候选名列表」做健壮匹配，
/// 单块硬件读取失败不会影响整体。
/// </summary>
public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsMotherboardEnabled = true,
        IsControllerEnabled = true,
        IsStorageEnabled = true,
        // 网络改用 System.Net.NetworkInformation，更稳定且无需额外权限
        IsNetworkEnabled = false,
    };

    private List<IHardware> _allHardware = new();
    private bool _isOpen;

    public HardwareMonitorService()
    {
        try
        {
            _computer.Open();
            _allHardware = Flatten(_computer.Hardware).ToList();
            _isOpen = true;
        }
        catch
        {
            _isOpen = false; // 无管理员权限或驱动加载失败时降级为纯软件指标
        }
    }

    /// <summary>同步读取一轮快照（调用方应在后台线程执行）。</summary>
    public MetricSnapshot Read()
    {
        var snap = new MetricSnapshot();
        if (!_isOpen)
        {
            ReadMemoryFallback(snap);
            return snap;
        }

        try
        {
            // 先刷新所有硬件（含子硬件）的传感器值
            foreach (var hw in _allHardware)
                hw.Update();
        }
        catch
        {
            ReadMemoryFallback(snap);
            return snap;
        }

        foreach (var hw in _allHardware)
        {
            try
            {
                switch (hw.HardwareType)
                {
                    case HardwareType.Cpu:           ReadCpu(hw, snap); break;
                    case HardwareType.GpuNvidia:
                    case HardwareType.GpuAmd:
                    case HardwareType.GpuIntel:      ReadGpu(hw, snap); break;
                    case HardwareType.Memory:        ReadMemory(hw, snap); break;
                    case HardwareType.Storage:       ReadStorage(hw, snap); break;
                }
            }
            catch { /* 单硬件失败忽略 */ }
        }

        // LibreHardwareMonitor 未给出内存数据时，用 Win32 兜底
        if (snap.RamTotalGB <= 0)
            ReadMemoryFallback(snap);

        return snap;
    }

    private static IEnumerable<IHardware> Flatten(IEnumerable<IHardware> hardware)
    {
        foreach (var hw in hardware)
        {
            yield return hw;
            foreach (var sub in Flatten(hw.SubHardware))
                yield return sub;
        }
    }

    // ---------- CPU ----------
    private static void ReadCpu(IHardware hw, MetricSnapshot snap)
    {
        snap.CpuUsage = FirstValue(hw, SensorType.Load, "CPU Total", "CPU Package", "Total") ?? 0;

        if (snap.CpuTemp is null)
            snap.CpuTemp = FirstValue(hw, SensorType.Temperature,
                "CPU Package", "Core (Tctl/Tdie)", "Tctl/Tdie", "Core Average", "CPU Core", "Core Max");

        // 主频：对所有物理核心时钟取平均（单位 MHz -> GHz）
        var clocks = hw.Sensors
            .Where(s => s.SensorType == SensorType.Clock
                        && s.Value is > 0
                        && (s.Name.StartsWith("Core #") || s.Name.StartsWith("CPU Core #")))
            .Select(s => (double)s.Value!.Value)
            .ToList();
        if (clocks.Count > 0)
            snap.CpuClock = clocks.Average() / 1000.0;
    }

    // ---------- GPU ----------
    private static void ReadGpu(IHardware hw, MetricSnapshot snap)
    {
        snap.GpuUsage = Math.Max(snap.GpuUsage,
            FirstValue(hw, SensorType.Load, "GPU Core", "D3D 3D", "GPU Utilization", "GPU Core Load") ?? 0);

        if (snap.GpuTemp is null)
            snap.GpuTemp = FirstValue(hw, SensorType.Temperature, "GPU Core", "GPU Hot Spot", "GPU Temperature");

        // 显存：LibreHardwareMonitor 的 SmallData 传感器单位通常为 MB
        double? usedMB = FirstValue(hw, SensorType.SmallData,
            "GPU Memory Used", "GPU Memory Used (Dedicated)", "Dedicated Memory Used", "GPU Dedicated Memory Used");
        double? totalMB = FirstValue(hw, SensorType.SmallData,
            "GPU Memory Total", "GPU Memory Total (Dedicated)", "Dedicated Memory Total", "GPU Dedicated Memory Total");

        if (usedMB is not null) snap.GpuMemoryUsedGB = usedMB.Value / 1024.0;
        if (totalMB is not null) snap.GpuMemoryTotalGB = totalMB.Value / 1024.0;
    }

    // ---------- 内存 ----------
    private static void ReadMemory(IHardware hw, MetricSnapshot snap)
    {
        double? used = FirstValue(hw, SensorType.Data, "Memory Used");
        double? avail = FirstValue(hw, SensorType.Data, "Memory Available");

        if (used is not null) snap.RamUsedGB = used.Value;
        if (avail is not null && used is not null) snap.RamTotalGB = used.Value + avail.Value;
    }

    // ---------- 磁盘 ----------
    private static void ReadStorage(IHardware hw, MetricSnapshot snap)
    {
        double? read = FirstValue(hw, SensorType.Throughput, "Read Rate");
        double? write = FirstValue(hw, SensorType.Throughput, "Write Rate");
        if (read is not null) snap.DiskReadMBps += read.Value / (1024.0 * 1024.0);
        if (write is not null) snap.DiskWriteMBps += write.Value / (1024.0 * 1024.0);
    }

    // ---------- 通用工具 ----------
    private static double? FirstValue(IHardware hw, SensorType type, params string[] names)
    {
        foreach (var s in hw.Sensors)
        {
            if (s.SensorType != type || s.Value is null) continue;
            if (names.Length == 0 || names.Contains(s.Name))
                return s.Value;
        }
        return null;
    }

    // ---------- Win32 内存兜底 ----------
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    private static void ReadMemoryFallback(MetricSnapshot snap)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return;

        const double gb = 1024.0 * 1024.0 * 1024.0;
        snap.RamTotalGB = m.ullTotalPhys / gb;
        snap.RamUsedGB = (m.ullTotalPhys - m.ullAvailPhys) / gb;
    }

    public void Dispose()
    {
        try { _computer.Close(); } catch { /* ignore */ }
    }
}
