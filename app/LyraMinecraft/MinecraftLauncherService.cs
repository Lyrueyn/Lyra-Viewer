extern alias NeoForgePkg;
using System.Diagnostics;
using System.Text.Json;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ModLoaders.QuiltMC;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.Version;
using CmlLib.Core.VersionMetadata;
using ForgeInstallOptions = CmlLib.Core.Installer.Forge.ForgeInstallOptions;
using ForgeInstaller = CmlLib.Core.Installer.Forge.ForgeInstaller;
using NeoForgeInstallOptions = NeoForgePkg::CmlLib.Core.Installer.NeoForge.Installers.NeoForgeInstallOptions;
using NeoForgeInstaller = NeoForgePkg::CmlLib.Core.Installer.NeoForge.NeoForgeInstaller;

namespace LyraMinecraft;

public sealed record MinecraftVersionInfo(string Name, string Type, DateTimeOffset ReleaseTime, bool Installed);
public enum MinecraftLoaderKind { Vanilla, Fabric, Quilt, Forge, NeoForge }

/// <summary>
/// 启动核心：不依赖任何 WinUI 类型，后续 UI 可以完全替换而不动这一层。
/// </summary>
public sealed class MinecraftLauncherService
{
    private Process? _gameProcess;
    private CancellationTokenSource? _operationCts;
    private MSession? _microsoftSession;
    private JELoginHandler? _loginHandler;
    private long _lastFileTick;
    private long _lastByteTick;

    public event Action<string>? StatusChanged;
    public event Action<string>? LogReceived;
    public event Action<double, string>? ProgressChanged;
    public event Action<int?>? GameExited;

    public bool IsGameRunning => _gameProcess is { HasExited: false };
    public bool HasMicrosoftAccount => _microsoftSession != null;
    public string? MicrosoftAccountName => _microsoftSession?.Username;

    public static MinecraftPath CreatePath(string gameDirectory)
    {
        string full = Path.GetFullPath(gameDirectory);
        Directory.CreateDirectory(full);
        return new MinecraftPath(full);
    }

