using System.Text.Json;

namespace LyraMinecraft;

public sealed record ModrinthSearchHit(
    string ProjectId, string Slug, string Title, string Description, string ProjectType,
    string Author, string IconUrl, long Downloads);

public sealed record ModrinthFile(
    string Filename, string Url, string Sha512, string Sha1, long Size, bool Primary);

public sealed record ModrinthDependency(string? ProjectId, string? VersionId, string DependencyType);

public sealed record ModrinthVersion(
    string Id, string ProjectId, string Name, string VersionNumber, DateTimeOffset DatePublished,
    IReadOnlyList<string> Loaders, IReadOnlyList<string> GameVersions,
    IReadOnlyList<ModrinthDependency> Dependencies, IReadOnlyList<ModrinthFile> Files);

public sealed record ModrinthProject(string Id, string Slug, string Title, string ProjectType, string Description);

public sealed record ModrinthInstallResult(
    string ProjectId, string Title, string VersionNumber, string TargetPath, int InstalledDependencies);

/// <summary>Modrinth 搜索、版本选择和依赖解析；只负责下载文件，不启动游戏。</summary>
public sealed class ModrinthService
{
    private static readonly HttpClient Http = CreateHttp();
    private static readonly object CacheLock = new();
    private readonly Dictionary<string, ModrinthProject?> _projectCache = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LyraViewer/0.1.0 (https://github.com/Lyrueyn/Lyra-Viewer)");
        return http;
    }

    public async Task<IReadOnlyList<ModrinthSearchHit>> SearchAsync(string query, string projectType,
        string gameVersion, MinecraftLoaderKind loader, int limit = 20, int offset = 0, CancellationToken ct = default)
    {
        var facets = new List<string[]>
        {
            new[] { "project_type:" + projectType },
            new[] { "versions:" + gameVersion },
        };
        if (projectType is "mod" or "modpack" && loader != MinecraftLoaderKind.Vanilla)
            facets.Add(new[] { "categories:" + LoaderId(loader) });
        string facetsJson = JsonSerializer.Serialize(facets);
        string url = "https://api.modrinth.com/v2/search" +
                     "?query=" + Uri.EscapeDataString(query ?? "") +
                     "&facets=" + Uri.EscapeDataString(facetsJson) +
                     "&limit=" + Math.Clamp(limit, 1, 50) + "&offset=" + Math.Max(0, offset);
        using var doc = await GetJsonAsync(url, ct);
        var hits = new List<ModrinthSearchHit>();
        if (doc.RootElement.TryGetProperty("hits", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var h in arr.EnumerateArray())
            {
                hits.Add(new ModrinthSearchHit(
                    GetString(h, "project_id"),
                    GetString(h, "slug"),
                    GetString(h, "title"),
                    GetString(h, "description"),
                    GetString(h, "project_type"),
                    GetString(h, "author"),
                    GetString(h, "icon_url"),
                    h.TryGetProperty("downloads", out var d) && d.TryGetInt64(out long n) ? n : 0));
            }
        }
        return hits;
    }

