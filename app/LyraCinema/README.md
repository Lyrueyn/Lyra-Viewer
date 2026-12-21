# Lyra Cinema · 4.9.2 极光星环

从 `builds\LyraViewer-4.9.2\WinUIGui.exe` 启动，点左侧「UE5 · 3D背景」。再次点击即可恢复原背景。主界面、片库和播放操作仍由原 WinUI 3 程序负责，虚幻引擎 5.9 仅在后台实时绘制场景。不要单独双击渲染器，它不带主程序的片库和播放功能。

4.9.2 将画面尺寸与渲染分辨率分开。拖动窗口边缘时，系统把实时背景跟随主界面一起缩放；收到结束拖动通知时，再按最终尺寸调整渲染分辨率。对于没有拖动起止通知的尺寸变化（如程序连续调整大小），在最后一次变化约 135 毫秒后提交新的分辨率。改变宽高比的过程中允许背景暂时拉伸，不需要等引擎重画才能铺满。

背景开启时，任务管理器中仍有一个负责绘图的 LyraCinema 进程，但它不应在任务栏单列按钮。4.9.1 会在渲染窗口创建和重新显示时直接设置窗口的工具窗口、不激活属性，并清除强制显示任务栏按钮的属性。只改当前渲染线程的背景窗口，不改变系统设置，也不会隐藏主程序、编辑器或其他进程的窗口。

## 运行

渲染器位于工作区的 `builds\LyraViewer-4.9.2\Cinema`。这是一个 64 位 Windows 开发版，使用 DirectX 12 和第六代着色器模型。请保留整个 `Cinema` 目录。仅在单独调试背景时从该目录运行：

```powershell
.\LyraCinema\Binaries\Win64\LyraCinema.exe -LyraBackground -windowed -NoSplash -NoSound -unattended -ForceRes -ResX=1600 -ResY=900
```

- `-LyraBackground` 模式不创建片库、不进入仅界面输入模式，也不会读取 `-LyraSession`、写入 `ready` 或 `command.json`。不得以旧版回执判定背景启动。宿主应绑定该进程的 `UnrealWindow` 窗口，等到系统窗口捕获接口（WGC）收到有效画面，再合成到原界面下方。不要最小化渲染窗口。
- 此模式在窗口创建前设置无边框、静音及窗口化，并只在自身游戏线程阻止窗口激活。运行时禁用鼠标捕获、锁定与游戏输入，关闭失焦空闲节流和调试叠字。启动成功日志为 `Lyra: background initialized; library=off input=off`。窗口位置可同时指定 `-WinX=` 和 `-WinY=`；宿主应按实际捕获尺寸处理系统缩放。
- 背景模式中，晶体中心位于画面约 82% 宽、21% 高，星盘直径约为窗口高度的四分之一，适配首页右上方。镜头随宽高比移动，星盘、晶体和尘埃独立运动。
- `LyraSky.cpp` 在相机前方建立独立深度的三层极光、带环行星、四组漂浮星尘和四条错峰飞行的流星。所有网格均在启动时生成，每帧只更新位置、角度和缩放。实录用于展示，不参与运行。
- `WgcBackground.cs` 按实际像素绘制捕获帧，合成层尺寸始终跟随 `LiveBackground`，不再让画面显示尺寸依赖捕获帧大小。渲染窗口放在虚拟桌面左侧，避免缩小播放器时露出第二个窗口。检查 150% 缩放时，除了右侧厅柱，还应能看到星盘、晶体和下方极光。缩放和搜索不应让原来的镜头图重新盖住星盘。

### 旧版兼容行为（不传 `-LyraBackground`）

- 从主程序切换到影院：宿主提供本次会话的片库快照，影院据此显示片名、封面与时长。
- 单独运行：显示空片库，可查看实时场景，不会扫描个人媒体目录。没有宿主时无法执行播放。
- 调整窗口宽高比时，程序移动真实的透视摄像机并调整视野，让晶体中心保持在画面约 65% 宽、37% 高处。常态镜头稳定，仪环、晶体和尘埃各自运动，不提供鼠标自由漫游，以免与片库点击冲突。

