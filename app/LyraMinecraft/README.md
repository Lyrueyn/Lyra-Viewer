# Minecraft 原生扩展（LyraMinecraft）

璃鸢镜的第一个原生扩展（B 方案）：主程序动态加载 DLL，扩展自己创建 WinUI 3 界面，并在新窗口中显示；不使用 HTML / WebView。

## 目录与职责

- `MinecraftNativeExtension.cs`：`INativeExtension` 入口，返回 `MinecraftLauncherView`
- `MinecraftLauncherService.cs`：启动核心，不依赖 WinUI；使用 CmlLib.Core
- `MinecraftContentService.cs`：本地 mods / resourcepacks / shaderpacks 列表、启用禁用、删除、哈希校验
- `ModrinthService.cs`：Modrinth 搜索、版本筛选、主文件下载、SHA-512 校验、必需依赖递归安装
- `MinecraftModpackService.cs`：`.mrpack` 解析、加载器解析、文件下载、overrides / client-overrides 解压
- `MinecraftLauncherView.cs`：临时验证界面，只用了原生 WinUI 控件；正式界面可以整体替换
- `extension.json`：原生扩展清单，放到主程序 `extensions-native/minecraft/` 下

启动核心采用 CmlLib.Core 4.1.0，已覆盖：

- 读取 Mojang 版本清单（当前列表已包含 26.4.x）
- 下载并安装原版（含自动获取 Mojang Java 运行时）
- 生成启动参数
- 离线账号启动
- 微软账号登录（`CmlLib.Core.Auth.Microsoft`，首次登录会打开 WebView2 授权窗口）
- Fabric / Quilt / Forge / NeoForge 加载器安装
- 仅安装（不启动游戏）
- 记住游戏目录、离线玩家名、内存和加载器选择
- 捕获游戏 stdout/stderr 和退出码
- Modrinth 搜索和下载核心（模组、资源包、光影包）
- 本地内容管理核心（mods / resourcepacks / shaderpacks）
- 实例隔离：`instances/<name>` 使用独立 mods / saves / config，通过目录联接共享 assets、libraries、versions、runtime
- Modrinth `.mrpack` 整合包导入核心

## 当前先做到什么

第一版是**核心验证版**：

- 支持离线账号、微软账号入口、原版安装、Java 自动获取、启动、日志
- 支持 Fabric / Forge / NeoForge 安装；Quilt 已有代码但测试时 Quilt API 的 TLS 握手失败，需要在网络正常时再验一次
- 整合包导入、CurseForge 下载暂未接入
- 界面是临时的原生 WinUI 表单，后续由正式 UI 替换
- Modrinth 搜索/下载和本地内容管理目前只有核心服务，临时界面还没加按钮；正式 UI 可以直接调用

已做的无界面验证：

- 原版 `1.7.10` 安装 + Java 自动下载 + `BuildProcessAsync`
- `1.20.4` Fabric、Forge、NeoForge 的仅安装流程
- 实际启动 Fabric `1.20.4`（共享目录）：游戏窗口出现、日志持续输出
- 实际启动 Fabric `1.20.4`（`instances/testinst` 独立实例）：补齐 versions 联接后游戏窗口正常出现，独立实例日志写入实例目录
- Modrinth 搜索 `sodium`、下载 `sodium-fabric-0.5.8+mc1.20.4.jar`、SHA-512 校验、禁用/启用切换
- Modrinth 搜索 `iris`，自动递归安装 Sodium 依赖
- 合成 `.mrpack` 导入：`mods/example.jar` 下载并校验，`overrides` + `client-overrides` 解压，实例目录与 metadata 生成
- 尚未用真实微软账号完成授权；Quilt 安装尚未在正常网络下确认

## 构建

`WinUIGui` 已经通过 `ProjectReference` 构建本插件，并在 `Build` / `Publish` 后复制到：

```text
extensions-native/minecraft/
```

单独构建：

```powershell
dotnet build -c Release app\LyraMinecraft\LyraMinecraft.csproj
```

主程序启动时扫描 `extensions-native/*/extension.json`，在左侧生成快捷按钮；点击打开独立原生窗口。

## 给正式 UI 的核心 API

### `MinecraftLauncherService`

- `GetVersionsAsync(gameDirectory, ct)`：正式版 + 本地自定义版本
- `LoginMicrosoftAsync(ct)` / `TryRestoreMicrosoftAsync(ct)` / `SignOutMicrosoftAsync(ct)`
- `InstallAndLaunchAsync(gameDirectory, versionName, username, memoryMb, ct, loader, launch, instanceName, loaderVersion)`
  - `loader` 支持 Vanilla / Fabric / Quilt / Forge / NeoForge
  - `launch=false` 只安装
  - `instanceName` 非空时创建/使用 `instances/<name>` 独立实例
- `StopGame()` / `CancelInstall()`
- `ListInstances(gameDirectory)` / `GetInstanceDirectory(gameDirectory, name)`

### `MinecraftContentService`

- `List(gameDir, kind)`、`SetEnabled(...)`、`Delete(...)`
- `kind`：`Mods` / `ResourcePacks` / `ShaderPacks`

### `ModrinthService`

- `SearchAsync(query, projectType, gameVersion, loader, limit, offset, ct)`
- `GetVersionsAsync(projectId, gameVersion, loader, ct)`
- `InstallAsync(gameDirectory, projectId, projectType, gameVersion, loader, ct)`
  - 自动根据项目类型放进 mods / resourcepacks / shaderpacks，校验 SHA-512，递归安装必需依赖

### `MinecraftModpackService`

- `ImportAsync(launcher, gameDirectory, mrpackPath, instanceName, progress, ct)`
  - 读取 `modrinth.index.json`
  - 安装声明的基础版本和加载器
  - 下载并校验 files
  - 解压 `overrides` 和 `client-overrides`
  - 返回实例目录、目标版本、加载器版本、已下载文件数和解压数
