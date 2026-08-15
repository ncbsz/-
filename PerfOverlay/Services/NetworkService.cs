using System.Net.NetworkInformation;

namespace PerfOverlay.Services;

/// <summary>
/// 网络速率采集：基于 NetworkInterface 计数器差值计算实时上行/下行速率（MB/s）。
/// 不依赖第三方库，且不受防火墙/权限限制。
/// </summary>
public sealed class NetworkService
{
    private long _lastReceived;
    private long _lastSent;
    private DateTime _lastSample = DateTime.MinValue;

    /// <summary>采样一次，返回 (下行 MB/s, 上行 MB/s)。首次调用返回 (0,0) 以建立基准。</summary>
    public (double DownMBps, double UpMBps) Sample()
    {
        long received = 0, sent = 0;

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;

            switch (ni.NetworkInterfaceType)
            {
                case NetworkInterfaceType.Loopback:
                case NetworkInterfaceType.Tunnel:
                case NetworkInterfaceType.Unknown:
                    continue;
            }

            try
            {
                var stats = ni.GetIPv4Statistics();
                received += stats.BytesReceived;
                sent += stats.BytesSent;
            }
            catch { /* 个别虚拟网卡可能抛异常，忽略 */ }
        }

        var now = DateTime.UtcNow;
        if (_lastSample == DateTime.MinValue)
        {
            _lastReceived = received;
            _lastSent = sent;
            _lastSample = now;
            return (0, 0);
        }

        double seconds = (now - _lastSample).TotalSeconds;
        double down = seconds > 0 ? (received - _lastReceived) / seconds : 0;
        double up = seconds > 0 ? (sent - _lastSent) / seconds : 0;

        _lastReceived = received;
        _lastSent = sent;
        _lastSample = now;

        const double mb = 1024.0 * 1024.0;
        return (down / mb, up / mb);
    }
}