## 在本机重建

准备虚幻引擎 5.9、微软 C++ 桌面开发工具和 Windows 开发套件。本机实际编译使用 Visual Studio 2026、微软编译工具集 14.50.35735 和 Windows 开发套件 10.0.26100.0。进入本工程目录后，在 PowerShell 中执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\BuildCinema.ps1 Check
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\BuildCinema.ps1 Package
```

默认引擎路径为 `F:\Program Files\Epic Games\UE_5.9`；可追加 `-UE 'D:\Epic\UE_5.9'` 指定另一处安装目录。`Check` 只核对版本和必需文件，不会编译。`Package` 串行编译编辑器模块和运行程序，再将地图与资源转换成运行时格式并打包到 `Saved\StagedBuilds\Windows`。该步骤会刷新暂存区，**不会直接覆盖已交付目录**。首次构建可能较慢；不要同时启动多个构建或运行暂存区程序。

其他命令使用同一脚本，只需替换阶段名：

| 阶段 | 作用 |
|---|---|
| `Editor` | 编译编辑器模块，之后可打开工程，在编辑器中点运行查看场景。空白入口地图本身不包含星盘。 |
| `Game` | 只编译运行程序，不更新暂存包。 |
| `Materials` | 通过引擎内置脚本插件运行 `Tools\Celestial.py`，重建三份材质。此操作会改写材质；仓库已有成品，常规打包无需运行。 |
| `Verify` | 检查暂存包、运行文件与编译结果。追加 `-VerifyAgainst '..\..\builds\LyraViewer-4.9.2\Cinema'` 可逐文件校验暂存区与交付版内容，不比对运行时保存目录和调试符号。 |

本机曾遇到外置硬盘随机读取约 2 GB 共享预编译头过慢的问题。小型主模块因此不使用共享预编译头，脚本限制为一次只编译一个任务，且不使用虚幻构建加速器。出现故障请先看 `%LOCALAPPDATA%\UnrealBuildTool\Log.txt` 和本工程 `Saved\Logs`，不要清理宿主目录或强行结束其他应用。

## 场景、材质及桥接

- `Config\DefaultEngine.ini`：入口为引擎内置的 `/Engine/Maps/Entry`，启动场景类 `ALyraObservatory`。`DefaultGame.ini` 指定始终打包 `/Game/Celestial`，确保运行时动态加载材质可用。
- `Source\LyraCinema\LyraCinema.cpp`：在 Windows 独立程序创建窗口前处理背景模式。`LyraObservatory.cpp` 负责镜头、光源、动态仪环、切面晶体和输入设置；仅在旧版模式调用 `InstallLyraLibrary(GetWorld())`。
- `LyraGeometry.h` 与 `LyraHall.cpp`：按组件合并网格。每帧只改组件变换，不反复上传所有顶点。雾效由多层叠加光晕形成，不是体积雾模拟。
- `Content\Celestial`：金属、发光表面和叠加光晕三份材质。顶点颜色传入色调，第一组纹理坐标的两个分量分别传入发光强度与粗糙度。
- `LyraLibrary.h/.cpp`：仅供旧版使用的宿主会话与原生片库界面。宿主用 `-LyraSession="绝对目录"` 传入一个独立、可写的新目录。目录内的 `library.json` 形如 `{"items":[{"title":"试映","author":"作者","duration":"04:17","cover":""}]}`。界面就绪后写入 `ready`，返回或选择操作后写入 `command.json`，宿主根据 `action` 和原始条目序号 `index` 接手。不要复用含旧回执的目录。

## 验收要点

背景模式应在不获得前台焦点的情况下持续生成不同画面。即使同时传入片库目录，也不应出现片库、搜索框、按钮、游戏提示或会话回执。核对真实窗口的客户区与外框尺寸、两帧变化和音频设备未初始化，再由宿主独立验收捕获尺寸与交互。开发版启动时曾记录增强输入系统的空输入对象提示；纯背景不依赖此输入系统。
