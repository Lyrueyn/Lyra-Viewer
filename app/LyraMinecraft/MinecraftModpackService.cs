using System.IO.Compression;
using System.Text.Json;

namespace LyraMinecraft;

public sealed record ModpackProgress(string Stage, double Ratio, string Detail);

public sealed record ModpackImportResult(
    string InstanceName, string InstanceDirectory, string BaseVersion, string Loader,
    string LoaderVersion, string VersionName, int DownloadedFiles, int ExtractedOverrides);

/// <summary>导入 Modrinth .mrpack：解析依赖、安装加载器、下载文件、校验哈希、解压 overrides。</summary>
public sealed class MinecraftModpackService
{
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LyraViewer/0.1.0 (https://github.com/Lyrueyn/Lyra-Viewer)");
        return http;
    }

    public async Task<ModpackImportResult> ImportAsync(MinecraftLauncherService launcher, string gameDirectory,
        string mrpackPath, string? instanceName = null, IProgress<ModpackProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(mrpackPath)) throw new FileNotFoundException("整合包文件不存在", mrpackPath);
        using var archive = ZipFile.OpenRead(mrpackPath);
        var indexEntry = archive.GetEntry("modrinth.index.json")
            ?? throw new InvalidDataException("不是有效的 Modrinth 整合包：缺少 modrinth.index.json");
        using var indexStream = indexEntry.Open();
        using var doc = await JsonDocument.ParseAsync(indexStream, cancellationToken: ct);
        var root = doc.RootElement;
        string packName = GetString(root, "name");
        string versionId = GetString(root, "versionId");
        if (!root.TryGetProperty("dependencies", out var deps) || deps.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("整合包缺少 dependencies。");
        string minecraft = GetString(deps, "minecraft");
        if (string.IsNullOrWhiteSpace(minecraft))
            throw new InvalidDataException("整合包没有声明 minecraft 版本。");

        MinecraftLoaderKind loader = MinecraftLoaderKind.Vanilla;
        string loaderVersion = "";
        foreach (string key in new[] { "fabric-loader", "quilt-loader", "neoforge", "forge" })
        {
            string value = GetString(deps, key);
            if (string.IsNullOrWhiteSpace(value)) continue;
            loader = key switch
            {
                "fabric-loader" => MinecraftLoaderKind.Fabric,
                "quilt-loader" => MinecraftLoaderKind.Quilt,
                "neoforge" => MinecraftLoaderKind.NeoForge,
                "forge" => MinecraftLoaderKind.Forge,
                _ => MinecraftLoaderKind.Vanilla,
            };
            loaderVersion = value;
            break;
        }
        if (loader == MinecraftLoaderKind.NeoForge && string.IsNullOrWhiteSpace(loaderVersion))
        {
            // 某些旧格式使用 neoforge 字段；保留空值由 CmlLib 选择最新版本。
        }

        string safeName = MinecraftLauncherService.SanitizeInstanceName(instanceName ?? packName);
        string instanceDir = MinecraftLauncherService.GetInstanceDirectory(gameDirectory, safeName);
        if (Directory.Exists(instanceDir) && Directory.EnumerateFileSystemEntries(instanceDir).Any())
            throw new InvalidOperationException("实例已存在且不是空目录：" + safeName);

        progress?.Report(new ModpackProgress("准备加载器", 0, loader + (string.IsNullOrWhiteSpace(loaderVersion) ? "" : " " + loaderVersion)));
        string targetVersion = await launcher.InstallAndLaunchAsync(gameDirectory, minecraft, "Player", 2048,
            ct, loader, launch: false, instanceName: safeName, loaderVersion: string.IsNullOrWhiteSpace(loaderVersion) ? null : loaderVersion);
        instanceDir = MinecraftLauncherService.GetInstanceDirectory(gameDirectory, safeName);

        int downloaded = 0;
        var files = root.TryGetProperty("files", out var farr) && farr.ValueKind == JsonValueKind.Array
            ? farr.EnumerateArray().ToList()
            : new List<JsonElement>();
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (f.TryGetProperty("env", out var env) && env.TryGetProperty("client", out var client) &&
                client.ValueKind == JsonValueKind.String && client.GetString() == "unsupported")
                continue;
            string path = GetString(f, "path");
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("整合包文件路径为空。");
            string target = SafeCombine(instanceDir, path);
            string url = "";
            if (f.TryGetProperty("downloads", out var downloads) && downloads.ValueKind == JsonValueKind.Array)
                foreach (var d in downloads.EnumerateArray())
                    if (d.ValueKind == JsonValueKind.String && Uri.TryCreate(d.GetString(), UriKind.Absolute, out var uri) &&
                        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    { url = d.GetString()!; break; }
            if (string.IsNullOrWhiteSpace(url)) throw new InvalidDataException("整合包文件没有可用下载地址：" + path);

            string sha512 = "", sha1 = "";
            if (f.TryGetProperty("hashes", out var hashes))
            {
                sha512 = GetString(hashes, "sha512");
                sha1 = GetString(hashes, "sha1");
            }
            bool valid = false;
            if (File.Exists(target))
            {
                string h512 = MinecraftContentService.HashFile(target, sha512: true);
                string h1 = MinecraftContentService.HashFile(target, sha512: false);
                valid = (string.IsNullOrEmpty(sha512) || h512.Equals(sha512, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(sha1) || h1.Equals(sha1, StringComparison.OrdinalIgnoreCase));
            }
            if (!valid) await DownloadAsync(url, target, sha512, sha1, ct);
            downloaded++;
            progress?.Report(new ModpackProgress("下载文件", files.Count > 0 ? (i + 1.0) / files.Count : 1,
                Path.GetFileName(path)));
        }

        int overrides = ExtractOverrides(archive, instanceDir, "overrides") +
                        ExtractOverrides(archive, instanceDir, "client-overrides");
        progress?.Report(new ModpackProgress("完成", 1, packName));
        return new ModpackImportResult(safeName, instanceDir, minecraft, loader.ToString(), loaderVersion,
            targetVersion, downloaded, overrides);
    }

    private static int ExtractOverrides(ZipArchive archive, string instanceDir, string prefix)
    {
        int count = 0;
        string prefixSlash = prefix + "/";
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(prefixSlash, StringComparison.OrdinalIgnoreCase)) continue;
            string relative = entry.FullName[prefixSlash.Length..].Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(relative) || relative.EndsWith('/')) continue;
            string target = SafeCombine(instanceDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            count++;
        }
        return count;
    }

    private static string SafeCombine(string root, string relative)
    {
        string normalized = relative.Replace('\\', '/').TrimStart('/');
        if (normalized.Split('/').Any(x => x == ".." || x == "."))
            throw new InvalidDataException("整合包包含非法路径：" + relative);
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("整合包路径越出实例目录：" + relative);
        return full;
    }

    private static async Task DownloadAsync(string url, string target, string sha512, string sha1, CancellationToken ct)
    {
        string temp = target + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(output, ct);
                string h512 = MinecraftContentService.HashFile(temp, sha512: true);
                string h1 = MinecraftContentService.HashFile(temp, sha512: false);
                if (!string.IsNullOrEmpty(sha512) && !h512.Equals(sha512, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-512 校验失败");
                if (!string.IsNullOrEmpty(sha1) && !h1.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-1 校验失败");
                File.Move(temp, target, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                if (attempt < 3) await Task.Delay(800 * attempt, ct);
            }
        }
        throw new IOException("下载失败：" + Path.GetFileName(target), last);
    }

    private static string GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
