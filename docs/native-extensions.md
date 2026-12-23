# 原生扩展（DLL）机制

从 4.9.6 之后的工作版本开始，除 HTML 扩展外，璃鸢镜支持原生扩展。

## 和 HTML 扩展的区别

- HTML 扩展：`extensions/<id>/extension.json` + `index.html`，宿主用 WebView2 打开
- 原生扩展：`extensions-native/<id>/extension.json` + `.dll`，宿主用独立 WinUI 窗口承载
- 两者都是“新开窗口”的显示方式；原生扩展不经过网页消息桥

## 目录

```text
app/
  Lyra.NativeExtensions/     宿主与插件共享的极小契约（不引用 WinUI）
  WinUIGui/NativeExtensions/ 扫描、加载 ALC、创建原生窗口
```

第一个原生扩展（Minecraft 启动器）在独立仓库维护：

```text
Lyrueyn/Lyra-Extension-Minecraft
```

插件仓库通过本地 NuGet 包 `nuget/Lyra.NativeExtensions.1.0.0.nupkg` 引用契约；主仓库不再包含插件源码，也不再在构建时自动构建插件。

## extension.json

```json
{
  "id": "minecraft",
  "name": "Minecraft 启动器",
  "navLabel": "MC",
  "version": "0.2.0",
  "entryAssembly": "LyraMinecraft.dll",
  "entryType": "LyraMinecraft.MinecraftNativeExtension",
  "nativeApiVersion": 1,
  "glyph": "\\uE7FC",
  "order": 20
}
```

## 契约

```csharp
public interface INativeExtension
{
    string Id { get; }
    string DisplayName { get; }
    string Version { get; }
    object? CreateView(NativeExtensionContext context);
}
```

- `CreateView` 返回 WinUI 的 `FrameworkElement`（如 `UserControl` 或 `StackPanel`）
- 宿主把它放进一个新的 `NativeExtensionHostWindow`
- 插件关闭时如果是 `IDisposable`，宿主会调用 `Dispose()`
- 插件依赖放在自己的目录里；WinUI / WebView2 等宿主已有程序集统一回到默认加载上下文，避免类型重复
- 插件与主程序通过共享的 `Lyra.NativeExtensions.dll` 通信，因此不要把这个 DLL 单独复制进插件目录

## 限制

- `nativeApiVersion` 只支持 1
- 暂不做热卸载；关闭窗口后插件程序集保留到主程序退出
- 扩展中心现在也管理原生扩展：`Assets/extension_catalog.json` 里带 `"native": true` 的条目会下载 Release 资产 zip 到 `extensions-native/<id>/`，并检查 GitHub 最新 Release 的版本号
- 原生扩展只使用 Release 资产 zip，不会回退到 main 源码包（源码包不含 DLL）
- 原生插件也可以手动下载发布 zip 后解压到主程序的 `extensions-native/<id>/`，zip 根部就是 `extension.json` 和入口 DLL
- 原生扩展的正式界面由扩展自己实现；主程序只提供窗口、标题和基础生命周期
