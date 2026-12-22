# Minecraft 原生扩展（LyraMinecraft）

璃鸢镜的第一个原生扩展（B 方案）：主程序动态加载 DLL，扩展自己创建 WinUI 3 界面，并在新窗口中显示；不使用 HTML / WebView。

## 目录与职责

- `MinecraftNativeExtension.cs`：`INativeExtension` 入口，返回 `MinecraftLauncherView`
- `MinecraftLauncherService.cs`：启动核心，不依赖 WinUI；使用 CmlLib.Core
- `MinecraftLauncherView.cs`：临时验证界面，只用了原生 WinUI 控件；正式界面可以整体替换
- `extension.json`：原生扩展清单，放到主程序 `extensions-native/minecraft/` 下

启动核心采用 CmlLib.Core 4.1.0，已覆盖：

- 读取 Mojang 版本清单（当前列表已包含 26.4.x）
- 下载并安装原版（含自动获取 Mojang Java 运行时）
- 生成启动参数
- 离线账号启动
- 捕获游戏 stdout/stderr 和退出码

## 当前先做到什么

第一版是**核心验证版**：

- 支持离线账号、原版安装、Java 自动获取、启动、日志
- 微软正版登录、Forge/NeoForge/Fabric/Quilt 安装器、模组/整合包、CurseForge 下载暂未接入
- 界面是临时的原生 WinUI 表单，后续由正式 UI 替换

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
