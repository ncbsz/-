using System.Runtime.InteropServices;

namespace PerfOverlay.Interop;

/// <summary>
/// Win32 User32 / Kernel32 常用函数与常量封装。
/// 用于实现：无边框置顶、鼠标穿透(Click-through)、全局热键、窗口拖动等。
/// </summary>
public static class NativeMethods
{
    // ---- GetWindowLong / SetWindowLong 索引 ----
    public const int GWL_EXSTYLE = -20;
    public const int GWL_STYLE   = -16;

    // ---- 扩展窗口样式 ----
    public const int WS_EX_TOPMOST     = 0x00000008; // 置顶
    public const int WS_EX_TRANSPARENT = 0x00000020; // 鼠标穿透
    public const int WS_EX_TOOLWINDOW  = 0x00000080; // 不显示在 Alt-Tab
    public const int WS_EX_LAYERED     = 0x00080000; // 分层窗口（透明必需）
    public const int WS_EX_NOACTIVATE  = 0x08000000; // 点击不激活窗口

    // ---- SetWindowPos 标志 ----
    public const uint SWP_NOMOVE       = 0x0002;
    public const uint SWP_NOSIZE       = 0x0001;
    public const uint SWP_NOACTIVATE   = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW   = 0x0040;

    // ---- 热键修饰键 ----
    public const uint MOD_ALT      = 0x0001;
    public const uint MOD_CONTROL  = 0x0002;
    public const uint MOD_SHIFT    = 0x0004;
    public const uint MOD_WIN      = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public const int WM_HOTKEY = 0x0312;

    public static readonly IntPtr HWND_TOPMOST    = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST  = new(-2);

    // ---- 前台窗口变化事件（用于游戏抢焦点后重新置顶）----
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint WINEVENT_OUTOFCONTEXT   = 0x0000; // 回调在本进程线程执行
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002; // 忽略本进程自身事件

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    // ---- 显示亲和性：让窗口不出现在屏幕捕获里（游戏/录屏截屏拍不到），正常显示不受影响 ----
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011; // Windows 8+

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    // ---- 系统级窗口拖动（HTCAPTION）----
    public const int WM_NCLBUTTONDOWN = 0x00A1;
    public const int HTCAPTION = 0x0002;

    // ---- 窗口边缘命中测试（边缘拉伸调整大小）----
    public const int WM_NCHITTEST = 0x0084;
    public const int HTCLIENT = 1;
    public const int HTLEFT = 10;
    public const int HTRIGHT = 11;
    public const int HTTOP = 12;
    public const int HTTOPLEFT = 13;
    public const int HTTOPRIGHT = 14;
    public const int HTBOTTOM = 15;
    public const int HTBOTTOMLEFT = 16;
    public const int HTBOTTOMRIGHT = 17;

    /// <summary>释放鼠标捕获，配合 SendMessage(HTCAPTION) 实现透明窗口拖动。</summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    /// <summary>按位增减扩展样式，返回修改后的完整样式值。</summary>
    public static int AddExStyle(IntPtr hWnd, int exStyle)
    {
        int style = GetWindowLong(hWnd, GWL_EXSTYLE);
        style |= exStyle;
        SetWindowLong(hWnd, GWL_EXSTYLE, style);
        SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        return style;
    }

    /// <summary>按位移除扩展样式，返回修改后的完整样式值。</summary>
    public static int RemoveExStyle(IntPtr hWnd, int exStyle)
    {
        int style = GetWindowLong(hWnd, GWL_EXSTYLE);
        style &= ~exStyle;
        SetWindowLong(hWnd, GWL_EXSTYLE, style);
        SetWindowPos(hWnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        return style;
    }

    // ---- 前台窗口 / 进程发现（FPS 目标锁定）----

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    /// <summary>矩形（屏幕坐标）。与 System.Windows.Rect 兼容：Right/Left/Top/Bottom 均为像素。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
