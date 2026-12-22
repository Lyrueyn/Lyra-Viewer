using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Lyra.NativeExtensions;
using Microsoft.UI.Xaml;
using WinUIGui.NativeExtensions;

namespace WinUIGui;

/// <summary>
/// 原生扩展（DLL）宿主。目录：extensions-native/&lt;id&gt;/extension.json。
/// 插件程序集先在独立 AssemblyLoadContext 中加载，再在 UI 线程创建界面。
/// </summary>
public static class NativeExtensionManager
{
    public static string RootDirectory => Path.Combine(AppContext.BaseDirectory, "extensions-native");

    public static IReadOnlyList<NativeExtensionDescriptor> Discover()
    {
        var list = new List<NativeExtensionDescriptor>();
        try
        {
            if (!Directory.Exists(RootDirectory)) return list;
            foreach (string dir in Directory.GetDirectories(RootDirectory))
            {
                var manifest = NativeExtensionManifestReader.TryRead(dir);
                if (manifest == null) continue;
                list.Add(new NativeExtensionDescriptor { Manifest = manifest, Directory = dir });
            }
        }
        catch { }
        return list.OrderBy(x => x.Manifest.Order).ThenBy(x => x.Manifest.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static NativeExtensionDescriptor? Find(string id)
    {
        return Discover().FirstOrDefault(x =>
            string.Equals(x.Manifest.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>必须在 UI 线程调用；返回是否成功打开新窗口。</summary>
    public static bool Open(NativeExtensionDescriptor descriptor, out string error, Window? owner = null)
    {
        error = "";
        try
        {
            var host = new NativeExtensionHostWindow(descriptor);
            host.Activate();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    internal static (object? view, PluginLoadContext loadContext) CreateView(NativeExtensionDescriptor descriptor)
    {
        var manifest = descriptor.Manifest;
        if (manifest.NativeApiVersion != 1)
            throw new InvalidOperationException("不支持的原生扩展接口版本：" + manifest.NativeApiVersion);

        var context = new PluginLoadContext(descriptor.Directory, manifest.EntryAssembly);
        string assemblyPath = Path.Combine(descriptor.Directory, manifest.EntryAssembly);
        if (!File.Exists(assemblyPath))
            throw new FileNotFoundException("原生扩展程序集不存在", assemblyPath);

        Assembly assembly = context.LoadFromAssemblyPath(assemblyPath);
        Type? type = assembly.GetType(manifest.EntryType, throwOnError: false);
        if (type == null)
            throw new InvalidOperationException("找不到入口类型：" + manifest.EntryType);
        if (!typeof(INativeExtension).IsAssignableFrom(type))
            throw new InvalidOperationException("入口类型没有实现 INativeExtension：" + manifest.EntryType);
        if (Activator.CreateInstance(type) is not INativeExtension extension)
            throw new InvalidOperationException("无法创建原生扩展实例：" + manifest.EntryType);

        string dataDir = Path.Combine(AppContext.BaseDirectory, "data", "native", manifest.Id);
        Directory.CreateDirectory(dataDir);
        var extensionContext = new NativeExtensionContext
        {
            ExtensionId = manifest.Id,
            ExtensionDirectory = descriptor.Directory,
            DataDirectory = dataDir,
            HostVersion = typeof(App).Assembly.GetName().Version?.ToString() ?? "",
            HostDirectory = AppContext.BaseDirectory,
        };
        object? view = extension.CreateView(extensionContext);
        return (view, context);
    }
}

internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _directory;
    private readonly AssemblyDependencyResolver? _resolver;

    public PluginLoadContext(string directory, string entryAssembly) : base("LyraNative:" + Path.GetFileName(directory), isCollectible: false)
    {
        _directory = directory;
        try { _resolver = new AssemblyDependencyResolver(Path.Combine(directory, entryAssembly)); }
        catch { _resolver = null; }
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        string? name = assemblyName.Name;
        if (string.IsNullOrEmpty(name)) return null;

        // 契约程序集必须和宿主使用同一份类型；显式返回默认上下文里已加载的契约。
        if (string.Equals(name, typeof(INativeExtension).Assembly.GetName().Name, StringComparison.Ordinal))
            return typeof(INativeExtension).Assembly;

        // 宿主已有的程序集（WinUI、WebView2、Lyra.NativeExtensions 等）统一回到默认加载上下文，
        // 避免同一个 WinUI 类型在两个 ALC 中变成两个不同的类型。
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll"))) return null;
        if (name == "Lyra.NativeExtensions" || name.StartsWith("System.", StringComparison.Ordinal)) return null;

        string? path = _resolver?.ResolveAssemblyToPath(assemblyName);
        if (path == null)
        {
            string candidate = Path.Combine(_directory, name + ".dll");
            if (File.Exists(candidate)) path = candidate;
        }
        return path != null ? LoadFromAssemblyPath(path) : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        string? path = _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (path == null)
        {
            string candidate = Path.Combine(_directory, unmanagedDllName);
            if (File.Exists(candidate)) path = candidate;
        }
        return path != null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
    }
}
