using System.Security.Cryptography;

namespace LyraMinecraft;

public enum MinecraftContentKind { Mods, ResourcePacks, ShaderPacks }

public sealed record MinecraftContentItem(string Name, string FullPath, bool Enabled, long Size, bool IsDirectory);

/// <summary>游戏目录里 mods / resourcepacks / shaderpacks 的本地文件操作。</summary>
public static class MinecraftContentService
{
    public static string GetDirectory(string gameDirectory, MinecraftContentKind kind) =>
        kind switch
        {
            MinecraftContentKind.Mods => Path.Combine(gameDirectory, "mods"),
            MinecraftContentKind.ResourcePacks => Path.Combine(gameDirectory, "resourcepacks"),
            MinecraftContentKind.ShaderPacks => Path.Combine(gameDirectory, "shaderpacks"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    public static IReadOnlyList<MinecraftContentItem> List(string gameDirectory, MinecraftContentKind kind)
    {
        string dir = GetDirectory(gameDirectory, kind);
        if (!Directory.Exists(dir)) return Array.Empty<MinecraftContentItem>();
        var list = new List<MinecraftContentItem>();
        foreach (string path in Directory.EnumerateFileSystemEntries(dir))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith('.') && name is not ".keep") continue;
            bool enabled = !name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            string display = enabled ? name : name[..^".disabled".Length];
            if (name is "desktop.ini") continue;
            try
            {
                bool isDir = Directory.Exists(path);
                long size = isDir ? 0 : new FileInfo(path).Length;
                list.Add(new MinecraftContentItem(display, path, enabled, size, isDir));
            }
            catch { }
        }
        return list.OrderByDescending(x => x.Enabled).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool SetEnabled(string gameDirectory, MinecraftContentKind kind, string name, bool enabled)
    {
        string dir = GetDirectory(gameDirectory, kind);
        string safe = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(safe) || safe != name) return false;
        string active = Path.Combine(dir, safe);
        string disabled = Path.Combine(dir, safe + ".disabled");
        try
        {
            bool existsActive = File.Exists(active) || Directory.Exists(active);
            bool existsDisabled = File.Exists(disabled) || Directory.Exists(disabled);
            if (enabled)
            {
                if (existsActive) return true;
                if (!existsDisabled) return false;
                if (Directory.Exists(disabled)) Directory.Move(disabled, active);
                else File.Move(disabled, active);
                return true;
            }
            if (existsDisabled) return true;
            if (!existsActive) return false;
            if (Directory.Exists(active)) Directory.Move(active, disabled);
            else File.Move(active, disabled);
            return true;
        }
        catch { return false; }
    }

    public static bool Delete(string gameDirectory, MinecraftContentKind kind, string name)
    {
        string dir = GetDirectory(gameDirectory, kind);
        string safe = Path.GetFileName(name);
        if (string.IsNullOrWhiteSpace(safe) || safe != name) return false;
        foreach (string candidate in new[] { Path.Combine(dir, safe), Path.Combine(dir, safe + ".disabled") })
        {
            try
            {
                if (Directory.Exists(candidate)) Directory.Delete(candidate, recursive: true);
                else if (File.Exists(candidate)) File.Delete(candidate);
            }
            catch { return false; }
        }
        return true;
    }

    public static string HashFile(string path, bool sha512 = true)
    {
        using var stream = File.OpenRead(path);
        using HashAlgorithm hash = sha512 ? SHA512.Create() : SHA1.Create();
        return Convert.ToHexString(hash.ComputeHash(stream)).ToLowerInvariant();
    }
}
