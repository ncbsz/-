using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using PerfOverlay.Models;
using PerfOverlay.Services;
using PerfOverlay.Services.FrameTimeProviders;

namespace PerfOverlay.ViewModels;

/// <summary>监控卡片显示模式。</summary>
public enum DisplayMode
{
    /// <summary>只显示核心指标：帧数、CPU/GPU/内存占用。</summary>
    Simple,
    /// <summary>显示全部卡片与全部副值（默认）。</summary>
    Detailed,
    /// <summary>卡片可见性由用户右键菜单自由勾选。</summary>
    Custom,
}

/// <summary>
/// 主视图模型：持有监控服务，后台异步采样并刷新卡片数据。
/// 采样在后台线程执行（LibreHardwareMonitor 读取），UI 刷新经 SynchronizationContext 投递回 UI 线程，
/// 保证悬浮窗自身 CPU 占用极低、不卡界面。
/// </summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly HardwareMonitorService _hw = new();
    private readonly NetworkService _net = new();
    private readonly MemoryCleanerService _cleaner = new();
    private readonly ForegroundFrameTimeProvider _fps;
    private readonly SynchronizationContext? _ui;

    private CancellationTokenSource? _cts;
    private bool _disposed;

    public ObservableCollection<MetricCardViewModel> Cards { get; } = new();

    private readonly MetricCardViewModel _fpsCard;
    private readonly MetricCardViewModel _cpuCard;
    private readonly MetricCardViewModel _gpuCard;
    private readonly MetricCardViewModel _ramCard;
    private readonly MetricCardViewModel _diskCard;
    private readonly MetricCardViewModel _netCard;

    // ---- 布局 ----
    private Orientation _layoutOrientation = Orientation.Horizontal;
    public Orientation LayoutOrientation
    {
        get => _layoutOrientation;
        set => SetProperty(ref _layoutOrientation, value);
    }

    // ---- 刷新间隔（ms，200~5000，默认 1000）----
    private double _samplingIntervalMs = 1000;
    public double SamplingIntervalMs
    {
        get => _samplingIntervalMs;
        set
        {
            if (SetProperty(ref _samplingIntervalMs, value))
                OnPropertyChanged(nameof(SamplingIntervalText));
        }
    }

    public string SamplingIntervalText => $"{(SamplingIntervalMs / 1000.0):0.0} s";

    // ---- 面板透明度（0~1，默认 1.0；背景可淡出消失，文字保持最小可见度）----
    private double _panelOpacity = 1.0;
    public double PanelOpacity
    {
        get => _panelOpacity;
        set
        {
            if (SetProperty(ref _panelOpacity, Math.Clamp(value, 0.0, 1.0)))
            {
                OnPropertyChanged(nameof(PanelOpacityText));
                OnPropertyChanged(nameof(PanelBackground));
            }
        }
    }

    public string PanelOpacityText => $"{(PanelOpacity * 100):0}%";

    // ---- 文字透明度（0.2~1.0，默认 1.0，独立于背景透明度）----
    private double _textOpacity = 1.0;
    public double TextOpacity
    {
        get => _textOpacity;
        set
        {
            if (SetProperty(ref _textOpacity, Math.Clamp(value, 0.2, 1.0)))
            {
                OnPropertyChanged(nameof(TextOpacityText));
                OnPropertyChanged(nameof(ContentOpacity));
            }
        }
    }

    public string TextOpacityText => $"{(TextOpacity * 100):0}%";

    /// <summary>内容（文字/卡片）透明度：由 TextOpacity 单独控制，与背景透明度无关。</summary>
    public double ContentOpacity => TextOpacity;

    /// <summary>背景随透明度淡出（透明度为 0 时背景完全消失）。</summary>
    public Brush PanelBackground
    {
        get
        {
            var c = _panelColor;
            c.A = (byte)Math.Round(PanelOpacity * 255);
            return new SolidColorBrush(c);
        }
    }

    // ---- 背景纯色（用户自定义颜色，不含透明度）----
    private Color _panelColor = Color.FromRgb(0x1B, 0x1B, 0x1F);

    public Color PanelColor
    {
        get => _panelColor;
        set
        {
            if (SetProperty(ref _panelColor, value))
            {
                OnPropertyChanged(nameof(PanelHex));
                OnPropertyChanged(nameof(PanelBackground));
            }
        }
    }

    public string PanelHex
    {
        get => $"#{_panelColor.R:X2}{_panelColor.G:X2}{_panelColor.B:X2}";
        set
        {
            try
            {
                var parsed = (Color)ColorConverter.ConvertFromString(value.Trim());
                PanelColor = Color.FromRgb(parsed.R, parsed.G, parsed.B);
            }
            catch { /* 非法颜色值忽略 */ }
        }
    }

    /// <summary>常用背景颜色预设（深色系，不含白色/浅色）。</summary>
    public IReadOnlyList<string> PresetColors { get; } = new[]
    {
        "#1B1B1F", "#000000", "#0E1A2B", "#10243E", "#12271E",
        "#2B1111", "#1E1233", "#2A2A2A", "#4A4A4A", "#0F4C5C",
        "#1B3B2B", "#3B2B1B", "#5B2B4B", "#3E2A1B",
    };

    // ---- 窗口缩放（0.5~2.0，默认 1.0）----
    private double _scale = 1.0;
    public double Scale
    {
        get => _scale;
        set
        {
            if (SetProperty(ref _scale, Math.Clamp(value, 0.5, 2.0)))
                OnPropertyChanged(nameof(ScaleText));
        }
    }

    public string ScaleText => $"{(Scale * 100):0}%";

    // ---- 快捷键显示文本（热键实际注册在 MainWindow）----
    private string _hotkeyLockText = "Ctrl+Alt+L";
    public string HotkeyLockText
    {
        get => _hotkeyLockText;
        set => SetProperty(ref _hotkeyLockText, value);
    }

    private string _hotkeyTopmostText = "Ctrl+Alt+O";
    public string HotkeyTopmostText
    {
        get => _hotkeyTopmostText;
        set => SetProperty(ref _hotkeyTopmostText, value);
    }

    private string _hotkeyToggleText = "Ctrl+Alt+H";
    public string HotkeyToggleText
    {
        get => _hotkeyToggleText;
        set => SetProperty(ref _hotkeyToggleText, value);
    }

    // ---- 显示模式（简单 / 详细 / 自定义）----
    private DisplayMode _displayMode = DisplayMode.Detailed;
    public DisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (_displayMode == value) return;
            _displayMode = value;
            OnPropertyChanged(nameof(DisplayMode));
            OnPropertyChanged(nameof(IsSimpleMode));
            OnPropertyChanged(nameof(IsDetailedMode));
            OnPropertyChanged(nameof(IsCustomMode));
            ApplyDisplayMode();
        }
    }

    public bool IsSimpleMode   => _displayMode == DisplayMode.Simple;
    public bool IsDetailedMode => _displayMode == DisplayMode.Detailed;
    public bool IsCustomMode   => _displayMode == DisplayMode.Custom;

    /// <summary>应用显示模式：控制卡片可见性与副值显示。</summary>
    private void ApplyDisplayMode()
    {
        switch (_displayMode)
        {
            case DisplayMode.Simple: // 只显示帧数
                _fpsCard.IsVisible = true;
                _cpuCard.IsVisible = false;
                _gpuCard.IsVisible = false;
                _ramCard.IsVisible = false;
                _diskCard.IsVisible = false;
                _netCard.IsVisible = false;
                SetSubValuesVisible(false);
                break;

            case DisplayMode.Detailed: // 全部卡片 + 全部副值
                _fpsCard.IsVisible = true;
                _cpuCard.IsVisible = true;
                _gpuCard.IsVisible = true;
                _ramCard.IsVisible = true;
                _diskCard.IsVisible = true;
                _netCard.IsVisible = true;
                SetSubValuesVisible(true);
                break;

            case DisplayMode.Custom: // 卡片由用户右键勾选，副值始终显示
                SetSubValuesVisible(true);
                break;
        }

        // 可见数据变化 → 窗口按需自适应尺寸
        AutoFitRequested?.Invoke();
    }

    /// <summary>可见卡片数量（供窗口自适应尺寸使用）。</summary>
    public int VisibleCardCount => Cards.Count(c => c.IsVisible);

    private void SetSubValuesVisible(bool visible)
    {
        foreach (var card in Cards)
            card.ShowSubValue = visible;
    }

    public RelayCommand ApplyColorCommand { get; }

    // ---- 清理状态 ----
    private bool _isCleaning;
    public bool IsCleaning
    {
        get => _isCleaning;
        private set
        {
            if (SetProperty(ref _isCleaning, value))
            {
                OnPropertyChanged(nameof(CanClean));
                OnPropertyChanged(nameof(CleanButtonText));
            }
        }
    }

    public bool CanClean => !IsCleaning;

    public string CleanButtonText
        => IsCleaning ? "清理中…"
        : _cleaner.IsInCooldown ? $"冷却 {_cleaner.CooldownRemaining.TotalSeconds:0}s"
        : "清理内存";

    // ---- 命令 ----
    public RelayCommand CleanCommand { get; }
    public RelayCommand ToggleOrientationCommand { get; }

    // ---- 事件：Toast 提示（由 MainWindow 订阅做淡入淡出动画） ----
    public event EventHandler<string>? ToastRequested;

    /// <summary>可见卡片数量变化时触发，窗口据此自动适配尺寸。</summary>
    public event Action? AutoFitRequested;

    public MainViewModel()
    {
        _ui = SynchronizationContext.Current;

        _fps = CreateFrameProvider();
        // 数据源切换（目标进程 / PresentMon 是否可用）→ Toast 提示
        _fps.StatusChanged += msg => Post(() => ToastRequested?.Invoke(this, msg));

        _fpsCard = AddCard("帧率 FPS", "#B48CFF", showProgress: false);
        _cpuCard = AddCard("CPU", "#4CC2FF", showProgress: true);
        _gpuCard = AddCard("GPU", "#6FE38F", showProgress: true);
        _ramCard = AddCard("内存 RAM", "#FFC14C", showProgress: true);
        _diskCard = AddCard("磁盘", "#FF7AB2", showProgress: false);
        _netCard = AddCard("网络", "#57D9C3", showProgress: false);

        // 自定义模式下勾选卡片 → 同样触发窗口自适应
        foreach (var card in Cards)
        {
            card.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MetricCardViewModel.IsVisible))
                    AutoFitRequested?.Invoke();
            };
        }

        CleanCommand = new RelayCommand(_ => _ = CleanAsync(), _ => CanClean);
        ToggleOrientationCommand = new RelayCommand(_ => ToggleOrientation());
        ApplyColorCommand = new RelayCommand(p =>
        {
            if (p is string hex) PanelHex = hex;
        });

        ApplyDisplayMode(); // 应用默认「详细」模式
    }

    /// <summary>前台窗口 FPS 路由：优先 PresentMon（真实帧率），无 PresentMon 时画面采样估算。</summary>
    private static ForegroundFrameTimeProvider CreateFrameProvider()
    {
        string pm = FindPresentMon();
        return new ForegroundFrameTimeProvider(pm);
    }

    /// <summary>在若干约定位置查找官方 PresentMon CLI（用于商业级真实帧率）。
    /// 兼容版本化文件名（如 PresentMon-2.5.1-x64.exe）与官方 PresentMon.exe。
    /// 找不到时返回默认路径，由 ForegroundFrameTimeProvider 自动降级为画面采样估算。</summary>
    private static string FindPresentMon()
    {
        string baseDir = AppContext.BaseDirectory
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string[] dirs =
        {
            baseDir,
            Path.Combine(baseDir, "PresentMon"),
            Path.Combine(baseDir, "tools"),
            Path.Combine(baseDir, ".."),        // 发布到 exe/ 时：项目根目录
            Path.Combine(baseDir, "..", ".."),  // dotnet run 时：bin/<cfg> 的上级（项目根）
        };

        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            string exact = Path.Combine(dir, "PresentMon.exe");
            if (File.Exists(exact)) return Path.GetFullPath(exact);
            // 版本化文件名：PresentMon-2.5.1-x64.exe 等
            try
            {
                string[] matches = Directory.GetFiles(dir, "PresentMon*.exe");
                if (matches.Length > 0) return Path.GetFullPath(matches[0]);
            }
            catch { /* 无权限/异常目录忽略 */ }
        }
        return Path.Combine(baseDir, "PresentMon.exe");
    }

    private MetricCardViewModel AddCard(string title, string accentHex, bool showProgress)
    {
        var card = new MetricCardViewModel
        {
            Title = title,
            AccentBrush = MakeBrush(accentHex),
            ShowProgress = showProgress,
        };
        Cards.Add(card);
        return card;
    }

    private static SolidColorBrush MakeBrush(string hex)
        => new((Color)ColorConverter.ConvertFromString(hex));

    /// <summary>启动监控循环（应用启动后调用一次）。</summary>
    public void Start()
    {
        if (_cts is not null) return;
        _fps.Start();
        _cts = new CancellationTokenSource();
        _ = RunLoopAsync(_cts.Token);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            long started = Environment.TickCount64;

            MetricSnapshot snap;
            try
            {
                snap = await Task.Run(_hw.Read, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { await DelayUntilNext(started, ct); continue; }

            var (down, up) = _net.Sample();
            snap.NetDownMBps = down;
            snap.NetUpMBps = up;

            var (fps, low1, low01) = _fps.Stats.GetStats();
            snap.Fps = fps;
            snap.Low1Fps = low1;
            snap.Low01Fps = low01;

            Post(() => ApplySnapshot(snap));
            await DelayUntilNext(started, ct);
        }
    }

    /// <summary>等待到下一个采样周期（间隔可实时调整）。</summary>
    private async Task DelayUntilNext(long startedTick, CancellationToken ct)
    {
        int elapsed = (int)(Environment.TickCount64 - startedTick);
        int interval = (int)SamplingIntervalMs;
        if (elapsed < interval)
            await Task.Delay(interval - elapsed, ct);
    }

    private void Post(Action action)
    {
        if (_ui is not null) _ui.Post(_ => action(), null);
        else action();
    }

    private void ApplySnapshot(MetricSnapshot s)
    {
        if (s.Fps > 0)
        {
            _fpsCard.Value = $"{s.Fps:0}";
            // 估算模式（无 PresentMon 时画面采样）只提供平均帧率；PresentMon 模式展示 1%/0.1% Low。
            _fpsCard.SubValue = _fps.IsEstimate
                ? $"估算 · {_fps.TargetName}"
                : $"1% {s.Low1Fps:0} · 0.1% {s.Low01Fps:0}";
        }
        else
        {
            _fpsCard.Value = "--";
            _fpsCard.SubValue = string.IsNullOrEmpty(_fps.SourceDescription)
                ? "等待帧数据…"
                : _fps.SourceDescription;
        }

        _cpuCard.Value = $"{s.CpuUsage:0}%";
        _cpuCard.Progress = s.CpuUsage / 100.0;
        _cpuCard.SubValue = FormatCpu(s);

        _gpuCard.Value = s.GpuUsage > 0 ? $"{s.GpuUsage:0}%" : "--";
        _gpuCard.Progress = s.GpuUsage / 100.0;
        _gpuCard.SubValue = FormatGpu(s);

        _ramCard.Value = $"{s.RamUsedGB:0.0}/{s.RamTotalGB:0.0} GB";
        _ramCard.Progress = s.RamPercent / 100.0;
        _ramCard.SubValue = $"{s.RamPercent:0}%";

        _diskCard.Value = $"{s.DiskReadMBps + s.DiskWriteMBps:0} MB/s";
        _diskCard.SubValue = $"读 {s.DiskReadMBps:0} · 写 {s.DiskWriteMBps:0}";

        _netCard.Value = $"↓ {s.NetDownMBps:0.0} MB/s";
        _netCard.SubValue = $"↑ {s.NetUpMBps:0.0} MB/s";

        // 每秒刷新冷却倒计时文案
        OnPropertyChanged(nameof(CleanButtonText));
        CleanCommand.RaiseCanExecuteChanged();
    }

    private static string FormatCpu(MetricSnapshot s)
    {
        var parts = new List<string>(3);
        if (s.CpuTemp is not null) parts.Add($"{s.CpuTemp:0}°C");
        if (s.CpuClock is not null) parts.Add($"{s.CpuClock:0.00} GHz");
        return parts.Count > 0 ? string.Join(" · ", parts) : "--";
    }

    private static string FormatGpu(MetricSnapshot s)
    {
        var parts = new List<string>(3);
        if (s.GpuMemoryTotalGB > 0) parts.Add($"{s.GpuMemoryUsedGB:0.0}/{s.GpuMemoryTotalGB:0.0} GB");
        if (s.GpuTemp is not null) parts.Add($"{s.GpuTemp:0}°C");
        return parts.Count > 0 ? string.Join(" · ", parts) : "--";
    }

    private void ToggleOrientation()
        => LayoutOrientation = LayoutOrientation == Orientation.Horizontal
            ? Orientation.Vertical
            : Orientation.Horizontal;

    private async Task CleanAsync()
    {
        if (IsCleaning) return;
        IsCleaning = true;
        try
        {
            var result = await _cleaner.CleanAsync();
            ToastRequested?.Invoke(this, result.ReleasedText);
        }
        catch (InvalidOperationException ex)
        {
            ToastRequested?.Invoke(this, ex.Message);
        }
        catch (Exception ex)
        {
            ToastRequested?.Invoke(this, $"清理失败：{ex.Message}");
        }
        finally
        {
            IsCleaning = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts?.Cancel();
        _fps.Stop();
        (_fps as IDisposable)?.Dispose();
        _hw.Dispose();
    }
}
