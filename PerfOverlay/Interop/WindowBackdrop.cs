using System.Runtime.InteropServices;

namespace PerfOverlay.Interop;

/// <summary>
/// DWM 桌面窗口管理器扩展：Mica / Acrylic 系统背景、深色模式、圆角。
/// 说明：Mica/Acrylic 由 DWM 合成，仅对「非分层窗口」生效（即 WPF 中
/// AllowsTransparency=False 时）。游戏 Overlay 模式需要 AllowsTransparency=True
/// 以支持鼠标穿透，此时系统背景自动失效，改用 WPF 半透明画刷模拟。
/// </summary>
public static class WindowBackdrop
{
    // DWM 窗口属性编号（见 dwmapi.h / 官方文档）
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;   // 标题栏/系统暗色
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;  // 圆角
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;       // Win11 系统背景

    // DWMWA_SYSTEMBACKDROP_TYPE 取值
    public const int BackdropAuto            = 0;
    public const int BackdropNone            = 1;
    public const int BackdropMica            = 2; // Mica：跟随桌面壁纸的动态材质
    public const int BackdropAcrylic         = 3; // Acrylic：半透明+高斯模糊（聚焦窗口）
    public const int BackdropTabbed           = 4; // Mica Alt（Tabbed 变体）

    // 圆角偏好取值
    public const int CornerDefault = 0;
    public const int CornerDoNotRound = 1;
    public const int CornerRound = 2;
    public const int CornerRoundSmall = 3;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    /// <summary>应用 Win11 系统背景（Mica / Acrylic）。旧系统(返回非 0)自动降级为纯色。</summary>
    public static bool TryApplyBackdrop(IntPtr hwnd, int backdropType)
    {
        int value = backdropType;
        int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref value, sizeof(int));
        return hr == 0;
    }

    /// <summary>切换系统暗色标题栏（对无边框窗口主要影响右键菜单等系统元素）。</summary>
    public static void SetDarkMode(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
    }

    /// <summary>设置窗口圆角（仅对 DWM 管理的窗口生效）。</summary>
    public static void SetCornerPreference(IntPtr hwnd, int preference)
    {
        int value = preference;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int));
    }

    /// <summary>判断当前系统是否支持系统背景（Win11 22000+ 且运行在支持的会话）。</summary>
    public static bool IsSystemBackdropSupported
    {
        get
        {
            // Windows 11 build 22000 起支持 DWMWA_SYSTEMBACKDROP_TYPE
            return Environment.OSVersion.Version.Build >= 22000;
        }
    }
}