    public async Task<IReadOnlyList<ModrinthVersion>> GetVersionsAsync(string projectId, string gameVersion,
        MinecraftLoaderKind loader, CancellationToken ct = default, bool filterLoader = true)
    {
        string url = "https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId) + "/version" +
                     "?game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion }));
        if (filterLoader && loader != MinecraftLoaderKind.Vanilla)
            url += "&loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { LoaderId(loader) }));
        using var doc = await GetJsonAsync(url, ct);
        var list = new List<ModrinthVersion>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            var files = new List<ModrinthFile>();
            if (v.TryGetProperty("files", out var farr) && farr.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in farr.EnumerateArray())
                {
                    string sha512 = "", sha1 = "";
                    if (f.TryGetProperty("hashes", out var hashes))
                    {
                        if (hashes.TryGetProperty("sha512", out var s512)) sha512 = s512.GetString() ?? "";
                        if (hashes.TryGetProperty("sha1", out var s1)) sha1 = s1.GetString() ?? "";
                    }
                    files.Add(new ModrinthFile(
                        GetString(f, "filename"), GetString(f, "url"), sha512, sha1,
                        f.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long n) ? n : 0,
                        f.TryGetProperty("primary", out var p) && p.ValueKind == JsonValueKind.True));
                }
            }
            var deps = new List<ModrinthDependency>();
            if (v.TryGetProperty("dependencies", out var darr) && darr.ValueKind == JsonValueKind.Array)
            {
                foreach (var dep in darr.EnumerateArray())
                    deps.Add(new ModrinthDependency(GetStringNullable(dep, "project_id"), GetStringNullable(dep, "version_id"),
                        GetString(dep, "dependency_type")));
            }
            list.Add(new ModrinthVersion(
                GetString(v, "id"), GetString(v, "project_id"), GetString(v, "name"), GetString(v, "version_number"),
                v.TryGetProperty("date_published", out var dt) && dt.TryGetDateTimeOffset(out var date) ? date : default,
                ReadStrings(v, "loaders"), ReadStrings(v, "game_versions"), deps, files));
        }
        return list.OrderByDescending(x => x.DatePublished).ToList();
    }

    public async Task<ModrinthInstallResult> InstallAsync(string gameDirectory, string projectId, string projectType,
        string gameVersion, MinecraftLoaderKind loader, CancellationToken ct = default)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = await InstallCoreAsync(gameDirectory, projectId, projectType, gameVersion, loader, visited, ct, 0);
        return result with { InstalledDependencies = Math.Max(0, visited.Count - 1) };
    }

    private async Task<ModrinthInstallResult> InstallCoreAsync(string gameDirectory, string projectId, string? projectType,
        string gameVersion, MinecraftLoaderKind loader, HashSet<string> visited, CancellationToken ct, int depth)
    {
        if (depth > 12) throw new InvalidOperationException("Modrinth 依赖层级过深，已停止。");
        if (!visited.Add(projectId)) return new ModrinthInstallResult(projectId, projectId, "", "", 0);
        var project = await GetProjectAsync(projectId, ct);
        string actualType = project?.ProjectType ?? projectType ?? "mod";
        var versions = await GetVersionsAsync(projectId, gameVersion, loader, ct, actualType is "mod" or "modpack");
        if (versions.Count == 0)
            throw new InvalidOperationException($"没有找到 {project?.Title ?? projectId} 的 {gameVersion} 兼容版本。");
        var version = versions[0];
        var file = version.Files.FirstOrDefault(f => f.Primary) ?? version.Files.FirstOrDefault();
        if (file == null) throw new InvalidOperationException("该 Modrinth 版本没有可下载文件。");
        MinecraftContentKind kind = actualType switch
        {
            "resourcepack" => MinecraftContentKind.ResourcePacks,
            "shader" => MinecraftContentKind.ShaderPacks,
            _ => MinecraftContentKind.Mods,
        };
        string dir = MinecraftContentService.GetDirectory(gameDirectory, kind);
        Directory.CreateDirectory(dir);
        string filename = Path.GetFileName(file.Filename);
        if (string.IsNullOrWhiteSpace(filename)) throw new InvalidOperationException("下载文件名无效。");
        string target = Path.Combine(dir, filename);
        if (!File.Exists(target) || (!string.IsNullOrEmpty(file.Sha512) &&
                                     !string.Equals(MinecraftContentService.HashFile(target), file.Sha512, StringComparison.OrdinalIgnoreCase)))
            await DownloadFileAsync(file, target, ct);

        int deps = 0;
        foreach (var dep in version.Dependencies.Where(d => d.DependencyType == "required" && !string.IsNullOrWhiteSpace(d.ProjectId)))
        {
            var child = await InstallCoreAsync(gameDirectory, dep.ProjectId!, null, gameVersion, loader, visited, ct, depth + 1);
            deps++;
        }
        return new ModrinthInstallResult(projectId, project?.Title ?? version.Name, version.VersionNumber, target, deps);
    }

    private async Task<ModrinthProject?> GetProjectAsync(string projectId, CancellationToken ct)
    {
        lock (CacheLock)
            if (_projectCache.TryGetValue(projectId, out var cached)) return cached;
        try
        {
            using var doc = await GetJsonAsync("https://api.modrinth.com/v2/project/" + Uri.EscapeDataString(projectId), ct);
            var p = new ModrinthProject(
                GetString(doc.RootElement, "id"), GetString(doc.RootElement, "slug"),
                GetString(doc.RootElement, "title"), GetString(doc.RootElement, "project_type"),
                GetString(doc.RootElement, "description"));
            lock (CacheLock) _projectCache[projectId] = p;
            return p;
        }
        catch
        {
            lock (CacheLock) _projectCache[projectId] = null;
            return null;
        }
    }

    private static async Task DownloadFileAsync(ModrinthFile file, string target, CancellationToken ct)
    {
        string temp = target + ".part";
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var response = await Http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    await input.CopyToAsync(output, ct);
                string sha = MinecraftContentService.HashFile(temp);
                if (!string.IsNullOrWhiteSpace(file.Sha512) &&
                    !string.Equals(sha, file.Sha512, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-512 校验失败：" + file.Filename);
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                return;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                if (attempt == 3) throw;
                await Task.Delay(800 * attempt, ct);
            }
        }
    }

    private static async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var response = await Http.GetAsync(url, ct);
                response.EnsureSuccessStatusCode();
                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                return JsonDocument.Parse(bytes);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                if (attempt < 3) await Task.Delay(700 * attempt, ct);
            }
        }
        throw new HttpRequestException("Modrinth API 请求失败：" + last?.Message, last);
    }

    private static string LoaderId(MinecraftLoaderKind loader) => loader switch
    {
        MinecraftLoaderKind.Fabric => "fabric",
        MinecraftLoaderKind.Quilt => "quilt",
        MinecraftLoaderKind.Forge => "forge",
        MinecraftLoaderKind.NeoForge => "neoforge",
        _ => "vanilla",
    };

    private static string GetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? GetStringNullable(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IReadOnlyList<string> ReadStrings(JsonElement el, string name)
    {
        var list = new List<string>();
        if (el.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var item in arr.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? "");
        return list;
    }
}
