using System.Text.Json;

namespace WinUIGui.NativeExtensions;

/// <summary>原生扩展目录里的 extension.json。</summary>
public sealed class NativeExtensionManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string NavLabel { get; set; } = "";
    public string Version { get; set; } = "";
    public string Description { get; set; } = "";
    public string EntryAssembly { get; set; } = "";
    public string EntryType { get; set; } = "";
    public int NativeApiVersion { get; set; } = 1;
    public string Glyph { get; set; } = "";
    public int Order { get; set; } = 100;
}

public sealed class NativeExtensionDescriptor
{
    public NativeExtensionManifest Manifest { get; init; } = new();
    public string Directory { get; init; } = "";
}

internal static class NativeExtensionManifestReader
{
    public static NativeExtensionManifest? TryRead(string directory)
    {
        try
        {
            string path = Path.Combine(directory, "extension.json");
            if (!File.Exists(path)) return null;
            var manifest = JsonSerializer.Deserialize<NativeExtensionManifest>(
                File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id) ||
                string.IsNullOrWhiteSpace(manifest.EntryAssembly) ||
                string.IsNullOrWhiteSpace(manifest.EntryType))
                return null;
            if (string.IsNullOrWhiteSpace(manifest.Name)) manifest.Name = manifest.Id;
            if (string.IsNullOrWhiteSpace(manifest.NavLabel)) manifest.NavLabel = manifest.Name;
            return manifest;
        }
        catch
        {
            return null;
        }
    }
}
