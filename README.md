# PerfOverlay — 轻量桌面性能监测悬浮窗

**一句话定位**：一个随开随用、单文件、不占后台的 Windows 性能悬浮窗，让你在**打游戏、看视频、日常使用**时，随时在屏幕角上看到实时硬件状态与真实帧率——就像把微星小飞机（Afterburner / RTSS）的 Overlay 抽出来做成一个独立、干净、零安装的小工具。

**它解决什么问题**：

- 想随时看 CPU/GPU 温度、占用、内存、网速，但不想开一个动辄上百 MB、常驻托盘、弹广告的"全家桶"监控软件。
- 想在游戏里直接看到**真实 FPS 和 1% Low / 0.1% Low**（卡顿帧比平均帧更能反映实际体验），而不是只靠游戏内自带的、经常被锁或缺失的帧率显示。
- 想要悬浮窗**真正盖在全屏游戏上**且不影响操作（鼠标穿透、不抢焦点、不进 Alt-Tab），同时**不让截屏/录屏/游戏抓屏拍到自己**（反检测隐匿），避免被反作弊误判。
- 想要"双击即用"——下载一个 exe 就能跑，不需要装运行时、不需要装驱动、不需要配环境。

**它适合谁**：

- 普通玩家：一边玩一边看帧率和温度，卡了就知道是 CPU 还是 GPU 瓶颈。
- 装机 / 超频玩家：实时盯温度与频率，验证散热和超频是否稳定。
- 笔记本用户：看一眼蛋温度与功耗，判断要不要清灰/降频。
- 任何想要"一眼掌握电脑状态"、又嫌大软件太重的人。

**它不做什么（边界）**：

- 不是硬件跑分 / 压力测试工具，不替代 AIDA64、3DMark。
- 不做进程级深度分析，不替代任务管理器。
- 不注入、不 Hook 游戏进程，不修改任何游戏文件——因此无 VAC / 反作弊风险，但也意味着对"真·独占全屏（独占显示器）"的游戏可能盖不住（这类需要修改 swap-chain，属于不安全的做法，本项目刻意不做）。

**它是怎么做出来的（核心算法与实现手段）**：

- **真实帧率检测**：优先通过 PresentMon 走 **ETW / DXGI Present 事件流**，解析每一次 `Present` 的帧间隔（`MsBetweenPresents`），这是与游戏解耦、官方稳定的底层采集方式；没有 PresentMon 时，退化为**屏幕画面采样**——用 GDI `CopyFromScreen` 对前台窗口局部区域**单次**截屏并计算像素指纹，相邻指纹变化即判定"完成一帧合成"，两次合成的间隔作为该帧帧时间。
- **1% Low / 0.1% Low 统计**：自研 `FrameTimeStats` 采用 **1500ms 时间滑动窗口**，窗口内按帧时间排序取百分位，并对 **>2000ms 的异常长帧做丢弃过滤**，让 Low 帧反映真实卡顿而非偶发卡死，结果比单纯平均帧率更有参考价值。
- **全屏盖屏 + 反检测**：靠 Win32 原生手段而非注入——命令式 `SetWindowPos(HWND_TOPMOST)` 强制置顶，配合 `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` 在前台焦点切换/游戏进全屏时**立即重新置顶**（外加 1.5s 兜底定时器）；用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 使悬浮窗**不出现在任何截屏/录屏/游戏抓屏**中；`WS_EX_TOOLWINDOW` 让它不进 Alt-Tab；`WS_EX_TRANSPARENT` 实现鼠标穿透（点击直接落到下层游戏）。
- **高精度采样**：调用 `winmm` 的 `timeBeginPeriod(1)` 把系统时钟分辨率提到 1ms，使画面采样兜底能逼近逐帧级别。
- **硬件数据**：基于 **LibreHardwareMonitorLib**（WMI + 内核驱动）读取 CPU/GPU/温度/频率/显存等传感器，对厂商命名差异用「候选名列表」健壮匹配，缺失时以 `GlobalMemoryStatusEx` 兜底。
- **整体实现**：**WPF + .NET 8**，x64 单文件发布；后台线程按 1s 异步采样，经 `SynchronizationContext.Post` 回 UI 线程刷新；采用 MVVM（`ObservableObject` / `RelayCommand`），卡片化视图。

---

## 快速开始

