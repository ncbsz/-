namespace PerfOverlay.Models;

/// <summary>内存清理结果。</summary>
public readonly record struct MemoryCleanResult(long ReleasedBytes)
{
    public double ReleasedGB => ReleasedBytes / 1024.0 / 1024.0 / 1024.0;

    public string ReleasedText => ReleasedGB >= 0.01
        ? $"已释放 {ReleasedGB:0.0} GB 内存"
        : "系统内存已处于较优状态";
}
