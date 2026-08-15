using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PerfOverlay.Controls;
using PerfOverlay.Interop;
using PerfOverlay.ViewModels;

namespace PerfOverlay;

/// <summary>
/// 主悬浮窗。负责：
///  - 无边框透明窗口 + 拖动 + 边缘拉伸（窗口化）；
///  - 置顶 / 鼠标穿透(Click-through) 锁定与解锁（热键可自定义）；
///  - Ctrl+滚轮 缩放，Alt+滚轮 调透明度；
///  - 右键菜单：摆放位置 / 设置快捷键 / 卡片勾选；
///  - 清理结果 Toast 淡入淡出。
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private IntPtr _hwnd;

    private bool _isLocked;

    // 置顶状态：单一真值源（XAML 默认 Topmost=true）。改用 SetWindowPos 命令式控制更可靠。
    private bool _isTopmost = true;
    private IntPtr _winEventHook;
    private NativeMethods.WinEventDelegate? _winEventProc;
    private DispatcherTimer? _topmostTimer;

    private HwndSource? _hwndSource;
    private const int HotkeyLockId = 0x100;
    private const int HotkeyTopmostId = 0x101;
    private const int HotkeyToggleVisibleId = 0x102;

    private const uint VK_L = 0x4C;
    private const uint VK_O = 0x4F;
    private const uint VK_H = 0x48;

    // 当前热键组合（重设时先取消旧注册）
    private (uint Mods, uint Vk)? _lockHotkey = (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, VK_L);
    private (uint Mods, uint Vk)? _topmostHotkey = (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, VK_O);
    private (uint Mods, uint Vk)? _toggleHotkey = (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT, VK_H);

    /// <summary>最近一次 WM_NCHITTEST 命中的是角还是边（区分拖角缩放 / 拖边堆叠）。</summary>
    private bool _lastHitCorner;

    /// <summary>正在捕获哪个动作的热键（null=未捕获）。</summary>
    private string? _capturingHotkey;

    // ---- 卡片磁贴拖拽排序 ----
    private MetricCardViewModel? _dragCard;
    private FrameworkElement? _dragElement;
    private MetricCardViewModel? _lastSwapTarget;
    private Point _dragStartPoint;
    private bool _cardDragging;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        _vm.ToastRequested += (_, msg) => ShowToast(msg);
        // 可见卡片数量 / 布局方向变化 → 窗口自动适配尺寸
        _vm.AutoFitRequested += AutoFitWindow;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Scale))
            {
                // 缩放值变化（滑块 / Ctrl+滚轮 / 拖窗口）→ 内容缩放 + 窗口尺寸同步贴合
                ApplyScaleToWindow(_vm.Scale);
            }
            else if (e.PropertyName == nameof(MainViewModel.LayoutOrientation))
            {
                AutoFitWindow();
            }
        };

        Loaded += OnLoaded;
        Closed += OnClosed;
        // 从隐藏再次显示（热键切换）时重新置顶，避免游戏在前台时显示出来却被压在下面。
        IsVisibleChanged += (_, _) => { if (IsVisible && _isTopmost) ApplyTopmost(); };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        // 悬浮工具窗口：不显示在 Alt-Tab 中
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_TOOLWINDOW);

        // 不被游戏 / 录屏的屏幕捕获识别到（WDA_EXCLUDEFROMCAPTURE：仅从 BitBlt/DXGI 抓屏中排除，
        // 不影响正常显示，也不影响本程序自身的 FPS 采样）。使游戏反覆盖检测无法"拍到"本悬浮窗。
        NativeMethods.SetWindowDisplayAffinity(_hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);

        RegisterHotKey(HotkeyLockId, ref _lockHotkey);
        RegisterHotKey(HotkeyTopmostId, ref _topmostHotkey);
        RegisterHotKey(HotkeyToggleVisibleId, ref _toggleHotkey);

        _vm.Start();

        // 命令式置顶 + 前台变化重新置顶 + 周期兜底，确保全屏游戏下也能稳定盖在最上层。
        ApplyTopmost();
        _winEventProc = OnForegroundChanged;
        _winEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _winEventProc, 0, 0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        _topmostTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _topmostTimer.Tick += (_, _) => { if (_isTopmost) ApplyTopmost(); };
        _topmostTimer.Start();

        // 启动时按可见卡片数自动适配窗口，保证所有图表完整显示
        AutoFitWindow();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_winEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        _topmostTimer?.Stop();
        _topmostTimer = null;
        _winEventProc = null;

        NativeMethods.UnregisterHotKey(_hwnd, HotkeyLockId);
        NativeMethods.UnregisterHotKey(_hwnd, HotkeyTopmostId);
        NativeMethods.UnregisterHotKey(_hwnd, HotkeyToggleVisibleId);
        _hwndSource?.RemoveHook(WndProc);
        _vm.Dispose();
    }

    // ---------------- 全局热键 ----------------
    private void RegisterHotKey(int id, ref (uint Mods, uint Vk)? hotkey)
    {
        if (hotkey is not { } h) return; // 未设置
        NativeMethods.RegisterHotKey(_hwnd, id, h.Mods | NativeMethods.MOD_NOREPEAT, h.Vk);
    }

    private void SetHotkey(int id, ref (uint Mods, uint Vk)? hotkey, uint mods, uint vk)
    {
        NativeMethods.UnregisterHotKey(_hwnd, id);
        NativeMethods.RegisterHotKey(_hwnd, id, mods | NativeMethods.MOD_NOREPEAT, vk);
        hotkey = (mods, vk);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 自定义边缘命中：光标放到窗口边缘即可拖拽调整大小（普通窗口体验）
        if (msg == NativeMethods.WM_NCHITTEST)
        {
            if (_isLocked) return IntPtr.Zero; // 锁定态不拦截（鼠标穿透）

            int screenX = (short)(lParam.ToInt32() & 0xFFFF);
            int screenY = (short)((lParam.ToInt32() >> 16) & 0xFFFF);
            var pt = PointFromScreen(new Point(screenX, screenY));

            const double edge = 6.0;
            bool left   = pt.X <= edge;
            bool right  = pt.X >= ActualWidth - edge;
            bool top    = pt.Y <= edge;
            bool bottom = pt.Y >= ActualHeight - edge;

            int ht = NativeMethods.HTCLIENT;
            if (top && left)          ht = NativeMethods.HTTOPLEFT;
            else if (top && right)    ht = NativeMethods.HTTOPRIGHT;
            else if (bottom && left)  ht = NativeMethods.HTBOTTOMLEFT;
            else if (bottom && right) ht = NativeMethods.HTBOTTOMRIGHT;
            else if (left)            ht = NativeMethods.HTLEFT;
            else if (right)           ht = NativeMethods.HTRIGHT;
            else if (top)             ht = NativeMethods.HTTOP;
            else if (bottom)          ht = NativeMethods.HTBOTTOM;

            // 记录是角还是边，供 SizeChanged 区分「等比缩放」与「边缘堆叠」
            _lastHitCorner = ht is NativeMethods.HTTOPLEFT or NativeMethods.HTTOPRIGHT
                                 or NativeMethods.HTBOTTOMLEFT or NativeMethods.HTBOTTOMRIGHT;

            handled = true;
            return new IntPtr(ht);
        }

        if (msg == NativeMethods.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyLockId) ToggleLock();
            else if (id == HotkeyTopmostId) ToggleTopmost();
            else if (id == HotkeyToggleVisibleId) ToggleWindowVisible();
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>显示/隐藏窗口热键动作。</summary>
    private void ToggleWindowVisible()
    {
        if (IsVisible) Hide();
        else Show();
    }

    /// <summary>是否正在 AutoFit 设置尺寸（跳过 SizeChanged 的 Scale 联动，避免递归）。</summary>
    private bool _isAutoSizing;

    /// <summary>内容在 Scale=1 时的基准窗口尺寸（用于拖动窗口时按比例缩放内容）。</summary>
    private double _baseWidth = 980;
    private double _baseHeight = 168;

    /// <summary>
    /// 根据当前可见卡片数量自动适配窗口尺寸：
    /// 延迟到布局稳定后执行，确保右键菜单勾选的绑定已写回、卡片已重新布局。
    /// </summary>
    private void AutoFitWindow()
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ApplyFitCore);

    private void ApplyFitCore()
    {
        const double cardW = 160, cardH = 96; // 卡片含外边距占位
        const double chromeH = 48;             // 顶部工具条 + Padding 占位
        const double paddingX = 20;            // 左右 Padding

        var wa = SystemParameters.WorkArea;
        double maxW = wa.Width * 0.95;
        double maxH = wa.Height * 0.95;

        int n = Math.Max(1, _vm.VisibleCardCount);

        double targetW, targetH;
        const double margin = 6; // 尺寸余量，避免临界换行导致图表被裁剪
        if (_vm.LayoutOrientation == Orientation.Vertical)
        {
            int perCol = Math.Max(1, (int)((maxH - chromeH) / cardH));
            int cols = (int)Math.Ceiling(n / (double)perCol);
            targetW = Math.Clamp(cols * cardW + paddingX + margin, cardW, maxW);
            targetH = Math.Clamp(chromeH + Math.Min(n, perCol) * cardH + margin, 60, maxH);
        }
        else
        {
            int perRow = Math.Max(1, (int)((maxW - paddingX) / cardW));
            int rows = (int)Math.Ceiling(n / (double)perRow);
            targetW = Math.Clamp(Math.Min(n, perRow) * cardW + paddingX + margin, cardW, maxW);
            targetH = Math.Clamp(chromeH + rows * cardH + margin, 60, maxH);
        }

        // 回到自然比例，记录基准尺寸并让窗口贴合（_isAutoSizing 下 ApplyScaleToWindow 只更新内容）
        _isAutoSizing = true;
        try
        {
            _baseWidth = targetW;
            _baseHeight = targetH;
            RootPanel.LayoutTransform = new ScaleTransform(1.0, 1.0);
            _vm.Scale = 1.0; // 触发 ApplyScaleToWindow（标志位下跳过窗口尺寸，避免干扰）
            Width = targetW;
            Height = targetH;
        }
        finally
        {
            _isAutoSizing = false;
        }
    }

    /// <summary>内容缩放 + 窗口尺寸同步贴合：窗口 = 基准尺寸 × 缩放比例，不留空白。</summary>
    private void ApplyScaleToWindow(double scale)
    {
        RootPanel.LayoutTransform = new ScaleTransform(scale, scale);
        if (_isAutoSizing) return; // AutoFit 主动管理尺寸时跳过

        _isAutoSizing = true;
        try
        {
            Width = _baseWidth * scale;
            Height = _baseHeight * scale;
        }
        finally
        {
            _isAutoSizing = false;
        }
    }

    /// <summary>
    /// 拖动窗口调整大小时：
    ///  - 拖四角：等比缩放，窗口贴合内容（Scale 联动）；
    ///  - 拖左右边：宽度自由，高度按卡片换行堆叠自动贴合（可拉大也可拉小）；
    ///  - 拖上下边：仅高度自由（用户控制）。
    /// AutoFit / 程序设置尺寸时跳过（见 _isAutoSizing）。
    /// </summary>
    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isAutoSizing) return;
        if (_baseWidth <= 0 || _baseHeight <= 0) return;

        if (_lastHitCorner)
        {
            // 拖角：等比缩放（scale = 窗口/基准，较小者驱动）
            double s = Math.Min(e.NewSize.Width / _baseWidth, e.NewSize.Height / _baseHeight);
            if (double.IsFinite(s))
                _vm.Scale = Math.Clamp(s, 0.5, 2.0);
        }
        else if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
        {
            // 拖左右边：宽度自由，进入布局模式（取消内容缩放），高度按换行堆叠贴合
            _isAutoSizing = true;
            try
            {
                _vm.Scale = 1.0; // 仅更新 LayoutTransform，不覆盖窗口尺寸（标志位内）
                Height = CalcStackedHeight(e.NewSize.Width);
            }
            finally
            {
                _isAutoSizing = false;
            }
        }
        // 仅高度变化（拖上下边）：保留用户拖动的高度
    }

    /// <summary>按给定窗口宽度计算卡片换行堆叠后需要的窗口高度。</summary>
    private double CalcStackedHeight(double windowWidth)
    {
        const double cardW = 160, cardH = 96; // 卡片含外边距占位
        const double chromeH = 48;             // 顶部工具条 + Padding 占位
        const double paddingX = 20;            // 左右 Padding

        var wa = SystemParameters.WorkArea;
        int n = Math.Max(1, _vm.VisibleCardCount);
        int perRow = Math.Max(1, (int)((windowWidth - paddingX) / cardW));
        int rows = (int)Math.Ceiling(n / (double)perRow);
        return Math.Clamp(chromeH + rows * cardH, 60, wa.Height * 0.95);
    }

    /// <summary>右键菜单关闭后兜底自适应（勾选/取消卡片必然触发一次，消除绑定时序问题）。</summary>
    private void ContextMenu_Closed(object sender, RoutedEventArgs e) => AutoFitWindow();

    // ---------------- 卡片磁贴拖拽排序 ----------------
    /// <summary>按下卡片：捕获鼠标，阻断窗口拖动，准备拖拽排序。</summary>
    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isLocked) return;
        if (sender is not FrameworkElement fe || fe.DataContext is not MetricCardViewModel vm) return;

        _dragCard = vm;
        _dragElement = fe;
        _lastSwapTarget = null;
        _dragStartPoint = e.GetPosition(this);
        _cardDragging = false;
        fe.CaptureMouse();
        e.Handled = true; // 阻断冒泡到 RootPanel 的窗口拖动
    }

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCard is null) return;
        var pos = e.GetPosition(this);

        // 超过阈值才进入拖拽（区分点击与拖动）
        if (!_cardDragging)
        {
            if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _cardDragging = true;
            if (_dragElement is not null) _dragElement.Opacity = 0.55; // 半透明表示正在拖动
        }

        // 磁贴吸附：鼠标进入哪张卡片，就与其实时交换位置（同一目标只交换一次，避免抖动）
        var target = HitTestCard(pos);
        if (target is not null && !ReferenceEquals(target, _dragCard) && !ReferenceEquals(target, _lastSwapTarget))
        {
            int src = _vm.Cards.IndexOf(_dragCard);
            int dst = _vm.Cards.IndexOf(target);
            if (src >= 0 && dst >= 0 && src != dst)
            {
                _vm.Cards.Move(src, dst);
                _lastSwapTarget = target;
            }
        }
        e.Handled = true;
    }

    private void Card_MouseUp(object sender, MouseButtonEventArgs e)
    {
        EndCardDrag();
        e.Handled = true;
    }

    private void EndCardDrag()
    {
        ResetAllCardOpacity();
        try { _dragElement?.ReleaseMouseCapture(); } catch { /* 元素可能已随重排卸载 */ }
        _dragElement = null;
        _dragCard = null;
        _lastSwapTarget = null;
        _cardDragging = false;
    }

    /// <summary>命中测试：找出鼠标当前位置所在的卡片。</summary>
    private MetricCardViewModel? HitTestCard(Point position)
    {
        var hit = VisualTreeHelper.HitTest(this, position)?.VisualHit;
        var current = hit;
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.DataContext is MetricCardViewModel vm)
                return vm;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    /// <summary>恢复所有卡片不透明度（拖拽结束）。</summary>
    private void ResetAllCardOpacity()
    {
        for (int i = 0; i < _vm.Cards.Count; i++)
        {
            if (CardsItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is not ContentPresenter cp) continue;
            if (FindVisualChild<MetricCard>(cp) is { } card)
                card.Opacity = 1.0;
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindVisualChild<T>(child) is { } found) return found;
        }
        return null;
    }

    // ---------------- 拖动 ----------------
    /// <summary>
    /// 整个面板空白处都可拖动窗口（按钮点击会被 Button 自行消费，不会触发拖动）。
    /// 通过 WM_NCLBUTTONDOWN/HTCAPTION 触发系统级拖拽，比 WPF 的 DragMove()
    /// 在透明无边框窗口上可靠得多。
    /// </summary>
    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isLocked) return;
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(hwnd, NativeMethods.WM_NCLBUTTONDOWN,
            (IntPtr)NativeMethods.HTCAPTION, IntPtr.Zero);
        e.Handled = true;
    }

    // ---------------- 设置弹窗 ----------------
    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        // 打开设置面板；点击外部区域自动关闭（StaysOpen=False）
        SettingsPopup.IsOpen = true;
    }

    private void ModeSimple_Click(object sender, RoutedEventArgs e)   => _vm.DisplayMode = DisplayMode.Simple;
    private void ModeDetailed_Click(object sender, RoutedEventArgs e) => _vm.DisplayMode = DisplayMode.Detailed;
    private void ModeCustom_Click(object sender, RoutedEventArgs e)   => _vm.DisplayMode = DisplayMode.Custom;

    // ---------------- 右键菜单：窗口位置 ----------------
    private void Snap_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag }) return;

        var wa = SystemParameters.WorkArea; // 工作区（不含任务栏）
        switch (tag)
        {
            case "top-left":     Left = wa.Left;                  Top = wa.Top; break;
            case "top-right":    Left = wa.Right - Width;         Top = wa.Top; break;
            case "bottom-left":  Left = wa.Left;                  Top = wa.Bottom - Height; break;
            case "bottom-right": Left = wa.Right - Width;         Top = wa.Bottom - Height; break;
            case "center":       Left = wa.Left + (wa.Width - Width) / 2;
                                 Top  = wa.Top + (wa.Height - Height) / 2; break;
        }
    }

    // ---------------- 快捷键设置 ----------------
    /// <summary>右键菜单「设置快捷键」→ 打开设置面板。</summary>
    private void Hotkeys_Click(object sender, RoutedEventArgs e) => SettingsPopup.IsOpen = true;

    private void CaptureHotkey_Lock_Click(object sender, RoutedEventArgs e)
        => StartCapturing("lock", _vm.HotkeyLockText);

    private void CaptureHotkey_Topmost_Click(object sender, RoutedEventArgs e)
        => StartCapturing("topmost", _vm.HotkeyTopmostText);

    private void CaptureHotkey_Toggle_Click(object sender, RoutedEventArgs e)
        => StartCapturing("toggle", _vm.HotkeyToggleText);

    private void StartCapturing(string action, string currentText)
    {
        _capturingHotkey = action;
        HotkeyHint.Text = $"正在监听按键…请按下新的组合键（当前：{currentText}）";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e) => TryCaptureKey(e);
    private void Popup_PreviewKeyDown(object sender, KeyEventArgs e)   => TryCaptureKey(e);

    private void TryCaptureKey(KeyEventArgs e)
    {
        if (_capturingHotkey is null) return;
        e.Handled = true;

        // 忽略单独按下的修饰键，等待下一个真实按键
        switch (e.Key)
        {
            case Key.LeftCtrl: case Key.RightCtrl:
            case Key.LeftAlt:  case Key.RightAlt:
            case Key.LeftShift: case Key.RightShift:
            case Key.LWin: case Key.RWin:
                return;
        }

        uint mods = 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods |= NativeMethods.MOD_CONTROL;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))     mods |= NativeMethods.MOD_ALT;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))   mods |= NativeMethods.MOD_SHIFT;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods |= NativeMethods.MOD_WIN;
        if (mods == 0) return; // 必须有修饰键，避免与常用按键冲突

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(e.Key);
        if (vk == 0) return;

        string text = Describe(mods, vk);
        switch (_capturingHotkey)
        {
            case "lock":
                SetHotkey(HotkeyLockId, ref _lockHotkey, mods, vk);
                _vm.HotkeyLockText = text;
                break;
            case "topmost":
                SetHotkey(HotkeyTopmostId, ref _topmostHotkey, mods, vk);
                _vm.HotkeyTopmostText = text;
                break;
            case "toggle":
                SetHotkey(HotkeyToggleVisibleId, ref _toggleHotkey, mods, vk);
                _vm.HotkeyToggleText = text;
                break;
        }

        _capturingHotkey = null;
        HotkeyHint.Text = "点击按钮后，按下新的组合键（需包含 Ctrl / Alt / Shift）";
        ShowToast($"快捷键已更新：{text}");
    }

    private static string Describe(uint mods, uint vk)
    {
        var sb = new StringBuilder();
        if ((mods & NativeMethods.MOD_CONTROL) != 0) sb.Append("Ctrl+");
        if ((mods & NativeMethods.MOD_ALT) != 0)     sb.Append("Alt+");
        if ((mods & NativeMethods.MOD_SHIFT) != 0)   sb.Append("Shift+");
        if ((mods & NativeMethods.MOD_WIN) != 0)     sb.Append("Win+");

        if (vk is >= 0x30 and <= 0x5A)         sb.Append((char)vk);
        else if (vk is >= 0x70 and <= 0x7B)    sb.Append('F').Append(vk - 0x70 + 1);
        else                                   sb.Append($"VK({vk:X2})");
        return sb.ToString();
    }

    /// <summary>应用 HEX 输入框中的自定义背景色。</summary>
    private void ApplyHex_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(HexBox.Text)) return;
        _vm.PanelHex = HexBox.Text;
    }

    /// <summary>恢复默认背景色与透明度。</summary>
    private void ResetColor_Click(object sender, RoutedEventArgs e)
    {
        _vm.PanelColor = System.Windows.Media.Color.FromRgb(0x1B, 0x1B, 0x1F);
        _vm.PanelOpacity = 1.0;
    }

    // ---------------- 布局 ----------------
    private void ToggleOrientation_Click(object sender, RoutedEventArgs e)
        => _vm.ToggleOrientationCommand.Execute(null);

    // ---------------- 锁定 / 鼠标穿透 ----------------
    private void Lock_Click(object sender, RoutedEventArgs e) => ToggleLock();

    private void ToggleLock()
    {
        _isLocked = !_isLocked;
        var hwnd = new WindowInteropHelper(this).Handle;

        if (_isLocked)
        {
            SetTopmost(true); // 锁定态强制置顶，保证游戏内可见
            NativeMethods.AddExStyle(hwnd,
                NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE);
            HeaderBar.Visibility = Visibility.Collapsed;
            ShowToast($"已锁定：位置固定 + 鼠标穿透（{_vm.HotkeyLockText} 解锁）");
        }
        else
        {
            NativeMethods.RemoveExStyle(hwnd,
                NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE);
            HeaderBar.Visibility = Visibility.Visible;
            ShowToast("已解锁");
        }
    }

    // ---------------- 置顶 ----------------
    /// <summary>命令式置顶/取消置顶：用 SetWindowPos 直接操作 z 序（比 WPF 的 Topmost 属性可靠，
    /// 不会被全屏游戏抢焦点后压到下层）。SWP_NOACTIVATE 确保不抢游戏焦点。</summary>
    private void ApplyTopmost()
    {
        if (_hwnd == IntPtr.Zero) return;
        var insertAfter = _isTopmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST;
        NativeMethods.SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    private void SetTopmost(bool on)
    {
        _isTopmost = on;
        ApplyTopmost();
        TopmostButton.Content = on ? "置顶" : "未置顶";
    }

    /// <summary>前台窗口变化（如游戏进入全屏/抢焦点）后立即重新置顶，保证盖在最上层。</summary>
    private void OnForegroundChanged(IntPtr hHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND) return;
        if (!_isTopmost) return;
        if (Dispatcher.CheckAccess()) ApplyTopmost();
        else Dispatcher.BeginInvoke(ApplyTopmost);
    }

    private void Topmost_Click(object sender, RoutedEventArgs e) => ToggleTopmost();

    private void ToggleTopmost()
    {
        SetTopmost(!_isTopmost);
    }

    // ---------------- 缩放 / 透明度 ----------------
    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            double step = e.Delta > 0 ? 0.1 : -0.1;
            _vm.Scale += step; // PropertyChanged → ApplyScale
            e.Handled = true;
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            double step = e.Delta > 0 ? 0.05 : -0.05;
            _vm.PanelOpacity = Math.Clamp(_vm.PanelOpacity + step, 0.0, 1.0);
            e.Handled = true;
        }
    }

    // ---------------- Toast ----------------
    private void ShowToast(string message)
    {
        ToastText.Text = message;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(500))
        {
            BeginTime = TimeSpan.FromSeconds(2.4),
        };

        Storyboard.SetTarget(fadeIn, ToastText);
        Storyboard.SetTargetProperty(fadeIn, new PropertyPath(OpacityProperty));
        Storyboard.SetTarget(fadeOut, ToastText);
        Storyboard.SetTargetProperty(fadeOut, new PropertyPath(OpacityProperty));

        var sb = new Storyboard();
        sb.Children.Add(fadeIn);
        sb.Children.Add(fadeOut);
        sb.Begin(this);
    }

    // ---------------- 退出 ----------------
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
