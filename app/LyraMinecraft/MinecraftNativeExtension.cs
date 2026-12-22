using Lyra.NativeExtensions;

namespace LyraMinecraft;

public sealed class MinecraftNativeExtension : INativeExtension
{
    public string Id => "minecraft";
    public string DisplayName => "Minecraft 启动器";
    public string Version => "0.1.0";

    public object? CreateView(NativeExtensionContext context)
    {
        return new MinecraftLauncherView(context);
    }
}
