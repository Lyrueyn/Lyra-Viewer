using System.Diagnostics;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Installers;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.VersionMetadata;

namespace LyraMinecraft;

public sealed record MinecraftVersionInfo(string Name, string Type, DateTimeOffset ReleaseTime, bool Installed);

/// <summary>
/// 启动核心：不依赖任何 WinUI 类型，后续 UI 可以完全替换而不动这一层。
/// </summary>
public sealed class MinecraftLauncherService
{
    private Process? _gameProcess;
    private CancellationTokenSource? _operationCts;
    private long _lastFileTick;
    private long _lastByteTick;

    public event Action<string>? StatusChanged;
    public event Action<string>? LogReceived;
    public event Action<double, string>? ProgressChanged;
    public event Action<int?>? GameExited;

    public bool IsGameRunning => _gameProcess is { HasExited: false };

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

    public async Task InstallAndLaunchAsync(string gameDirectory, string versionName, string username,
        int memoryMb, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(versionName)) throw new InvalidOperationException("请先选择游戏版本");
        if (string.IsNullOrWhiteSpace(username)) throw new InvalidOperationException("请填写玩家名");
        if (memoryMb < 512) throw new InvalidOperationException("内存至少 512 MB");

        _operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _operationCts.Token;
        var path = CreatePath(gameDirectory);
        var launcher = new MinecraftLauncher(path);
        StatusChanged?.Invoke("读取版本信息…");

        var version = await launcher.GetVersionAsync(versionName, token);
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

        await launcher.InstallAsync(version, fileProgress, byteProgress, token);
        token.ThrowIfCancellationRequested();

        string? javaPath = launcher.GetJavaPath(version) ?? launcher.GetDefaultJavaPath();
        if (string.IsNullOrWhiteSpace(javaPath))
            throw new InvalidOperationException("没有找到可用的 Java 运行时；Mojang Java 下载可能在下载阶段失败了。");

        StatusChanged?.Invoke("构建启动参数，准备启动 " + versionName + "…");
        var option = new MLaunchOption
        {
            Session = MSession.CreateOfflineSession(username.Trim()),
            JavaPath = javaPath,
            MaximumRamMb = memoryMb,
            MinimumRamMb = Math.Min(512, memoryMb / 2),
            ScreenWidth = 1280,
            ScreenHeight = 720,
            GameLauncherName = "Lyra Viewer",
            GameLauncherVersion = "0.1.0",
        };
        Process process = await launcher.BuildProcessAsync(versionName, option, token);
        AttachGameProcess(process);
        StatusChanged?.Invoke("正在启动 Minecraft " + versionName + "（离线账号：" + username.Trim() + "）…");
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        StatusChanged?.Invoke("Minecraft " + versionName + " 已启动；日志会显示在下方。");
    }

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