    public async Task<IReadOnlyList<MinecraftVersionInfo>> GetVersionsAsync(string gameDirectory, CancellationToken ct)
    {
        var path = CreatePath(gameDirectory);
        var launcher = new MinecraftLauncher(path);
        var versions = await launcher.GetAllVersionsAsync(ct);
        var list = new List<MinecraftVersionInfo>();
        foreach (var v in versions)
        {
            MVersionType type;
            try { type = v.GetVersionType(); } catch { continue; }
            // 第一版先显示正式版和本地自定义/已安装版本；快照可以后续加开关。
            if (type != MVersionType.Release && type != MVersionType.Custom) continue;
            string localDir = Path.Combine(path.Versions, v.Name);
            list.Add(new MinecraftVersionInfo(v.Name, v.Type ?? "", v.ReleaseTime,
                Directory.Exists(localDir) && File.Exists(Path.Combine(localDir, v.Name + ".json"))));
        }
        return list.OrderByDescending(x => x.Installed)
            .ThenByDescending(x => x.ReleaseTime)
            .ThenByDescending(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .Take(150)
            .ToList();
    }

    public async Task<string> LoginMicrosoftAsync(CancellationToken ct)
    {
        StatusChanged?.Invoke("正在打开微软登录窗口…");
        _loginHandler = JELoginHandlerBuilder.BuildDefault();
        var session = await _loginHandler.AuthenticateInteractively(ct);
        if (session == null || string.IsNullOrWhiteSpace(session.Username))
            throw new InvalidOperationException("微软账号登录没有返回有效会话。");
        _microsoftSession = session;
        StatusChanged?.Invoke("微软账号已登录：" + session.Username);
        return session.Username;
    }

    public async Task<string?> TryRestoreMicrosoftAsync(CancellationToken ct)
    {
        try
        {
            _loginHandler ??= JELoginHandlerBuilder.BuildDefault();
            var session = await _loginHandler.AuthenticateSilently(ct);
            if (session != null && !string.IsNullOrWhiteSpace(session.Username))
            {
                _microsoftSession = session;
                StatusChanged?.Invoke("已恢复微软账号：" + session.Username);
                return session.Username;
            }
        }
        catch
        {
            // 没有保存的账号或令牌已过期；保持离线模式，不弹出登录窗口。
        }
        return null;
    }

    public async Task SignOutMicrosoftAsync(CancellationToken ct = default)
    {
        try { if (_loginHandler != null) await _loginHandler.Signout(ct); } catch { }
        _microsoftSession = null;
        StatusChanged?.Invoke("已退出微软账号，将使用离线账号。");
    }

    public async Task<string> InstallAndLaunchAsync(string gameDirectory, string versionName, string username,
        int memoryMb, CancellationToken ct, MinecraftLoaderKind loader = MinecraftLoaderKind.Vanilla, bool launch = true,
        string? instanceName = null, string? loaderVersion = null)
    {
        if (string.IsNullOrWhiteSpace(versionName)) throw new InvalidOperationException("请先选择游戏版本");
        if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("请填写玩家名");
        if (memoryMb < 512) throw new InvalidOperationException("内存至少 512 MB");

        _operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _operationCts.Token;
        var path = CreatePath(gameDirectory);
        var launcher = new MinecraftLauncher(path);
        StatusChanged?.Invoke("读取版本信息…");

        string targetVersion = versionName;
        if (loader != MinecraftLoaderKind.Vanilla)
        {
            token.ThrowIfCancellationRequested();
            targetVersion = await InstallLoaderAsync(launcher, path, versionName, loader, token, loaderVersion);
            StatusChanged?.Invoke("加载器已生成版本：" + targetVersion + "，检查游戏文件…");
        }

        var version = await launcher.GetVersionAsync(targetVersion, token);
        StatusChanged?.Invoke("检查并安装游戏文件…");

        var fileProgress = new InlineProgress<InstallerProgressChangedEventArgs>(e =>
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastFileTick) < 200) return;
            Interlocked.Exchange(ref _lastFileTick, now);
            string text = e.TotalTasks > 0 ? $"{e.ProgressedTasks}/{e.TotalTasks}  {e.Name}" : (e.Name ?? "");
            double ratio = e.TotalTasks > 0 ? e.ProgressedTasks / (double)e.TotalTasks : 0;
            ProgressChanged?.Invoke(Math.Clamp(ratio, 0, 1), text);
        });
        var byteProgress = new InlineProgress<ByteProgress>(e =>
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastByteTick) < 150) return;
            Interlocked.Exchange(ref _lastByteTick, now);
            long total = Math.Max(e.TotalBytes, 1);
            ProgressChanged?.Invoke(Math.Clamp(e.ProgressedBytes / total, 0, 1),
                $"下载 {e.ProgressedBytes / 1048576.0:0.0}/{total / 1048576.0:0.0} MB");
        });

        await InstallWithRetryAsync(launcher, version, fileProgress, byteProgress, token);
        token.ThrowIfCancellationRequested();

        MinecraftPath? instancePath = null;
        if (!string.IsNullOrWhiteSpace(instanceName))
        {
            instancePath = PrepareInstance(path, instanceName!, targetVersion, loader, loaderVersion);
        }

        if (!launch)
        {
            StatusChanged?.Invoke("安装完成：" + targetVersion + "（未启动游戏）");
            return targetVersion;
        }

        string? javaPath = launcher.GetJavaPath(version) ?? launcher.GetDefaultJavaPath();
        if (string.IsNullOrWhiteSpace(javaPath))
            throw new InvalidOperationException("没有找到可用的 Java 运行时；Mojang Java 下载可能在下载阶段失败了。");

        StatusChanged?.Invoke("构建启动参数，准备启动 " + targetVersion + "…");
        var option = new MLaunchOption
        {
            Session = _microsoftSession ?? MSession.CreateOfflineSession(username.Trim()),
            JavaPath = javaPath,
            MaximumRamMb = memoryMb,
            MinimumRamMb = Math.Min(512, memoryMb / 2),
            ScreenWidth = 1280,
            ScreenHeight = 720,
            GameLauncherName = "Lyra Viewer",
            GameLauncherVersion = "0.1.0",
            Path = instancePath,
        };
        Process process = await launcher.BuildProcessAsync(targetVersion, option, token);
        AttachGameProcess(process);
        string accountLabel = _microsoftSession != null ? "微软账号：" + _microsoftSession.Username : "离线账号：" + username.Trim();
        StatusChanged?.Invoke("正在启动 Minecraft " + targetVersion + "（" + accountLabel + "）…");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        StatusChanged?.Invoke("Minecraft " + targetVersion + " 已启动；日志会显示在下方。");
        return targetVersion;
    }

    private async Task<string> InstallLoaderAsync(MinecraftLauncher launcher, MinecraftPath path,
        string gameVersion, MinecraftLoaderKind loader, CancellationToken ct, string? loaderVersion = null)
    {
        var http = new HttpClient();
        switch (loader)
        {
            case MinecraftLoaderKind.Fabric:
            {
                StatusChanged?.Invoke("正在安装 Fabric…");
                var installer = new FabricInstaller(http);
                var installed = await RetryLoaderAsync(() => string.IsNullOrWhiteSpace(loaderVersion)
                    ? installer.Install(gameVersion, path)
                    : installer.Install(gameVersion, loaderVersion!, path), ct);
                if (string.IsNullOrWhiteSpace(installed)) throw new InvalidOperationException("Fabric 安装没有返回版本名。");
                return installed;
            }
            case MinecraftLoaderKind.Quilt:
            {
                StatusChanged?.Invoke("正在安装 Quilt…");
                var installer = new QuiltInstaller(http);
                var installed = await RetryLoaderAsync(() => string.IsNullOrWhiteSpace(loaderVersion)
                    ? installer.Install(gameVersion, path)
                    : installer.Install(gameVersion, loaderVersion!, path), ct);
                if (string.IsNullOrWhiteSpace(installed)) throw new InvalidOperationException("Quilt 安装没有返回版本名。");
                return installed;
            }
            case MinecraftLoaderKind.Forge:
            {
                string? javaPath = await EnsureBaseAndJavaAsync(launcher, gameVersion, ct);
                StatusChanged?.Invoke("正在安装 Forge（会下载 Forge 安装器并运行它）…");
                var options = new ForgeInstallOptions
                {
                    JavaPath = javaPath,
                    FileProgress = MakeFileProgress(),
                    ByteProgress = MakeByteProgress(),
                    InstallerOutput = new InlineProgress<string>(line => LogReceived?.Invoke("[forge] " + line)),
                    CancellationToken = ct,
                };
                var forgeInstaller = new ForgeInstaller(launcher);
                var installed = await RetryLoaderAsync(() => string.IsNullOrWhiteSpace(loaderVersion)
                    ? forgeInstaller.Install(gameVersion, options)
                    : forgeInstaller.Install(gameVersion, loaderVersion!, options), ct);
                if (string.IsNullOrWhiteSpace(installed)) throw new InvalidOperationException("Forge 安装没有返回版本名。");
                return installed;
            }
            case MinecraftLoaderKind.NeoForge:
            {
                string? javaPath = await EnsureBaseAndJavaAsync(launcher, gameVersion, ct);
                StatusChanged?.Invoke("正在安装 NeoForge（会下载 NeoForge 安装器并运行它）…");
                var options = new NeoForgeInstallOptions
                {
                    JavaPath = javaPath,
                    FileProgress = MakeFileProgress(),
                    ByteProgress = MakeByteProgress(),
                    InstallerOutput = new InlineProgress<string>(line => LogReceived?.Invoke("[neoforge] " + line)),
                    CancellationToken = ct,
                };
                var neoInstaller = new NeoForgeInstaller(launcher);
                var installed = await RetryLoaderAsync(() => string.IsNullOrWhiteSpace(loaderVersion)
                    ? neoInstaller.Install(gameVersion, options)
                    : neoInstaller.Install(gameVersion, loaderVersion!, options), ct);
                if (string.IsNullOrWhiteSpace(installed)) throw new InvalidOperationException("NeoForge 安装没有返回版本名。");
                return installed;
            }
            default:
                return gameVersion;
        }
    }

    private async Task<string?> EnsureBaseAndJavaAsync(MinecraftLauncher launcher, string gameVersion, CancellationToken ct)
    {
        StatusChanged?.Invoke("准备原版文件与 Java 运行时（安装器需要 Java）…");
        var baseVersion = await launcher.GetVersionAsync(gameVersion, ct);
        await InstallWithRetryAsync(launcher, baseVersion, MakeFileProgress(), MakeByteProgress(), ct);
        return launcher.GetJavaPath(baseVersion) ?? launcher.GetDefaultJavaPath();
    }

    private static async Task<T> RetryLoaderAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try { return await action(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                if (attempt < 3) await Task.Delay(1200 * attempt, ct);
            }
        }
        throw last ?? new InvalidOperationException("加载器安装失败");
    }

    private static async Task InstallWithRetryAsync(MinecraftLauncher launcher, IVersion version,
        IProgress<InstallerProgressChangedEventArgs> fileProgress, IProgress<ByteProgress> byteProgress,
        CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                await launcher.InstallAsync(version, fileProgress, byteProgress, ct);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                last = ex;
                if (attempt < 3) await Task.Delay(1000 * attempt, ct);
            }
        }
        throw last ?? new InvalidOperationException("安装失败");
    }

    public static string GetInstanceDirectory(string gameDirectory, string instanceName) =>
        Path.Combine(Path.GetFullPath(gameDirectory), "instances", SanitizeInstanceName(instanceName));

    public static string SanitizeInstanceName(string name)
    {
        string cleaned = new string((name ?? "").Trim().Select(ch =>
            Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim('.', ' ');
        if (cleaned.Length > 64) cleaned = cleaned[..64];
        return string.IsNullOrWhiteSpace(cleaned) ? "instance" : cleaned;
    }

    public static IReadOnlyList<string> ListInstances(string gameDirectory)
    {
        string root = Path.Combine(Path.GetFullPath(gameDirectory), "instances");
        if (!Directory.Exists(root)) return Array.Empty<string>();
        return Directory.GetDirectories(root)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private MinecraftPath PrepareInstance(MinecraftPath shared, string instanceName, string versionName,
        MinecraftLoaderKind loader, string? loaderVersion)
    {
        string dir = GetInstanceDirectory(shared.BasePath, instanceName);
        Directory.CreateDirectory(dir);
        foreach (string sub in new[] { "mods", "resourcepacks", "shaderpacks", "saves", "config" })
            Directory.CreateDirectory(Path.Combine(dir, sub));
        EnsureJunction(Path.Combine(dir, "assets"), shared.Assets);
        EnsureJunction(Path.Combine(dir, "libraries"), shared.Library);
        EnsureJunction(Path.Combine(dir, "versions"), shared.Versions);
        try
        {
            if (Directory.Exists(shared.Runtime))
                EnsureJunction(Path.Combine(dir, "runtime"), shared.Runtime);
        }
        catch { }
        try
        {
            var meta = new
            {
                name = Path.GetFileName(dir),
                version = versionName,
                loader = loader.ToString(),
                loaderVersion = loaderVersion ?? "",
                createdAt = DateTimeOffset.Now,
            };
            File.WriteAllText(Path.Combine(dir, "instance.json"), JsonSerializer.Serialize(meta,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
        LogReceived?.Invoke("实例目录已准备：" + dir);
        return new MinecraftPath(dir);
    }

    private void EnsureJunction(string link, string target)
    {
        if (Directory.Exists(link) || File.Exists(link)) return;
        if (!Directory.Exists(target)) return;
        try
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(link);
            psi.ArgumentList.Add(target);
            using var p = Process.Start(psi);
            if (p == null) return;
            p.WaitForExit(5000);
            if (p.ExitCode != 0)
                LogReceived?.Invoke("创建目录联接失败：" + link + " -> " + target + " (" + p.ExitCode + ")");
        }
        catch (Exception ex)
        {
            LogReceived?.Invoke("创建目录联接异常：" + ex.Message);
        }
    }

    private IProgress<InstallerProgressChangedEventArgs> MakeFileProgress() => new InlineProgress<InstallerProgressChangedEventArgs>(e =>
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastFileTick) < 200) return;
        Interlocked.Exchange(ref _lastFileTick, now);
        string text = e.TotalTasks > 0 ? $"{e.ProgressedTasks}/{e.TotalTasks}  {e.Name}" : (e.Name ?? "");
        double ratio = e.TotalTasks > 0 ? e.ProgressedTasks / (double)e.TotalTasks : 0;
        ProgressChanged?.Invoke(Math.Clamp(ratio, 0, 1), text);
    });

    private IProgress<ByteProgress> MakeByteProgress() => new InlineProgress<ByteProgress>(e =>
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastByteTick) < 150) return;
        Interlocked.Exchange(ref _lastByteTick, now);
        long total = Math.Max(e.TotalBytes, 1);
        ProgressChanged?.Invoke(Math.Clamp(e.ProgressedBytes / total, 0, 1),
            $"下载 {e.ProgressedBytes / 1048576.0:0.0}/{total / 1048576.0:0.0} MB");
    });

    private void AttachGameProcess(Process process)
    {
        try
        {
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.CreateNoWindow = true;
        }
        catch { }
        process.EnableRaisingEvents = true;
        process.OutputDataReceived += (_, e) => { if (e.Data != null) LogReceived?.Invoke(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) LogReceived?.Invoke("[stderr] " + e.Data); };
        process.Exited += (_, _) =>
        {
            int? code = null;
            try { code = process.ExitCode; } catch { }
            GameExited?.Invoke(code);
            StatusChanged?.Invoke("Minecraft 已退出" + (code.HasValue ? "，退出码 " + code.Value : ""));
            if (ReferenceEquals(_gameProcess, process)) _gameProcess = null;
        };
        _gameProcess = process;
    }

    public void CancelInstall()
    {
        try { _operationCts?.Cancel(); } catch { }
    }

    public void StopGame()
    {
        try
        {
            if (_gameProcess is { HasExited: false })
            {
                _gameProcess.Kill(entireProcessTree: true);
                StatusChanged?.Invoke("已请求结束 Minecraft 进程。");
            }
        }
        catch (Exception ex)
        {
            LogReceived?.Invoke("停止游戏失败：" + ex.Message);
        }
    }

    public void Dispose()
    {
        try { _operationCts?.Cancel(); } catch { }
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public InlineProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }
}