**环境要求**：Windows 10/11 x64，.NET 8 SDK（.NET 9 SDK 亦可，会自动还原 net8.0 目标包）。

```bash
# 1. 构建
dotnet build PerfOverlay/PerfOverlay.csproj -c Release

# 2. 运行（开发调试）
dotnet run --project PerfOverlay/PerfOverlay.csproj

# 3. 打包单文件（约 3.8MB，目标机需安装 .NET 8 桌面运行时）
dotnet publish PerfOverlay/PerfOverlay.csproj -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o 打包完成
```

> 软件 manifest 声明了 `requireAdministrator`（读取硬件温度 / 清理内存需要），首次启动会弹 UAC 确认。

---

## 一、功能特性

| 模块 | 能力 |
|------|------|
| 视图布局 | 横向 / 纵向一键切换，卡片化（参照资源管理器摘要视图） |
| 视觉 | 无边框、半透明玻璃面板、可调透明度、Ctrl+滚轮吸附缩放 |
| 置顶/Overlay | 游戏内「透明无边框置顶 + 鼠标穿透（Click-through）」；前台焦点切换 / 全屏游戏时自动重新置顶（不抢焦点）；不进 Alt-Tab |
| 反检测隐匿 | `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` 使悬浮窗不出现在任何截屏 / 录屏 / 游戏抓屏中，正常显示不受影响；清空窗口标题规避按名匹配 |
| 快捷键 | `Ctrl+Alt+L` 锁定/解锁（穿透）；`Ctrl+Alt+O` 置顶开关 |
| 指标 | FPS/1%Low/0.1%Low、CPU 占用/温度/主频、GPU 占用/显存/温度、内存、磁盘读写、网络上下行 |
| 内存清理 | `EmptyWorkingSet` 清理空闲工作集，带 30s 冷却 + Toast 反馈 |
| 性能 | 后台线程异步采样，采样间隔 1s，应用自身 CPU 占用 < 1% |

## 二、项目架构

```
PerfOverlay/
├── PerfOverlay.csproj        # .NET 8 + WPF，x64，requireAdministrator
├── app.manifest              # requireAdministrator + PerMonitorV2 DPI 感知
├── App.xaml / .cs            # 主题资源（暗色玻璃设计令牌）+ 全局异常兜底
├── MainWindow.xaml / .cs     # 悬浮窗：拖动/置顶/穿透/热键/缩放/Toast
├── Controls/
│   └── MetricCard.xaml       # 单张监控卡片（标题+大数值+副值+进度细线）
├── ViewModels/
│   ├── ObservableObject.cs   # INotifyPropertyChanged 基类
│   ├── RelayCommand.cs       # ICommand 实现
│   ├── MetricCardViewModel.cs
│   └── MainViewModel.cs      # 后台采样循环 + 卡片数据刷新
├── Models/
│   ├── MetricSnapshot.cs     # 一轮采样快照
│   └── MemoryCleanResult.cs
├── Services/
│   ├── HardwareMonitorService.cs   # LibreHardwareMonitorLib 封装
│   ├── MemoryCleanerService.cs     # EmptyWorkingSet 清理 + 冷却
│   ├── NetworkService.cs           # 网络速率（计数器差值）
│   └── FrameTimeProviders/
│       ├── IFrameTimeProvider.cs
│       ├── FrameTimeStats.cs       # 平均 FPS / 1% / 0.1% Low 统计
│       └── PresentMonFrameTimeProvider.cs # PresentMon 采集游戏帧时间
└── Interop/
    ├── NativeMethods.cs      # WS_EX_TRANSPARENT/TOPMOST、热键等
    └── WindowBackdrop.cs     # DWM Mica/Acrylic、暗色、圆角
```

数据流：`后台线程(1s)` → `HardwareMonitorService.Read()` + `NetworkService.Sample()` + `FrameTimeStats` → `MetricSnapshot` → `SynchronizationContext.Post` 回 UI 线程 → 更新各 `MetricCardViewModel`。

## 三、核心实现说明

### 1. 硬件监控（LibreHardwareMonitorLib）

`HardwareMonitorService` 打开 `Computer`（CPU/GPU/内存/主板/存储），每轮 `Accept(UpdateVisitor)` 后遍历传感器。
由于不同厂商/驱动的传感器名称不一致（如 Intel "CPU Package" vs AMD "Core (Tctl/Tdie)"），读取逻辑使用「候选名列表」做健壮匹配，单块硬件失败不影响整体。内存数据缺失时用 `GlobalMemoryStatusEx` 兜底。

