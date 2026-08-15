; PerfOverlay 安装脚本（Inno Setup 6）
; 使用前请先执行 dotnet publish 生成单文件 exe，并将下方 Source 路径指向实际产物目录。

#define MyAppName "PerfOverlay 性能监控"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "PerfOverlay"
#define MyAppExeName "PerfOverlay.exe"

[Setup]
AppId={{8B4E1C5A-3F7D-4C2E-9A6B-1D2E3F4A5B6C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\PerfOverlay
DefaultGroupName={#MyAppName}
; 悬浮工具类应用默认不创建开始菜单卸载项太多条目，可自行调整
DisableProgramGroupPage=yes
; 因 manifest requireAdministrator，安装器也需管理员权限
PrivilegesRequired=admin
OutputDir=..\installer-output
OutputBaseFilename=PerfOverlay-Setup-{#MyAppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; 不写注册表卸载信息之外的多余项
ChangesAssociations=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："

[Files]
; 指向「打包完成」目录里的单文件产物（包含 PerfOverlay.exe 与可选的 PresentMon.exe）
Source: "..\打包完成\PerfOverlay.exe"; DestDir: "{app}"; Flags: ignoreversion
; 若打包了 PresentMon（官方真实帧率采集器），一并安装，使应用开箱即用商业级 FPS
Source: "..\打包完成\PresentMon.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}"; Flags: nowait postinstall skipifsilent
