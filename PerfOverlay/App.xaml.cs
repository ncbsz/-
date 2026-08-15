using System.Windows;

namespace PerfOverlay;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 捕获未处理异常，避免悬浮窗因单次传感器读取失败而崩溃
        DispatcherUnhandledException += (_, args) =>
        {
            System.Diagnostics.Debug.WriteLine($"[Unhandled] {args.Exception}");
            args.Handled = true;
        };
    }
}