### 2. FPS 与 Low 帧

`ForegroundFrameTimeProvider` 自动锁定「当前前台窗口」的进程，并按优先级选择数据源（切换时 Toast 提示）：

- **PresentMon（真实帧率，首选）**：以「流式 CSV」方式启动 `PresentMon.exe --output_stdout --no_console_stats --terminate_on_proc_exit --process_name <前台进程>`，解析 `MsBetweenPresents` 列（两次 Present 间隔 ms，FPS = 1000/ms）。相比脆弱的 `PresentMonAPI2.dll` P/Invoke，CLI 流式输出是官方稳定接口。**注意：PresentMon 任意版本都没有 `--streaming` 参数，传入会导致其打印用法并直接退出、无任何输出。**
  - 前台进程通过窗口句柄发现：`GetForegroundWindow` → `GetWindowThreadProcessId` → 进程名；自身（PerfOverlay）在前台时保留上一目标，避免自采样。
  - 用法：把 Intel 官方编译的 `PresentMon.exe`（v1.x 或 2.x 均可，现代 2.x 已内置 `MsBetweenPresents` 列）放到程序目录，应用自动启用；此路径输出真实帧率与 1%/0.1% Low。
- **画面采样估算（无 PresentMon 时兜底）**：`ScreenSamplingFrameTimeProvider` 以 1ms 间隔对前台窗口中部局部区域**单次**截屏（`CopyFromScreen`），计算像素指纹；相邻指纹变化即判定"完成一帧合成"，两次合成的间隔作为该帧帧时间送入统计 → 得到真实平均 FPS 与 1%/0.1% Low。这是对真实渲染的间接测量（非固定数值），固有局限：高刷会欠采样、完全静止画面读 0、独占全屏游戏可能取黑屏，故 UI 标注「估算」。
- **为什么不用「系统性能计数器」**：Windows 未提供通用的进程级 FPS 性能计数器，无法用 perfmon 直接读取任意游戏的帧率；准确帧率只能来自 ETW（PresentMon）或画面采样这类间接手段。
- **已废弃**：旧的 `SelfFrameTimeProvider`（`CompositionTarget.Rendering` 自渲染帧率 + 显示器刷新率固定值）因「数据异常 / 固定值」被整体移除。

### 3. 一键内存清理

`MemoryCleanerService.CleanAsync()`：
1. 遍历所有进程，`OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION)` 打开句柄；
2. 首选 `EmptyWorkingSet`，失败则 `SetProcessWorkingSetSize(-1,-1)` 修剪到最小；
3. 前后对比 `WorkingSet64` 统计释放字节数；
4. 跳过自身进程、受保护进程（OpenProcess 失败）；每 32 个进程 `Task.Yield()` 让出线程避免 IO 抖动；
5. **30s 冷却**，冷却期间再次点击返回提示，不执行清理。

### 4. 游戏内 Overlay 与鼠标穿透（关键 Window Styles）

安全置顶方案（不触发反作弊）核心是「普通置顶窗口 + 鼠标穿透」，不注入、不 Hook 游戏进程：

| 样式 | 作用 |
|------|------|
| `WS_EX_TOPMOST` | 始终置顶；并监听 `EVENT_SYSTEM_FOREGROUND`，游戏进全屏 / 抢焦点时立即重新置顶（另加 1.5s 兜底定时器），故能稳定覆盖全屏游戏 |
| `WS_EX_TRANSPARENT` | 鼠标穿透：点击直接落到下层游戏 |
| `WS_EX_NOACTIVATE` | 不抢焦点，不打断游戏输入 |
| `WS_EX_TOOLWINDOW` | 不出现在 Alt-Tab |
| `WDA_EXCLUDEFROMCAPTURE` | 悬浮窗不出现在任何屏幕捕获（截屏 / 录屏 / 游戏抓屏）中，正常显示不受影响 |
| `AllowsTransparency=True` | WPF 分层窗口，透明背景 |

锁定态切换代码见 `MainWindow.xaml.cs` 的 `ToggleLock()`：锁定时 `AddExStyle(TRANSPARENT|NOACTIVATE)` 并隐藏工具条（游戏内仅显示卡片），解锁用热键 `Ctrl+Alt+L` 恢复。

