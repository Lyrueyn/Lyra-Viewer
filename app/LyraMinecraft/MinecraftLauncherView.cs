using Lyra.NativeExtensions;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LyraMinecraft;

/// <summary>临时验证界面：原生 WinUI 控件，后续可整体替换为正式 UI。</summary>
internal sealed class MinecraftLauncherView : UserControl, IDisposable
{
    private readonly MinecraftLauncherService _service = new();
    private readonly string _defaultGameDir;
    private readonly TextBox _gameDirBox;
    private readonly TextBox _usernameBox;
    private readonly TextBox _memoryBox;
    private readonly ComboBox _versionBox;
    private readonly Button _refreshButton;
    private readonly Button _launchButton;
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
        _defaultGameDir = Path.Combine(context.DataDirectory, ".minecraft");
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
            Text = "核心验证界面 · CmlLib.Core 原生插件 · 第一版支持离线账号、原版安装、Java 自动获取与启动",
            FontSize = 13,
            Opacity = 0.65,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Colors.White),
        };

        _gameDirBox = MakeTextBox(_defaultGameDir);
        _usernameBox = MakeTextBox("Player");
        _memoryBox = MakeTextBox("2048");
        _versionBox = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "先点「刷新版本」",
        };

        _refreshButton = MakeButton("刷新版本");
        _launchButton = MakeButton("安装并启动");
        _stopButton = MakeButton("取消 / 停止游戏");
        _stopButton.IsEnabled = false;
        _refreshButton.Click += async (_, _) => await RefreshVersionsAsync();
        _launchButton.Click += async (_, _) => await LaunchAsync();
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
                Label("离线玩家名"),
                _usernameBox,
                Label("最大内存（MB）"),
                _memoryBox,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Children = { _refreshButton, _launchButton, _stopButton },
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
        _refreshButton.IsEnabled = false;
        _launchButton.IsEnabled = false;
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
                _progress.IsIndeterminate = false;
            });
        }
    }

    private async Task LaunchAsync()
    {
        if (_disposed) return;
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
        _stopButton.IsEnabled = true;
        _progress.IsIndeterminate = false;
        _progress.Value = 0;
        _progressText.Text = "";
        try
        {
            await _service.InstallAndLaunchAsync(_gameDirBox.Text.Trim(), version,
                _usernameBox.Text.Trim(), memory, _viewCts.Token);
            Ui(() =>
            {
                _launchButton.IsEnabled = true;
                _refreshButton.IsEnabled = true;
                _stopButton.IsEnabled = true;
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
                _refreshButton.IsEnabled = true;
                _stopButton.IsEnabled = false;
            });
        }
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
}
