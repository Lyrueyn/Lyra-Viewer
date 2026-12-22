using Lyra.NativeExtensions;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Text.Json;

namespace LyraMinecraft;

/// <summary>临时验证界面：原生 WinUI 控件，后续可整体替换为正式 UI。</summary>
internal sealed class MinecraftLauncherView : UserControl, IDisposable
{
    private readonly MinecraftLauncherService _service = new();
    private readonly string _defaultGameDir;
    private readonly string _settingsPath;
    private readonly TextBox _gameDirBox;
    private readonly TextBox _usernameBox;
    private readonly TextBox _memoryBox;
    private readonly ComboBox _versionBox;
    private readonly ComboBox _loaderBox;
    private readonly Button _loginButton;
    private readonly Button _logoutButton;
    private readonly TextBlock _accountText;
    private readonly Button _refreshButton;
    private readonly Button _launchButton;
    private readonly Button _installButton;
    private readonly Button _stopButton;
    private readonly ProgressBar _progress;
    private readonly TextBlock _statusText;
    private readonly TextBlock _progressText;
    private readonly TextBox _logBox;
    private CancellationTokenSource? _viewCts;
    private bool _initialized;
    private bool _disposed;

    public MinecraftLauncherView(NativeExtensionContext context)
    {
        _settingsPath = Path.Combine(context.DataDirectory, "settings.json");
        var saved = LoadSettings();
        _defaultGameDir = string.IsNullOrWhiteSpace(saved?.GameDirectory)
            ? Path.Combine(context.DataDirectory, ".minecraft")
            : saved!.GameDirectory;
        string initialUsername = string.IsNullOrWhiteSpace(saved?.Username) ? "Player" : saved!.Username!;
        int initialMemory = saved?.MemoryMb is >= 512 ? saved.MemoryMb : 2048;
        int initialLoader = Math.Clamp(saved?.LoaderIndex ?? 0, 0, 4);
        RequestedTheme = ElementTheme.Dark;

        var title = new TextBlock
        {
            Text = "Minecraft 启动器",
            FontSize = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
        };
        var subtitle = new TextBlock
        {
            Text = "核心验证界面 · CmlLib.Core 原生插件 · 支持离线 / 微软账号、原版与 Fabric / Quilt / Forge / NeoForge 安装、Java 自动获取与启动",
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Colors.White),
        };