> 注意：`WS_EX_TRANSPARENT` 会让**整个窗口**对鼠标透明，锁定时无法点击按钮，必须用热键解锁——这是标准做法（MSI Afterburner / RTSS 同理）。

### 5. Mica / Acrylic 毛玻璃的取舍

`WindowBackdrop.cs` 封装了 Win11 的 `DWMWA_SYSTEMBACKDROP_TYPE`（Mica=2 / Acrylic=3）。但 **DWM 系统背景仅对非分层窗口生效**，而鼠标穿透要求分层窗口（`AllowsTransparency=True`），二者互斥。

本项目默认走「分层透明窗口」路线（以游戏 Overlay 为最高优先级），用半透明画刷模拟 Acrylic 质感。若只想在桌面用真实 Mica：将 `MainWindow.xaml` 的 `AllowsTransparency` 改为 `False`，`Background` 改为 `Transparent`，并在 `OnLoaded` 中调用：

```csharp
WindowBackdrop.TryApplyBackdrop(hwnd, WindowBackdrop.BackdropMica);
WindowBackdrop.SetCornerPreference(hwnd, WindowBackdrop.CornerRound);
```

## 四、构建

```bash
# 开发运行
dotnet run --project PerfOverlay/PerfOverlay.csproj

# 编译
dotnet build PerfOverlay/PerfOverlay.csproj -c Release
```

环境要求：.NET 8 SDK（.NET 9 SDK 亦可，会自动还原 net8.0 目标包）。

## 五、打包为单文件 EXE

### 小体积版（推荐，约 3.8MB）

```bash
dotnet publish PerfOverlay/PerfOverlay.csproj -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "打包完成"
```

- `--self-contained false`：框架依赖，**不内嵌 .NET 运行时**，体积从 64MB 降到约 3.8MB；
- 要求目标机已安装 **.NET 8 桌面运行时**（[官方下载](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)），本机通常已具备；
- 产物：`打包完成/PerfOverlay.exe`，双击即用（因 manifest `requireAdministrator`，启动会弹 UAC）。

> **GitHub 分发**：本仓库 `.gitignore` 已忽略 `exe/` 等发布产物，源码库保持干净、可独立编译。请把编译好的 exe 作为 **GitHub Release 资产** 上传：`PerfOverlay.exe`（框架依赖版，约 3.8MB，需目标机装 .NET 8 桌面运行时）与 `PerfOverlay-standalone.exe`（自包含零安装版，约 64MB，任何 Windows 双击即用）。两者均可在同目录放置官方 `PresentMon.exe` 以启用真实游戏帧率（详见第三节）。

### 免运行时版（约 64MB，拷到没装 .NET 的机器也能跑）

```bash
dotnet publish PerfOverlay/PerfOverlay.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:PublishTrimmed=false \
  -o "打包完成"
```

> 说明：WPF 应用官方不支持 IL 裁剪（NETSDK1168），无法通过裁剪进一步缩小；两种发布的功能完全一致。

> 隐私说明：本软件**不写入任何个人配置文件、不写注册表、不上传数据**。所有设置仅存在于内存中，退出即清空；唯一落地的是硬件库在运行时于 exe 同目录提取的驱动文件 `PerfOverlay.sys`（读取传感器所需），随软件进程结束可安全删除。

## 六、Inno Setup 制作安装程序
1. 安装 [Inno Setup](https://jrsoftware.org/isinfo.php)。
2. 先执行上面的 `dotnet publish` 得到单文件 exe。
3. 使用 `installer/setup.iss`（本仓库已提供模板）编译安装包：

```bash
"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer/setup.iss
```

## 七、常见问题

- **温度/部分传感器读不到**：确认以管理员运行（manifest 已声明）；笔记本核显与部分主板可能无温度传感器。
- **锁定后无法点击**：这是鼠标穿透的预期行为，按 `Ctrl+Alt+L` 解锁。
- **游戏内不显示**：确认处于「锁定」态（强制置顶）。部分反作弊会拦截一切置顶窗口，此时属预期外限制。
- **FPS 不准 / 显示"估算"**：目录下缺少 `PresentMon.exe`，自动降级为「画面采样估算」（真实测量但有局限，见上文）。放入官方 `PresentMon.exe` 后即切换为真实帧率 + 1%/0.1% Low。若始终显示 `--`，通常是前台进程暂未渲染画面（如刚启动的加载页）。
