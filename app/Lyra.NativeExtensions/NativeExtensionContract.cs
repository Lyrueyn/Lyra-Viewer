namespace Lyra.NativeExtensions;

/// <summary>
/// 原生扩展（DLL）的入口契约。主程序只引用这个很小的契约程序集，
/// 不引用插件项目本身；插件通过 extension.json 里的 entryType 被加载。
/// </summary>
public interface INativeExtension
{
    string Id { get; }
    string DisplayName { get; }
    string Version { get; }

    /// <summary>
    /// 由插件创建界面并返回给宿主。返回值可以是 WinUI 的 FrameworkElement，
    /// 宿主会把它放进一个标准的新窗口里；返回 null 时宿主显示占位说明。
    /// </summary>
    object? CreateView(NativeExtensionContext context);
}

/// <summary>
/// 宿主传给原生扩展的运行时信息。这里故意不引用 WinUI，避免契约和界面框架耦合。
/// </summary>
public sealed class NativeExtensionContext
{
    public required string ExtensionId { get; init; }
    public required string ExtensionDirectory { get; init; }
    public required string DataDirectory { get; init; }
    public required string HostVersion { get; init; }
    public required string HostDirectory { get; init; }
}