        _gameDirBox = MakeTextBox(_defaultGameDir);
        _usernameBox = MakeTextBox(initialUsername);
        _memoryBox = MakeTextBox(initialMemory.ToString());
        _versionBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "先点「刷新版本」",
        };
        _loaderBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Items = { "原版", "Fabric", "Quilt", "Forge", "NeoForge" },
            SelectedIndex = initialLoader,
        };
        _accountText = new TextBlock
        {
            Text = "当前账号：离线模式",
            Foreground = new SolidColorBrush(Colors.White),
        };
        _loginButton = MakeButton("微软账号登录");
        _logoutButton = MakeButton("退出微软账号");
        _logoutButton.IsEnabled = false;
        _loginButton.Click += async (_, _) => await LoginMicrosoftAsync();
        _logoutButton.Click += async (_, _) => await LogoutMicrosoftAsync();

        _refreshButton = MakeButton("刷新版本");
        _launchButton = MakeButton("安装并启动");
        _installButton = MakeButton("仅安装");
        _stopButton = MakeButton("取消 / 停止游戏");
        _stopButton.IsEnabled = false;
        _refreshButton.Click += async (_, _) => await RefreshVersionsAsync();
        _launchButton.Click += async (_, _) => await InstallAsync(launch: true);
        _installButton.Click += async (_, _) => await InstallAsync(launch: false);
        _stopButton.Click += (_, _) => StopOrCancel();

        _progress = new ProgressBar
        {
            Height = 6,
            IsIndeterminate = false,
            Value = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _statusText = new TextBlock
        {
            Text = "正在准备…",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Colors.White),
        };
        _progressText = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Colors.White),
        };
        _logBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 180,
            MaxHeight = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            PlaceholderText = "安装 / 启动日志会显示在这里",
        };

        var root = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(28, 24, 28, 24),
            Children =
            {
                title, subtitle,
                Label("游戏目录（默认独立目录，不碰系统 .minecraft）"),
                _gameDirBox,
                Label("版本（正式版；已安装的自定义版本也会列出）"),
                _versionBox,
                Label("加载器（原生核心支持；第一版自动选择最新稳定版）"),
                _loaderBox,
                Label("账号"),
                _accountText,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { _loginButton, _logoutButton },
                },
                Label("离线玩家名"),
                _usernameBox,
                Label("最大内存（MB）"),
                _memoryBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { _refreshButton, _launchButton, _installButton, _stopButton },
                },
                _progress,
                _statusText,
                _progressText,
                Label("日志"),
                _logBox,
            },
        };
        Content = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _service.StatusChanged += OnStatus;
        _service.ProgressChanged += OnProgress;
        _service.LogReceived += OnLog;
        _service.GameExited += OnGameExited;
        Loaded += (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            _ = RefreshVersionsAsync();
            _ = TryRestoreMicrosoftAsync();
        };
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Opacity = 0.72,
        Foreground = new SolidColorBrush(Colors.White),
    };

    private static TextBox MakeTextBox(string text) => new()
    {
        Text = text,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static Button MakeButton(string text) => new()
    {
        Content = text,
        MinWidth = 96,
    };

    private LauncherSettings? LoadSettings()
    {
        try
        {
            if (!File.Exists(_settingsPath)) return null;
            return JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(_settingsPath));
        }
        catch { return null; }
    }

    private void SaveSettings()
    {
        try
        {
            int.TryParse(_memoryBox.Text.Trim(), out int memory);
            var snapshot = new LauncherSettings
            {
                GameDirectory = _gameDirBox.Text.Trim(),
                Username = _usernameBox.Text.Trim(),
                MemoryMb = memory >= 512 ? memory : 2048,
                LoaderIndex = Math.Clamp(_loaderBox.SelectedIndex, 0, 4),
            };
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(snapshot));
        }
        catch { }
    }

    private void Ui(Action action)
    {
        if (_disposed) return;
        try
        {
            if (DispatcherQueue.HasThreadAccess) action();
            else DispatcherQueue.TryEnqueue(() => { if (!_disposed) action(); });
        }
        catch { }
    }

    private void OnStatus(string message) => Ui(() =>
    {
        _statusText.Text = message;
        _progress.IsIndeterminate = false;
    });

    private void OnProgress(double ratio, string text) => Ui(() =>
    {
        _progress.IsIndeterminate = false;
        _progress.Value = Math.Clamp(ratio, 0, 1) * 100;
        _progressText.Text = text;
    });

    private void OnLog(string line) => Ui(() => AppendLog(line));

    private void OnGameExited(int? code) => Ui(() =>
    {
        _launchButton.IsEnabled = true;
        _installButton.IsEnabled = true;
        _stopButton.IsEnabled = false;
        _refreshButton.IsEnabled = true;
    });

    private void AppendLog(string line)
    {
        if (_logBox.Text.Length > 150_000) _logBox.Text = _logBox.Text[^100_000..];
        _logBox.Text += line + Environment.NewLine;
        _logBox.SelectionStart = _logBox.Text.Length;
    }

    private async Task RefreshVersionsAsync()
    {
        if (_disposed) return;
        SaveSettings();
        _refreshButton.IsEnabled = false;
        _launchButton.IsEnabled = false;
        _installButton.IsEnabled = false;
        _progress.IsIndeterminate = true;
        _statusText.Text = "正在读取 Mojang 版本列表…";
        _progressText.Text = "";
        _viewCts?.Cancel();
        _viewCts?.Dispose();
        _viewCts = new CancellationTokenSource();
        var token = _viewCts.Token;
        try
        {
            var versions = await _service.GetVersionsAsync(_gameDirBox.Text.Trim(), token);
            token.ThrowIfCancellationRequested();
            Ui(() =>
            {
                _versionBox.Items.Clear();
                foreach (var v in versions)
                    _versionBox.Items.Add(v.Installed ? "● " + v.Name : v.Name);
                if (_versionBox.Items.Count > 0) _versionBox.SelectedIndex = 0;
                _statusText.Text = versions.Count == 0
                    ? "没有读到版本列表；检查网络后点「刷新版本」。"
                    : $"已读取 {versions.Count} 个正式版本" +
                      (versions.Any(x => x.Installed) ? "（带 ● 的是本机已有版本）" : "");
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppendLog("刷新版本失败：" + ex);
            Ui(() => _statusText.Text = "刷新版本失败：" + ex.Message);
        }
        finally
        {
            Ui(() =>
            {
                _refreshButton.IsEnabled = true;
                _launchButton.IsEnabled = _versionBox.Items.Count > 0;
                _installButton.IsEnabled = _versionBox.Items.Count > 0;
                _progress.IsIndeterminate = false;
            });
        }
    }

    private async Task InstallAsync(bool launch)
    {
        if (_disposed) return;
        SaveSettings();
        string versionText = _versionBox.SelectedItem?.ToString() ?? "";
        string version = versionText.TrimStart('●', ' ');
        if (string.IsNullOrWhiteSpace(version))
        {
            _statusText.Text = "先选择版本。";
            return;
        }
        if (!int.TryParse(_memoryBox.Text.Trim(), out int memory) || memory < 512)
        {
            _statusText.Text = "内存请填写不小于 512 的整数（MB）。";
            return;
        }
        _viewCts?.Cancel();
        _viewCts?.Dispose();
        _viewCts = new CancellationTokenSource();
        _refreshButton.IsEnabled = false;
        _launchButton.IsEnabled = false;
        _installButton.IsEnabled = false;
        _stopButton.IsEnabled = true;
        _progress.IsIndeterminate = false;
        _progress.Value = 0;
        _progressText.Text = "";
        try
        {
            await _service.InstallAndLaunchAsync(_gameDirBox.Text.Trim(), version,
                _usernameBox.Text.Trim(), memory, _viewCts.Token,
                (MinecraftLoaderKind)Math.Clamp(_loaderBox.SelectedIndex, 0, 4), launch);
            Ui(() =>
            {
                _launchButton.IsEnabled = true;
                _installButton.IsEnabled = true;
                _refreshButton.IsEnabled = true;
                _stopButton.IsEnabled = launch;
            });
        }
        catch (OperationCanceledException)
        {
            AppendLog("安装已取消。");
            Ui(() => _statusText.Text = "安装已取消。");
        }
        catch (Exception ex)
        {
            AppendLog("启动失败：" + ex);
            Ui(() =>
            {
                _statusText.Text = "启动失败：" + ex.Message;
                _launchButton.IsEnabled = true;
                _installButton.IsEnabled = true;
                _refreshButton.IsEnabled = true;
                _stopButton.IsEnabled = false;
            });
        }
    }

    private async Task TryRestoreMicrosoftAsync()
    {
        try
        {
            string? name = await _service.TryRestoreMicrosoftAsync(CancellationToken.None);
            if (name != null)
            {
                Ui(() =>
                {
                    _accountText.Text = "当前账号：微软账号 " + name;
                    _logoutButton.IsEnabled = true;
                });
            }
        }
        catch { }
    }

    private async Task LoginMicrosoftAsync()
    {
        if (_disposed) return;
        _loginButton.IsEnabled = false;
        _statusText.Text = "正在打开微软登录窗口…";
        if (_viewCts == null || _viewCts.IsCancellationRequested)
        {
            _viewCts?.Dispose();
            _viewCts = new CancellationTokenSource();
        }
        try
        {
            string name = await _service.LoginMicrosoftAsync(_viewCts.Token);
            Ui(() =>
            {
                _accountText.Text = "当前账号：微软账号 " + name;
                _logoutButton.IsEnabled = true;
                _statusText.Text = "微软账号已登录：" + name;
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppendLog("微软登录失败：" + ex);
            Ui(() => _statusText.Text = "微软登录失败：" + ex.Message);
        }
        finally { Ui(() => _loginButton.IsEnabled = true); }
    }

    private async Task LogoutMicrosoftAsync()
    {
        _logoutButton.IsEnabled = false;
        try { await _service.SignOutMicrosoftAsync(); } catch { }
        Ui(() =>
        {
            _accountText.Text = "当前账号：离线模式";
            _logoutButton.IsEnabled = false;
            _statusText.Text = "已退出微软账号。";
        });
    }

    private void StopOrCancel()
    {
        _viewCts?.Cancel();
        _service.CancelInstall();
        _service.StopGame();
        Ui(() =>
        {
            _stopButton.IsEnabled = false;
            _launchButton.IsEnabled = true;
            _installButton.IsEnabled = true;
            _refreshButton.IsEnabled = true;
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _viewCts?.Cancel(); } catch { }
        _viewCts?.Dispose();
        _service.StatusChanged -= OnStatus;
        _service.ProgressChanged -= OnProgress;
        _service.LogReceived -= OnLog;
        _service.GameExited -= OnGameExited;
        _service.Dispose();
    }

    private sealed class LauncherSettings
    {
        public string? GameDirectory { get; set; }
        public string? Username { get; set; }
        public int MemoryMb { get; set; } = 2048;
        public int LoaderIndex { get; set; }
    }
}
