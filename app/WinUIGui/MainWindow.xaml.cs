using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinUIGui.NativeExtensions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace WinUIGui;

public sealed partial class MainWindow : Window
{
    private VideoWindow? _video;
    private readonly List<ExtensionHostWindow> _extHosts = new();   // ★ 已打开的扩展宿主窗口
    private readonly Dictionary<string, string> _extLatest = new(StringComparer.OrdinalIgnoreCase);   // 扩展最新版本
    private readonly HashSet<string> _extLatestFailed = new(StringComparer.OrdinalIgnoreCase);       // 本轮检查失败的扩展
    private bool _extChecking, _extCheckDone;

    // ================= ★ EPUB 书库（扩展贡献的 Tab）=================

    // 扩展中心可安装列表来自 Assets/extension_catalog.json；新增扩展不需要改 C#。
    private static List<ExtensionCatalog.AvailableExtensionInfo> AvailableExtensions => ExtensionCatalog.LoadAvailable();
    public IReadOnlyList<VideoWindow> VideoWindows => _video is null ? Array.Empty<VideoWindow>() : new[] { _video };

    // 按需创建/复用视频窗：点视频时才建（启动不弹），窗口关闭后下次点击重建
    // ★ fromPlaylistId：从哪个合集打开的视频（-1 = 从视频库/本地文件打开）
    //   → 视频窗口右侧"合集"区块只在这种情况下显示对应合集；视频库打开则整块不显示。
    //   窗口是复用的，所以每次打开都要重新设置来源。
    private bool _multiWindowLoading;
    private static DateTime _lastMultiSpawnUtc = DateTime.MinValue;

    private void MultiWindowToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_multiWindowLoading) return;
        try { Backend.SaveMultiVideoWindows(MultiWindowToggle.IsOn); } catch { }
    }

    private void ShowVideo(string path, int fromPlaylistId = -1)
    {
        // ★ 多视频窗口：每个视频启动独立进程（独立引擎），可真正同时播放
        try
        {
            if (Backend.LoadMultiVideoWindows())
            {
                // 双击卡片会触发两次 ItemClick：700ms 内只生成一个独立视频窗
                if ((DateTime.UtcNow - _lastMultiSpawnUtc).TotalMilliseconds < 700) return;
                _lastMultiSpawnUtc = DateTime.UtcNow;
                var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath ?? "")
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppContext.BaseDirectory,
                };
                psi.ArgumentList.Add("--video");
                psi.ArgumentList.Add(path);
                System.Diagnostics.Process.Start(psi);
                return;
            }
        }
        catch { }
        if (_video == null)
        {
            _video = new VideoWindow();
            _video.Activate();
            _video.Closed += (_, _) => _video = null;   // 关闭后置 null，下次点击重建
        }
        _video.SetSourcePlaylist(fromPlaylistId);
        _video.OpenMedia(path);   // OpenMedia 内部 Activate+SetForegroundWindow 置顶
    }

    private static readonly string[] Exts = { ".mp4", ".mkv", ".webm", ".mov", ".ts", ".m2ts", ".avi", ".flv" };
    private static LinearGradientBrush MakeArtThumb(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2, byte r3, byte g3, byte b3)
    {
        var br = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        br.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, r1, g1, b1), Offset = 0 });
        br.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, r2, g2, b2), Offset = 0.54 });
        br.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, r3, g3, b3), Offset = 1 });
        return br;
    }

    private static readonly Brush[] ThumbColors = {
        MakeArtThumb(0x1E,0x7A,0xD8, 0x36,0x3E,0xB8, 0x6A,0x28,0xA8), // 极光青蓝 × 皇家星紫
        MakeArtThumb(0xB8,0x38,0x9E, 0x6C,0x2E,0xB0, 0x26,0x34,0x8E), // 樱花鸢尾 × 魅惑紫晶
        MakeArtThumb(0x16,0x96,0xA8, 0x1E,0x58,0xA8, 0x3A,0x2A,0x8E), // 翡翠碧波 × 冰川蔚蓝
        MakeArtThumb(0xC6,0x48,0x82, 0x84,0x36,0xA0, 0x32,0x2C,0x86), // 晚霞玫金 × 暮光紫罗兰
        MakeArtThumb(0x36,0x64,0xDF, 0x7A,0x3E,0xCC, 0xB8,0x40,0xAA), // 天穹电紫 × 虹彩洋红
        MakeArtThumb(0xB4,0x5E,0x7E, 0x62,0x40,0xA4, 0x22,0x4A,0x9E), // 晨曦流金 × 深海星靛
    };

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _poll;
    private readonly HashSet<int> _seenDoneTasks = new();   // 已见过的"完成"任务 id，避免每轮重复刷新首页
    private bool _tasksSeeded;
    private readonly System.Collections.ObjectModel.ObservableCollection<DownloadTaskVm> _dlTasks = new();
    // ★ 拖拽排序：首页卡片 / 合集条目都绑定 ObservableCollection（拖拽后自动改 ItemsSource 顺序）
    private readonly ObservableCollection<VideoItem> _cards = new();
    private readonly ObservableCollection<CollItemVm> _collItems = new();
    private List<VideoItem> _allCards = new();
    private List<PlaylistVm> _allPlaylists = new();
    private List<CollItemVm> _allCollItems = new();
    private string _activeTab = "home";
    private string _searchQuery = "";
    private string _homeSortMode = "default";
    private string _homeFilterMode = "all";
    private string _extFilterMode = "all";
    private string _visualMode = "celestial";
    private VideoItem? _featuredVideo;
    private int _featuredIdx;
    private bool _isMinimized;
    private bool _ambientRunning;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _toastTimer;
    private bool _suppressSearchEvent;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cardOrderTimer;       // 首页排序保存防抖
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _playlistOrderTimer;   // 合集排序保存防抖
    private bool _cardsLoading;        // 首页列表加载中：不把"加载"当成"用户拖拽"去保存
    private bool _collLoading;         // 合集列表加载中：同上

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBarDragRegion);
            var bar = AppWindow.TitleBar;
            var fg = Windows.UI.Color.FromArgb(255, 224, 240, 255);
            var inactiveFg = Windows.UI.Color.FromArgb(255, 130, 154, 176);
            bar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            bar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            bar.ButtonForegroundColor = fg;
            bar.ButtonInactiveForegroundColor = inactiveFg;
            bar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(32, 124, 214, 255);
            bar.ButtonHoverForegroundColor = Microsoft.UI.Colors.White;
            bar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(52, 102, 204, 255);
            bar.ButtonPressedForegroundColor = Microsoft.UI.Colors.White;
        }
        catch { }
        try
        {
            TopBar.Loaded += (_, _) => { TopBar.UpdateLayout(); UpdateTitleBarDragRegion(); };
            TopBar.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateTitleBarDragRegion);
            RootShell.SizeChanged += (_, e) => ArrangeLibrary(e.NewSize.Width);
        }
        catch { }
        CardGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(CardGrid_PointerMoved), true);
        CardGrid.PointerExited += CardGrid_PointerExited;
        CollItems.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(CollItems_PointerMoved), true);
        CollItems.PointerExited += CollItems_PointerExited;
        MotionHelper.AttachButtonSpring(VisualModeBtn);
        MotionHelper.AttachButtonSpring(CheckUpdateBtn);
        MotionHelper.AttachButtonSpring(OpenVideoBtn);
        MotionHelper.AttachButtonSpring(AddVideoBtn);
        MotionHelper.AttachButtonSpring(FeaturedPlayBtn);
        MotionHelper.AttachButtonSpring(FeaturedShuffleBtn);
        MotionHelper.AttachButtonSpring(CookieDrawerToggleBtn);
        MotionHelper.AttachButtonSpring(HomeNav);
        MotionHelper.AttachButtonSpring(UeCinemaBtn);
        MotionHelper.AttachButtonSpring(DlNav);
        MotionHelper.AttachButtonSpring(CollNav);
        MotionHelper.AttachButtonSpring(ExtNav);
        foreach (var filter in new[] { FilterAllBtn, FilterResumeBtn, FilterHdBtn, FilterBiliBtn, FilterLocalBtn })
            MotionHelper.AttachButtonSpring(filter);
        // 用户触发的反馈不依赖主题的背景循环开关；AnimateScale 尊重系统动画设置。
        foreach (var tile in new[] { StatVideosTile, StatHdTile, StatCollTile, StatDlTile })
        {
            tile.PointerEntered += (_, _) => MotionHelper.AnimateScale(tile, 1.021f);
            tile.PointerExited += (_, _) => MotionHelper.AnimateScale(tile, 1f);
            tile.PointerCanceled += (_, _) => MotionHelper.AnimateScale(tile, 1f);
            tile.Unloaded += (_, _) => MotionHelper.AnimateScale(tile, 1f);
        }
        LensHit.PointerEntered += (_, _) => { if (_ambientRunning) MotionHelper.AnimateScale(LensOrnament, 1.055f); };
        LensHit.PointerExited += (_, _) => MotionHelper.AnimateScale(LensOrnament, 1f);
        _visualMode = Backend.LoadVisualMode();
        try
        {
            AppWindow.Changed += (_, args) =>
            {
                if (args.DidPresenterChange || args.DidVisibilityChange || args.DidSizeChange)
                    SyncHostMinimized();
            };
        }
        catch { }
        if (Content is FrameworkElement rootFe)
        {
            rootFe.Loaded += (_, _) =>
            {
                ApplyVisualMode(_visualMode, save: false, showToast: false);
                MotionHelper.EnsureRoundedClip(CollBanner, 22f);
                MotionHelper.EnsureRoundedClip(FeaturedPosterClip, 19f);
                MotionHelper.EnsureRoundedClip(HomeHeroBorder, 26f);
                MotionHelper.AttachInteractive3DTilt(FeaturedPosterHost, FeaturedPosterCard, FeaturedPosterGlare, FeaturedPosterShadow, 7.0f);
                MotionHelper.EnsureCardShadow(NavShadowHost, false);
                MotionHelper.EnsureCardShadow(HomeHeroShadow, false);
                MotionHelper.EnsureCardShadow(DlHeroShadow, false);
                MotionHelper.EnsureCardShadow(CollHeroShadow, false);
                MotionHelper.EnsureCardShadow(ExtHeroShadow, false);
                UpdateHomeFilterButtons();
                MoveNavIndicatorTo(_activeTab, instant: true);
                MoveExtFilterSlider(_extFilterMode, instant: true);
            };
        }
        AppVersionText.Text = "v" + UpdateChecker.CurrentVersionText;
        try
        {
            _multiWindowLoading = true;
            MultiWindowToggle.IsOn = Backend.LoadMultiVideoWindows();
            _multiWindowLoading = false;
        }
        catch { _multiWindowLoading = false; }
        RefreshExtensionTabs();
        UpdateNavHighlight("home");
        _ = AutoCheckUpdatesAsync();
        try
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            AppVersionText.Text = "v" + (ver != null ? ver.ToString(3) : "1.0.0");
        }
        catch { }
        Backend.Start();          // 拉起 Python 后端（B站下载/视频库）
        // 资源管理器双击 .lyrnb 时由安装器把文件路径作为参数传进来。
        try
        {
            bool startEditArg = Environment.GetCommandLineArgs().Skip(1)
                .Any(a => string.Equals(a, "--edit", StringComparison.OrdinalIgnoreCase));
            string? notebookArg = Environment.GetCommandLineArgs().Skip(1)
                .FirstOrDefault(p => p.EndsWith(".lyrnb", StringComparison.OrdinalIgnoreCase) && File.Exists(p));
            if (!string.IsNullOrEmpty(notebookArg))
                DispatcherQueue.TryEnqueue(() => OpenNotebookFile(notebookArg));
            string? readerArg = Environment.GetCommandLineArgs().Skip(1)
                .FirstOrDefault(p => (p.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
                                      p.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) ||
                                      p.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) ||
                                      p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                                      p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) && File.Exists(p));
            if (!string.IsNullOrEmpty(readerArg))
                DispatcherQueue.TryEnqueue(() => OpenReaderFile(readerArg, startEditArg));
        }
        catch { }
        // ★ 先绑定拖拽排序的集合，再加载数据（LoadVideosAsync 会往 _cards 里填）
        CardGrid.ItemsSource = _cards;
        _cards.CollectionChanged += (_, _) => ScheduleCardOrderSave();
        CollItems.ItemsSource = _collItems;
        _collItems.CollectionChanged += (_, _) => { RenumberCollItems(); SchedulePlaylistOrderSave(); };
        LoadVideosAsync();        // 首页卡片从后端视频库加载
        _ = LoadCookieStatusAsync();        // ★ 显示 B站 Cookie 状态（下载页）
        _ = RefreshYtCookieStatusAsync();   // ★ 显示 YouTube Cookie 状态（下载页）
        DlTasksList.ItemsSource = _dlTasks;   // 绑定一次，后续就地更新（避免每轮重设 ItemsSource 闪烁）
        _poll = DispatcherQueue.CreateTimer();
        _poll.Interval = TimeSpan.FromMilliseconds(1500);
        _poll.Tick += (_, _) => RefreshTasksAsync();
        _poll.Start();
        Closed += (_, _) =>
        {
            StopBackground(closing:true);
            try { _poll?.Stop(); } catch { }
            try { _cardOrderTimer?.Stop(); } catch { }
            try { _playlistOrderTimer?.Stop(); } catch { }
            try { _toastTimer?.Stop(); } catch { }
            StopAllAmbientAnimations();
            try { _video?.Close(); } catch { }
            foreach (var h in _extHosts.ToList()) { try { h.Close(); } catch { } }
            Backend.Stop();
        };
        // 调试/自动化验证：DSH_AUTO_OPEN=<视频路径> → 启动即打开该视频（用于截图核对，正常使用不设即可）
        try
        {
            string? auto = Environment.GetEnvironmentVariable("DSH_AUTO_OPEN");
            if (!string.IsNullOrEmpty(auto) && File.Exists(auto)) ShowVideo(auto);
        }
        catch { }
    }

    public void AttachVideoWindow(VideoWindow vw) => _video = vw;

    // ---- 首页卡片：优先后端 `/api/videos`（B站下载过的视频库），后端不在则扫本地目录 ----
    private async void LoadVideosAsync()
    {
        // 等后端起来（最多 ~6s）
        for (int i = 0; i < 24; i++)
        {
            if (await Backend.HealthAsync()) break;
            await Task.Delay(250);
        }

        var items = new List<VideoItem>();
        bool fromBackend = false;
        try
        {
            // 直接请求 /api/videos（不完全依赖 HealthAsync 布尔值）
            var root = await Backend.VideosAsync();
            try { if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("videos", out var _vs) && _vs.ValueKind == JsonValueKind.Array) VideoWindow.DmLog($"首页刷新: {_vs.GetArrayLength()} 个视频"); } catch { }
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("videos", out var arr))
            {
                int i = 0;
                var resumeMap = Backend.LoadAllResumeProgress();
                foreach (var v in arr.EnumerateArray())
                {
                    string title = GetStr(v, "title");
                    string path = GetStr(v, "local_path");
                    if (string.IsNullOrEmpty(path)) continue;   // 只显示已下载的
                    string bvid = GetStr(v, "bvid");
                    string quality = GetStr(v, "quality");
                    string src = GetStr(v, "source");
                    if (string.IsNullOrEmpty(src)) src = string.IsNullOrEmpty(bvid) ? "local" : "bilibili";
                    if (bvid.StartsWith("yt_", StringComparison.OrdinalIgnoreCase)) src = "youtube";
                    int verCnt = 1;
                    if (v.TryGetProperty("versions", out var vers) && vers.ValueKind == JsonValueKind.Array)
                        verCnt = Math.Max(1, vers.GetArrayLength());
                    string subPath = GetStr(v, "subtitle_path");
                    // ★ 封面：后端在下载时抓好的本地图片（含旧路径本地兜底 + 544px 限宽解码缓存）
                    ImageSource? cover = LoadCoverBitmap(GetStr(v, "cover_path"), bvid);
                    var vi = new VideoItem
                    {
                        Title = title,
                        Author = string.IsNullOrEmpty(GetStr(v, "up_name")) ? "B站视频" : GetStr(v, "up_name"),
                        Plays = "点击播放",
                        Duration = FormatDur(GetInt(v, "duration")),   // 封面右下角时长
                        DurationMs = GetInt(v, "duration"),
                        FilePath = path,
                        Id = GetInt(v, "id"),
                        Bvid = bvid,
                        Page = GetInt(v, "page"),
                        OrderKey = GetStr(v, "order_key"),   // ★ 拖拽排序用的键
                        Quality = quality,
                        Source = src,
                        Desc = GetStr(v, "desc"),
                        VersionCount = verCnt,
                        HasSubtitle = !string.IsNullOrEmpty(subPath) && File.Exists(subPath),
                        Cover = cover,
                        ThumbText = title,
                        ThumbBrush = ThumbColors[i++ % ThumbColors.Length],
                    };
                    ApplyResumeFromMap(vi, resumeMap);
                    items.Add(vi);
                }
                fromBackend = true;
            }
        }
        catch { }

        if (!fromBackend)
        {
            // 后端不在：回退扫下载目录
            // ★ 不能写死开发机路径：优先 exe 同级的 data\downloads（安装版/便携版），
            //   开发版再逐级往上找项目根，找不到就不回退（绝不硬编码 D:\DSH）
            string? dir = null;
            try
            {
                var cands = new List<string>();
                cands.Add(Path.Combine(AppContext.BaseDirectory, "data", "downloads"));
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                for (int k = 0; k < 7 && d != null; k++)
                {
                    cands.Add(Path.Combine(d.FullName, "data", "downloads"));
                    d = d.Parent;
                }
                foreach (var cd in cands)
                {
                    if (Directory.Exists(cd) && Directory.EnumerateFiles(cd).Any()) { dir = cd; break; }
                }
            }
            catch { }
            VideoWindow.DmLog("首页回退: 后端未就绪，扫下载目录 = " + (dir ?? "(找不到，不扫)"));
            if (dir != null && Directory.Exists(dir))
            {
                int i = 0;
                foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly))
                {
                    if (Array.IndexOf(Exts, Path.GetExtension(f).ToLowerInvariant()) < 0) continue;
                    items.Add(new VideoItem
                    {
                        Title = Path.GetFileNameWithoutExtension(f),
                        Author = "本地视频",
                        Plays = "本地文件",
                        Duration = DurationOf(f),
                        FilePath = f,
                        ThumbText = Path.GetFileNameWithoutExtension(f),
                        ThumbBrush = ThumbColors[i++ % ThumbColors.Length],
                    });
                }
            }
        }
        // ★ 拖拽排序：填进 ObservableCollection（CardGrid 已在构造里绑定它），不直接重设 ItemsSource
        _allCards = items;
        UpdateHomeTelemetryAndFeatured();
        LoadPlaylistsAsync();
        ApplyHomeFilterAndSort();
        // ★ 自动化自测：模拟"把第一张卡片拖到最后"（走和拖拽完全相同的 CollectionChanged → 保存链路）
        try
        {
            if (Environment.GetEnvironmentVariable("DSH_REORDER_SELFTEST") == "1" && _cards.Count > 2)
            {
                var first = _cards[0];
                _cards.RemoveAt(0);
                _cards.Add(first);
                VideoWindow.DmLog("[自测] 首页已把第一张卡片移到最后（模拟拖拽）");
            }
        }
        catch { }
    }

    // 按窗口的逻辑宽度收起装饰，窄窗优先保留搜索、播放和全部筛选入口。
    private void ArrangeLibrary(double width)
    {
        bool wrapBar = width < 1040;
        Grid.SetRow(TopBarActions, wrapBar ? 1 : 0);
        Grid.SetColumn(TopBarActions, wrapBar ? 0 : 2);
        Grid.SetColumnSpan(TopBarActions, wrapBar ? 4 : 1);
        TopBarActions.Margin = wrapBar ? new Thickness(20, 0, 8, 10) : new Thickness(6, 0, 8, 0);
        TopBarActions.Spacing = width < 650 ? 3 : 9;
        AppVersionText.Visibility = width < 680 ? Visibility.Collapsed : Visibility.Visible;
        bool lens = width >= 1170;
        LensHit.Visibility = lens ? Visibility.Visible : Visibility.Collapsed;
        LensArt.Visibility = LensShade.Visibility = LensOrnament.Visibility = lens && !_liveBackdrop ? Visibility.Visible : Visibility.Collapsed;
        SyncOrnaments();
        LensColumn.Width = new GridLength(lens ? 365 : 0);
        bool poster = width >= 820 && _featuredVideo?.Cover != null;
        FeaturedPosterHost.Visibility = poster ? Visibility.Visible : Visibility.Collapsed;
        FeaturedPosterHost.Width = width >= 1360 ? 328 : 244;
        FeaturedPosterHost.Height = width >= 1360 ? 186 : 140;
        HeroBody.ColumnSpacing = width < 820 ? 0 : 22;
        HeroBody.Padding = new Thickness(width < 900 ? 16 : 32, 12, 32, 12);
        FeaturedTitleText.FontSize = width >= 1440 ? 28 : 23;
        bool twoRows = width < 1120;
        StatsThird.Width = StatsFourth.Width = new GridLength(twoRows ? 0 : 1, GridUnitType.Star);
        StatsSecondRow.Height = twoRows ? GridLength.Auto : new GridLength(0);
        StatsDeck.ColumnSpacing = twoRows ? 0 : 12;
        StatVideosTile.Margin = StatCollTile.Margin = new Thickness(0, 0, twoRows ? 10 : 0, 0);
        StatsDeck.RowSpacing = twoRows ? 10 : 0;
        Grid.SetRow(StatCollTile, twoRows ? 1 : 0);
        Grid.SetRow(StatDlTile, twoRows ? 1 : 0);
        Grid.SetColumn(StatCollTile, twoRows ? 0 : 2);
        Grid.SetColumn(StatDlTile, twoRows ? 1 : 3);
        bool stack = width < 910;
        Grid.SetColumnSpan(FilterScroll, stack ? 2 : 1);
        Grid.SetRow(SortGroup, stack ? 1 : 0);
        Grid.SetColumn(SortGroup, stack ? 0 : 1);
        FilterDock.RowSpacing = stack ? 8 : 0;
    }

    // ★ 无界标题栏：整条顶栏可拖动，但搜索框/右侧操作区必须作为 Passthrough 区域交还给 XAML，
    //   否则 SetTitleBar 会把开关和按钮的鼠标事件吞掉（v2.9.0 的真实回归）。
    private void UpdateTitleBarDragRegion()
    {
        try
        {
            if (TopBar.ActualWidth <= 0 || AppWindow is null) return;
            var source = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (source == null) return;
            var rects = new List<Windows.Graphics.RectInt32>();
            AddTitleBarPassthrough(TopSearchBar, rects);
            AddTitleBarPassthrough(TopBarActions, rects);
            if (rects.Count == 0) return;
            source.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, rects.ToArray());
            Grid.SetColumn(AppTitleBarDragRegion, 0);
            Grid.SetColumnSpan(AppTitleBarDragRegion, 4);
        }
        catch
        {
            // 旧系统不支持 Passthrough 时退回品牌区拖动，保证顶栏按钮仍可点击
            Grid.SetColumn(AppTitleBarDragRegion, 0);
            Grid.SetColumnSpan(AppTitleBarDragRegion, 1);
        }
    }

    private void AddTitleBarPassthrough(FrameworkElement element, List<Windows.Graphics.RectInt32> rects)
    {
        if (element == null || element.Visibility != Visibility.Visible) return;
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return;
        try
        {
            double scale = element.XamlRoot?.RasterizationScale ?? 1.0;
            var transform = element.TransformToVisual(TopBar);
            var bounds = transform.TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            rects.Add(new Windows.Graphics.RectInt32(
                (int)Math.Round(bounds.X * scale),
                (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale),
                (int)Math.Round(bounds.Height * scale)));
        }
        catch { }
    }

    // ================= ★ 首页 / 合集 拖拽排序 =================
    private void ScheduleCardOrderSave()
    {
        if (_cardsLoading) return;   // 加载列表不算拖拽，别把半成品顺序存进去
        if (string.IsNullOrWhiteSpace(_searchQuery) && _homeSortMode == "default")
            _allCards = _cards.ToList();
        try
        {
            if (_cardOrderTimer == null)
            {
                _cardOrderTimer = DispatcherQueue.CreateTimer();
                _cardOrderTimer.Interval = TimeSpan.FromMilliseconds(700);
                _cardOrderTimer.IsRepeating = false;
                _cardOrderTimer.Tick += async (_, _) => await PersistCardOrderAsync();
            }
            _cardOrderTimer.Stop();
            _cardOrderTimer.Start();
        }
        catch { }
    }

    private async Task PersistCardOrderAsync()
    {
        try
        {
            var keys = _cards.Where(c => !string.IsNullOrEmpty(c.OrderKey)).Select(c => c.OrderKey).ToList();
            if (keys.Count == 0) return;
            await Backend.PostJsonAsync("/api/videos/order", new { keys });
            VideoWindow.DmLog("[首页排序] 已保存新顺序（" + keys.Count + " 个视频）");
        }
        catch (Exception ex) { VideoWindow.DmLog("[首页排序] 保存失败: " + ex.Message); }
    }

    private void RenumberCollItems()
    {
        try
        {
            for (int i = 0; i < _collItems.Count; i++) _collItems[i].Pos = "P" + (i + 1);
        }
        catch { }
    }

    private void SchedulePlaylistOrderSave()
    {
        if (_collLoading) return;   // 加载列表不算拖拽
        try
        {
            if (_playlistOrderTimer == null)
            {
                _playlistOrderTimer = DispatcherQueue.CreateTimer();
                _playlistOrderTimer.Interval = TimeSpan.FromMilliseconds(700);
                _playlistOrderTimer.IsRepeating = false;
                _playlistOrderTimer.Tick += async (_, _) => await PersistPlaylistOrderAsync();
            }
            _playlistOrderTimer.Stop();
            _playlistOrderTimer.Start();
        }
        catch { }
    }

    private async Task PersistPlaylistOrderAsync()
    {
        try
        {
            if (_currentPlaylistId <= 0) return;
            var ids = _collItems.Select(c => c.VideoId).Where(id => id > 0).ToList();
            if (ids.Count == 0) return;
            await Backend.PostJsonAsync($"/api/playlists/{_currentPlaylistId}/order", new { video_ids = ids });
            VideoWindow.DmLog($"[合集排序] 合集 {_currentPlaylistId} 已保存新顺序（P1~P{ids.Count}）");
        }
        catch (Exception ex) { VideoWindow.DmLog("[合集排序] 保存失败: " + ex.Message); }
    }

    private static string DurationOf(string f)
    {
        long len = new FileInfo(f).Length;
        return (len > 1024 * 1024 * 1024) ? $"{len / (1024.0 * 1024.0 * 1024.0):F1}G" : $"{len / (1024.0 * 1024.0):F0}M";
    }

    private void Card_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is VideoItem v && !string.IsNullOrEmpty(v.FilePath))
            ShowVideo(v.FilePath);
    }

    // ================= ★ 顶栏搜索 + 首页排序 + 扩展筛选 =================
    private void ApplyHomeFilterAndSort()
    {
        if (CardGrid == null || HomeCountText == null) return;
        bool filtered = !string.IsNullOrWhiteSpace(_searchQuery);
        bool catFiltered = _homeFilterMode != "all";
        bool customSort = _homeSortMode != "default";
        IEnumerable<VideoItem> seq = _allCards;
        seq = _homeFilterMode switch
        {
            "resume" => seq.Where(v => v.HasResume),
            "hd" => seq.Where(v => v.IsHighQuality),
            "bilibili" => seq.Where(v => v.Source == "bilibili"),
            "local" => seq.Where(v => v.Source == "local"),
            _ => seq,
        };
        if (filtered)
        {
            seq = seq.Where(v =>
                (v.Title?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (v.Author?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        seq = _homeSortMode switch
        {
            "title" => seq.OrderBy(v => v.Title, StringComparer.CurrentCultureIgnoreCase),
            "duration" => seq.OrderByDescending(v => v.DurationMs),
            "author" => seq.OrderBy(v => v.Author, StringComparer.CurrentCultureIgnoreCase).ThenBy(v => v.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => seq,
        };
        var list = seq.ToList();
        _cardsLoading = true;
        CardGrid.CanReorderItems = !filtered && !catFiltered && !customSort;
        _cards.Clear();
        foreach (var it in list) _cards.Add(it);
        _cardsLoading = false;
        try
        {
            bool onHome = _activeTab == "home";
            if (_allCards.Count == 0)
            {
                HomeCountText.Text = "共 0 部";
                HomeEmptyState.Visibility = onHome ? Visibility.Visible : Visibility.Collapsed;
                HomeNoMatchState.Visibility = Visibility.Collapsed;
            }
            else if (list.Count == 0)
            {
                HomeCountText.Text = $"显示 0 / {_allCards.Count} 部";
                HomeEmptyState.Visibility = Visibility.Collapsed;
                HomeNoMatchHint.Text = catFiltered
                    ? "请切换到「全部视频」，或换个关键词。"
                    : $"未找到包含「{_searchQuery}」的视频，请尝试更换关键词。";
                HomeNoMatchState.Visibility = onHome ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                HomeCountText.Text = (filtered || catFiltered) ? $"显示 {list.Count} / {_allCards.Count} 部" : $"共 {_allCards.Count} 部影像";
                HomeEmptyState.Visibility = Visibility.Collapsed;
                HomeNoMatchState.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void HomeFilterBtn_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string mode) return;
        _homeFilterMode = mode;
        UpdateHomeFilterButtons();
        ApplyHomeFilterAndSort();
    }

    private void UpdateHomeFilterButtons()
    {
        try
        {
            var btns = new[] { FilterAllBtn, FilterResumeBtn, FilterHdBtn, FilterBiliBtn, FilterLocalBtn };
            var activeBg = ((FrameworkElement)Content).Resources["LyraAccentGradient"] as Brush;
            var activeFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x0A, 0x10, 0x26));
            var idleBg = (Brush)RootShell.Resources["FilterRest"];
            var idleFg = (Brush)RootShell.Resources["TextSub"];
            var activeBorder = (Brush)RootShell.Resources["GlassBorderBrush"];
            var idleBorder = (Brush)RootShell.Resources["RecessedWellBorder"];
            foreach (var b in btns)
            {
                if (b == null) continue;
                bool on = string.Equals(b.Tag as string, _homeFilterMode, StringComparison.OrdinalIgnoreCase);
                b.Background = on ? activeBg : idleBg;
                b.Foreground = on ? activeFg : idleFg;
                b.BorderBrush = on ? activeBorder : idleBorder;
                b.FontWeight = on ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
            }
        }
        catch { }
    }

    private void UpdateHomeTelemetryAndFeatured(bool forceRandomPick = false)
    {
        try
        {
            int total = _allCards.Count;
            long totalMs = _allCards.Sum(x => (long)Math.Max(0, x.DurationMs));
            int hdCount = _allCards.Count(x => x.IsHighQuality);
            int resumeCount = _allCards.Count(x => x.HasResume);
            int runningDl = _dlTasks.Count(t => t.RawStatus == "running" || t.RawStatus == "pending");
            int doneDl = _dlTasks.Count(t => t.RawStatus == "done");

            StatVideosValue.Text = $"{total} 部";
            long totalMin = totalMs / 60000;
            StatTotalDurSub.Text = totalMin >= 60 ? $"总时长 {totalMin / 60}小时{totalMin % 60}分" : $"总时长 {(total == 0 ? 0 : Math.Max(1, totalMin))} 分钟";
            StatHdValue.Text = $"{hdCount} 部";
            StatCollValue.Text = $"{_allPlaylists.Count} 个";
            StatDlValue.Text = runningDl > 0 ? $"{runningDl} 个下载中" : (doneDl > 0 ? $"已完成 {doneDl} 项" : "空闲");
            StatDlSub.Text = runningDl > 0 ? "点击查看实时进度" : "支持 4K / Hi-Res";
            if (FilterResumeBtn != null) FilterResumeBtn.Content = resumeCount > 0 ? $"继续观看 ({resumeCount})" : "继续观看";

            FeaturedSourcePill.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
            FeaturedShuffleBtn.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(LensHit, total == 0 ? "添加视频" : "播放精选视频");
            if (total == 0)
            {
                _featuredVideo = null;
                FeaturedEyebrowText.Text = "璃鸢镜";
                FeaturedTitleText.Text = "从第一部视频开始";
                ArrangeLibrary(RootShell.ActualWidth);
                FeaturedSubText.Text = "把视频拖到这里，或从下载中心添加到视频库。";
                FeaturedPosterImg.Source = null;
                FeaturedBackdropImg.Source = null;
                FeaturedPosterBadge.Visibility = Visibility.Collapsed;
                FeaturedPosterDurText.Text = "—";
                FeaturedPlayBtnText.Text = "添加视频";
                return;
            }

            VideoItem pick;
            if (forceRandomPick)
            {
                var pool = _allCards.Where(x => x.Cover != null).ToList();
                if (pool.Count == 0) pool = _allCards;
                _featuredIdx = (_featuredIdx + 1) % pool.Count;
                pick = pool[_featuredIdx];
            }
            else if (_featuredVideo != null && _allCards.Any(x => x.FilePath == _featuredVideo.FilePath))
            {
                pick = _allCards.First(x => x.FilePath == _featuredVideo.FilePath);
            }
            else
            {
                pick = _allCards.FirstOrDefault(x => x.HasResume && x.Cover != null)
                    ?? _allCards.FirstOrDefault(x => x.IsHighQuality && x.Cover != null)
                    ?? _allCards.FirstOrDefault(x => x.Cover != null)
                    ?? _allCards[0];
            }
            _featuredVideo = pick;
            ArrangeLibrary(RootShell.ActualWidth);

            FeaturedEyebrowText.Text = pick.HasResume ? "继续观看" : "精选放映";
            FeaturedSourceText.Text = $"{pick.SourceLabel} · {pick.Author}";
            FeaturedTitleText.Text = pick.Title;
            string subLine = !string.IsNullOrWhiteSpace(pick.Desc)
                ? pick.Desc.Replace("\r", " ").Replace("\n", " ").Trim()
                : $"UP 主：{pick.Author}  ·  规格：{(string.IsNullOrEmpty(pick.QualityBadge) ? "高清典藏" : pick.QualityBadge)}";
            FeaturedSubText.Text = subLine;
            FeaturedPosterImg.Source = pick.Cover;
            FeaturedBackdropImg.Source = pick.Cover;
            FeaturedPosterDurText.Text = string.IsNullOrEmpty(pick.Duration) ? "HD" : pick.Duration;
            if (!string.IsNullOrEmpty(pick.QualityBadge))
            {
                FeaturedPosterBadgeText.Text = pick.QualityBadge;
                FeaturedPosterBadge.Visibility = Visibility.Visible;
            }
            else FeaturedPosterBadge.Visibility = Visibility.Collapsed;
            FeaturedPlayBtnText.Text = pick.HasResume ? $"继续观看 {FormatDur((int)pick.ResumePosMs)}" : "立即播放";
        }
        catch { }
    }

    private void FeaturedPlayBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_featuredVideo != null && !string.IsNullOrEmpty(_featuredVideo.FilePath))
            ShowVideo(_featuredVideo.FilePath);
        else
            AddVideoBtn_Click(sender, e);
    }

    private void FeaturedShuffleBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_allCards.Count <= 1) { ShowStatus("馆藏影片仅 1 部，导入更多影片即可随机推荐"); return; }
        UpdateHomeTelemetryAndFeatured(forceRandomPick: true);
        MotionHelper.AnimateBannerReveal(FeaturedBackdropImg, 0.22f);
        if (_ambientRunning)
        {
            MotionHelper.AnimatePageEnter(FeaturedPosterHost);
            MotionHelper.AnimatePageEnter(FeaturedTitleText);
            MotionHelper.AnimatePageEnter(FeaturedSubText);
        }
    }

    private void StatVideosTile_Click(object sender, RoutedEventArgs e)
    {
        // 总数对应全部视频，不改变排序，也不重载片库或启动播放。
        bool filtered = _homeFilterMode != "all" || TopSearchBox.Text.Length != 0;
        if (filtered)
        {
            _homeFilterMode = "all";
            UpdateHomeFilterButtons();
            ClearSearch();
        }
        if (_cards.Count > 0)
            CardGrid.ScrollIntoView(_cards[0], ScrollIntoViewAlignment.Leading);
        else
            ShowStatus("视频库还是空的，可以先添加视频");
    }

    private void StatHdTile_Click(object sender, RoutedEventArgs e)
    {
        _homeFilterMode = _homeFilterMode == "hd" ? "all" : "hd";
        UpdateHomeFilterButtons();
        ApplyHomeFilterAndSort();
    }

    private void StatCollTile_Click(object sender, RoutedEventArgs e) => Nav_Click(CollNav, e);
    private void StatDlTile_Click(object sender, RoutedEventArgs e) => Nav_Click(DlNav, e);

    private void HomeSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HomeSortCombo?.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _homeSortMode = mode;
            ApplyHomeFilterAndSort();
        }
    }

    private void TopSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSearchEvent) return;
        _searchQuery = (TopSearchBox.Text ?? "").Trim();
        TopSearchClearBtn.Visibility = string.IsNullOrEmpty(TopSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        DispatchSearchToActiveTab();
    }

    private void TopSearchClearBtn_Click(object sender, RoutedEventArgs e) => ClearSearch();

    private void ClearSearch()
    {
        _suppressSearchEvent = true;
        try { TopSearchBox.Text = ""; }
        finally { _suppressSearchEvent = false; }
        _searchQuery = "";
        TopSearchClearBtn.Visibility = Visibility.Collapsed;
        DispatchSearchToActiveTab();
    }

    private void DispatchSearchToActiveTab()
    {
        if (_activeTab == "home") ApplyHomeFilterAndSort();
        else if (_activeTab == "collections") ApplyCollectionsFilter();
        else if (_activeTab == "extensions") RefreshExtensionsPage(rebuildTabs: false);
        else if (_extensionViews.TryGetValue(_activeTab, out var v) && v is ExtensionTabView tv) tv.SetSearchQuery(_searchQuery);
    }

    private void UpdateSearchBarForTab(string tag)
    {
        bool showSearch = tag != "download";
        TopSearchBar.Visibility = showSearch ? Visibility.Visible : Visibility.Collapsed;
        _suppressSearchEvent = true;
        TopSearchBox.Text = "";
        _searchQuery = "";
        TopSearchClearBtn.Visibility = Visibility.Collapsed;
        _suppressSearchEvent = false;
        if (tag == "home") TopSearchBox.PlaceholderText = "搜索视频标题或 UP 主…";
        else if (tag == "collections") TopSearchBox.PlaceholderText = "搜索合集名称或合集内视频…";
        else if (tag == "extensions") TopSearchBox.PlaceholderText = "搜索扩展名称或简介…";
        else if (_extensionViews.TryGetValue(tag, out var v) && v is ExtensionTabView tv) TopSearchBox.PlaceholderText = tv.SearchPlaceholder;
        else TopSearchBox.PlaceholderText = "搜索…";
    }

    private void TopSearchBox_GotFocus(object sender, RoutedEventArgs e)
    {
        var res = ((FrameworkElement)Content).Resources;
        TopSearchBar.BorderBrush = (Brush)res["LyraAccentGradient"];
        TopSearchBar.Background = (Brush)res["FocusedWell"];
        TopSearchIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x66, 0xCC, 0xFF));
        MotionHelper.AnimateScale(TopSearchBar, 1.022f, 0.68f, 44);
    }

    private void TopSearchBox_LostFocus(object sender, RoutedEventArgs e)
    {
        var res = ((FrameworkElement)Content).Resources;
        TopSearchBar.BorderBrush = (Brush)res["RecessedWellBorder"];
        TopSearchBar.Background = (Brush)res["RecessedWellBrush"];
        TopSearchIcon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8E, 0xEE, 0xFF));
        MotionHelper.AnimateScale(TopSearchBar, 1f, 0.68f, 46);
    }

    private void CookieDrawerToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = CookieDrawerBody.Visibility != Visibility.Visible;
        CookieDrawerBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        CookieDrawerToggleText.Text = open ? "收起配置" : "展开配置";
        MotionHelper.AnimateRotate(CookieDrawerChevron, open ? 180f : 0f);
        if (open) MotionHelper.AnimatePageEnter(CookieDrawerBody);
    }

    private void ExtFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string mode)
        {
            _extFilterMode = mode;
            UpdateExtFilterChipStyles();
            MoveExtFilterSlider(mode, instant: false);
            RefreshExtensionsPage(rebuildTabs: false);
        }
    }

    private void UpdateExtFilterChipStyles()
    {
        var activeFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xF2, 0xFA, 0xFF));
        var idleFg = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x8C, 0xA3, 0xB8));
        foreach (var (btn, mode) in new[] { (ExtFilterAllBtn, "all"), (ExtFilterInstalledBtn, "installed"), (ExtFilterAvailableBtn, "available") })
        {
            bool on = mode == _extFilterMode;
            btn.Foreground = on ? activeFg : idleFg;
            btn.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        }
    }

    private void MoveExtFilterSlider(string mode, bool instant)
    {
        try
        {
            Button target = mode switch
            {
                "installed" => ExtFilterInstalledBtn,
                "available" => ExtFilterAvailableBtn,
                _ => ExtFilterAllBtn,
            };
            if (target.ActualWidth <= 0 || ExtFilterTrack == null) return;
            var pt = target.TransformToVisual(ExtFilterTrack).TransformPoint(new Windows.Foundation.Point(0, 0));
            MotionHelper.AnimateSegmentX(ExtFilterSlider, (float)pt.X, target.ActualWidth, instant);
        }
        catch { }
    }

    private void MoveNavIndicatorTo(string tag, bool instant)
    {
        try
        {
            Button? target = tag switch
            {
                "home" => HomeNav,
                "download" => DlNav,
                "collections" => CollNav,
                "extensions" => ExtNav,
                _ => _extensionNavButtons.TryGetValue(tag, out var eb) ? eb : null,
            };
            if (target == null || target.ActualHeight <= 0 || NavContainer == null) return;
            var pt = target.TransformToVisual(NavContainer).TransformPoint(new Windows.Foundation.Point(0, 0));
            float y = (float)(pt.Y + (target.ActualHeight - NavActiveIndicator.Height) * 0.5 - 14.0);
            MotionHelper.AnimateIndicatorY(NavActiveIndicator, y, instant);
        }
        catch { }
    }

    private void ApplyCollectionsFilter()
    {
        bool filtered = !string.IsNullOrWhiteSpace(_searchQuery);
        var pls = filtered
            ? _allPlaylists.Where(p => p.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)).ToList()
            : _allPlaylists.ToList();
        PlaylistList.ItemsSource = pls;
        CollCountText.Text = filtered ? $"匹配 {pls.Count} / {_allPlaylists.Count} 个合集" : $"共 {_allPlaylists.Count} 个合集";

        var items = filtered
            ? _allCollItems.Where(c =>
                (c.Title?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (c.UpName?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false)).ToList()
            : _allCollItems.ToList();
        _collLoading = true;
        CollItems.CanReorderItems = !filtered;
        _collItems.Clear();
        foreach (var vm in items) _collItems.Add(vm);
        _collLoading = false;
    }

    private static string NormalizeGlyph(string? glyph, string fallback)
    {
        if (string.IsNullOrWhiteSpace(glyph)) return fallback;
        string g = glyph.Trim();
        if (g.Length == 1) return g;
        string hex = g;
        if (hex.StartsWith("\\u", StringComparison.OrdinalIgnoreCase) || hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            hex = hex.Substring(2);
        else if (hex.StartsWith("&#x", StringComparison.OrdinalIgnoreCase) && hex.EndsWith(";"))
            hex = hex.Substring(3, hex.Length - 4);
        if (hex.Length is >= 4 and <= 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int code))
        {
            try { return char.ConvertFromUtf32(code); } catch { }
        }
        return fallback;
    }

    // ---- 侧栏切换：首页 / 下载 / 合集 ----
    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button nativeButton && nativeButton.Tag is string nativeTag &&
            nativeTag.StartsWith("native:", StringComparison.OrdinalIgnoreCase))
        {
            string nativeId = nativeTag["native:".Length..];
            var descriptor = NativeExtensionManager.Find(nativeId);
            if (descriptor == null)
            {
                _ = ShowNativeExtensionErrorAsync("找不到原生扩展：" + nativeId);
                return;
            }
            if (!NativeExtensionManager.Open(descriptor, out string nativeError))
                _ = ShowNativeExtensionErrorAsync("打开原生扩展失败：" + nativeError);
            return;
        }
        if (sender is Button b && b.Tag is string tag)
        {
            _activeTab = tag;
            SyncOrnaments();
            UpdateSearchBarForTab(tag);
            bool isExtensionTab = TryShowExtensionTab(tag);
            CardGrid.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
            DownloadPanel.Visibility = tag == "download" ? Visibility.Visible : Visibility.Collapsed;
            CollectionsPanel.Visibility = tag == "collections" ? Visibility.Visible : Visibility.Collapsed;
            ExtensionsPanel.Visibility = tag == "extensions" ? Visibility.Visible : Visibility.Collapsed;
            ExtensionTabsHost.Visibility = isExtensionTab ? Visibility.Visible : Visibility.Collapsed;
            bool home = tag == "home";
            HomeCountPill.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
            HomeEmptyState.Visibility = home && _allCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            HomeNoMatchState.Visibility = Visibility.Collapsed;
            UpdateNavHighlight(tag);   // ★ 以前只切面板、没切颜色 → "首页"永远是粉色
            MoveNavIndicatorTo(tag, instant: false);
            UIElement? activeView = tag switch
            {
                "home" => CardGrid,
                "download" => DownloadPanel,
                "collections" => CollectionsPanel,
                "extensions" => ExtensionsPanel,
                _ => isExtensionTab ? ExtensionTabsHost : null,
            };
            MotionHelper.AnimatePageEnter(activeView);
            if (home) ApplyHomeFilterAndSort();
            if (tag == "download") { _ = LoadCookieStatusAsync(); _ = RefreshYtCookieStatusAsync(); }
            if (tag == "collections") LoadPlaylistsAsync();
            if (tag == "extensions")
            {
                RefreshExtensionsPage();
                DispatcherQueue.TryEnqueue(() => MoveExtFilterSlider(_extFilterMode, instant: true));
            }
        }
    }

    /// <summary>
    /// 左侧导航高亮：当前页使用主题高亮色，其它用次要色（TextSub）。
    /// </summary>
    private void UpdateNavHighlight(string activeTag)
    {
        var res = ((FrameworkElement)Content).Resources;   // 根 Grid 的资源字典
        Brush accent = res.TryGetValue("Pink", out var p) && p is Brush pb ? pb : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x66, 0xCC, 0xFF));
        Brush sub = res.TryGetValue("TextSub", out var s) && s is Brush sb ? sb : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x9B, 0xA0, 0xA5));
        var activeBg = (Brush)res["NavSelected"];
        var activeLine = (Brush)res["GlassBorderBrush"];
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var fixedNavs = new[] { (HomeNav, "home"), (DlNav, "download"), (CollNav, "collections"), (ExtNav, "extensions") };
        foreach (var (btn, tag) in fixedNavs)
        {
            bool on = tag == activeTag;
            Brush brush = on ? accent : sub;
            btn.Background = on ? activeBg : transparent;
            btn.BorderBrush = on ? activeLine : transparent;
            if (btn.Content is not StackPanel sp) continue;
            foreach (var child in sp.Children)
            {
                if (child is FontIcon fi) fi.Foreground = brush;
                else if (child is TextBlock tb) tb.Foreground = brush;
            }
        }
        foreach (var pair in _extensionNavButtons)
        {
            bool on = pair.Key == activeTag;
            Brush brush = on ? accent : sub;
            pair.Value.Background = on ? activeBg : transparent;
            pair.Value.BorderBrush = on ? activeLine : transparent;
            if (pair.Value.Content is not StackPanel sp) continue;
            foreach (var child in sp.Children)
            {
                if (child is FontIcon fi) fi.Foreground = brush;
                else if (child is TextBlock tb) tb.Foreground = brush;
            }
        }
    }

    // ---- 合集管理 ----
    private async void LoadPlaylistsAsync()
    {
        try
        {
            // ★ 不再"先问 HealthAsync() 再加载"。
            //   症状：后端明明在跑（/api/playlists 返回 200、首页卡片正常），合集页却一直显示"后端未连接"——
            //   因为这里把"健康检查失败"当成了"后端没连接"（HealthAsync 在应用内返回 false，原因另查）。
            //   改成与首页一致：直接请求真正需要的接口，失败才报错，并且把**真实错误**显示出来。
            var root = await Backend.GetAsync<JsonElement>("/api/playlists");
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("playlists", out var arr))
            { CollTitle.Text = "合集接口返回异常"; return; }
            var vms = new List<PlaylistVm>();
            foreach (var p in arr.EnumerateArray())
                vms.Add(new PlaylistVm { Id = GetInt(p, "id"), Name = GetStr(p, "name"), Count = GetInt(p, "count") });
            _allPlaylists = vms;
            PlaylistList.ItemsSource = vms;
            CollCountText.Text = $"共 {vms.Count} 个合集";
            try { StatCollValue.Text = $"{vms.Count} 个"; } catch { }
            if (vms.Count == 0) CollTitle.Text = "合集内容";
        }
        catch (Exception ex) { CollTitle.Text = "加载合集失败：" + ex.Message; }
    }

    private static readonly Dictionary<string, WeakReference<ImageSource>> _coverCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>封面：把后端给的本地图片路径加载成限宽 BitmapImage（带旧盘符路径本地兜底 + 内存弱引用缓存，大幅省显存）。</summary>
    internal static ImageSource? LoadCoverBitmap(string coverPath, string bvid = "")
    {
        string resolved = "";
        if (!string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath))
            resolved = coverPath;
        else
        {
            // 迁移兜底：尝试在当前工作区 data\covers 下按文件名或 bvid.jpg 找回封面
            try
            {
                string? coversDir = FindCoversDir();
                if (!string.IsNullOrEmpty(coversDir))
                {
                    if (!string.IsNullOrWhiteSpace(coverPath))
                    {
                        string byName = Path.Combine(coversDir, Path.GetFileName(coverPath));
                        if (File.Exists(byName)) resolved = byName;
                    }
                    if (string.IsNullOrEmpty(resolved) && !string.IsNullOrWhiteSpace(bvid))
                    {
                        string byBv = Path.Combine(coversDir, bvid.Trim() + ".jpg");
                        if (File.Exists(byBv)) resolved = byBv;
                    }
                }
            }
            catch { }
        }
        if (string.IsNullOrEmpty(resolved)) return null;
        try
        {
            string full = Path.GetFullPath(resolved);
            if (_coverCache.TryGetValue(full, out var wr) && wr.TryGetTarget(out var cached))
                return cached;
            var uri = new Uri(full);
            ImageSource src;
            if (full.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                src = new Microsoft.UI.Xaml.Media.Imaging.SvgImageSource(uri);
            }
            else
            {
                var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage
                {
                    DecodePixelWidth = 544, // 272 DIP * 2x DPI：清晰且省下数百 MB 显存
                    DecodePixelType = Microsoft.UI.Xaml.Media.Imaging.DecodePixelType.Physical,
                    UriSource = uri,
                };
                src = bmp;
            }
            _coverCache[full] = new WeakReference<ImageSource>(src);
            return src;
        }
        catch { return null; }
    }

    private static string? FindCoversDir()
    {
        try
        {
            string direct = Path.Combine(AppContext.BaseDirectory, "data", "covers");
            if (Directory.Exists(direct)) return direct;
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            for (int k = 0; k < 7 && d != null; k++)
            {
                string cand = Path.Combine(d.FullName, "data", "covers");
                if (Directory.Exists(cand)) return cand;
                d = d.Parent;
            }
        }
        catch { }
        return null;
    }

    private int _currentPlaylistId;   // 当前选中的合集 id（"从合集移除"用）

    private async void Playlist_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlaylistList.SelectedItem is PlaylistVm pl)
        {
            CollEmptyState.Visibility = Visibility.Collapsed;
            _currentPlaylistId = pl.Id;
            CollTitle.Text = pl.Name;
            try
            {
                var root = await Backend.GetAsync<JsonElement>($"/api/playlists/{pl.Id}");
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("items", out var arr))
                {
                    int pos = 0;
                    var vms = new List<CollItemVm>();
                    foreach (var it in arr.EnumerateArray())
                    {
                        string coverPath = GetStr(it, "cover_path");
                        string q = GetStr(it, "quality");
                        vms.Add(new CollItemVm
                        {
                            Title = GetStr(it, "title"),
                            UpName = GetStr(it, "up_name"),
                            Pos = "P" + (++pos),
                            LocalPath = GetStr(it, "local_path"),
                            VideoId = GetInt(it, "media_id"),
                            // ★ 与首页同款卡片：封面 + 时长 + 画质
                            Cover = LoadCoverBitmap(coverPath),
                            DurationText = FormatDur(GetInt(it, "duration")),
                            QualityText = q,
                        });
                    }
                    CollTitle.Text = pl.Name;   // 名称里通常已含"（合集 11P）"，不再重复追加数量
                    CollSubTitle.Text = vms.Count > 0 ? $"共 {vms.Count} 个视频 · 支持拖拽调整播放顺序" : "该合集暂无视频";
                    CollBannerBg.Source = vms.FirstOrDefault(x => x.Cover != null)?.Cover;
                    MotionHelper.EnsureRoundedClip(CollBanner, 22f);
                    MotionHelper.AnimateBannerReveal(CollBannerBg, 0.48f);
                    // ★ 拖拽排序：填进 ObservableCollection（CollItems 在构造里已绑定它）
                    _allCollItems = vms;
                    _collLoading = true;
                    _collItems.Clear();
                    foreach (var vm in vms) _collItems.Add(vm);
                    _collLoading = false;
                    if (vms.Count == 0)
                    {
                        CollEmptyTitle.Text = "这个合集还是空的";
                        CollEmptyHint.Text = "回到首页，把视频卡片悬停后点「＋」加入合集。";
                        CollEmptyState.Visibility = Visibility.Visible;
                    }
                    // ★ 自动化自测：模拟把合集第一项拖到最后
                    try
                    {
                        if (Environment.GetEnvironmentVariable("DSH_REORDER_SELFTEST") == "2" && _collItems.Count > 2)
                        {
                            var first = _collItems[0];
                            _collItems.RemoveAt(0);
                            _collItems.Add(first);
                            VideoWindow.DmLog("[自测] 合集已把 P1 移到最后（模拟拖拽）");
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }
        else
        {
            CollEmptyTitle.Text = "选择一个合集";
            CollEmptyHint.Text = "从左侧选择合集查看视频，或点「＋ 新建合集」创建新的收藏分组。";
            CollEmptyState.Visibility = Visibility.Visible;
        }
    }

    // 把首页卡片加入合集（＋ 按钮）：弹出合集菜单，选一个即加入；也可新建合集并加入
    private GridViewItem? _hoveredVideoItem;
    private GridViewItem? _hoveredCollItem;

    private void CardGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Phase == 0)
        {
            if (args.ItemContainer is GridViewItem gvi)
                DispatcherQueue.TryEnqueue(() => InitCardVisuals(gvi));
            MotionHelper.AnimateCardEntrance(args.ItemContainer, args.ItemIndex);
        }
    }

    private void CollItems_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Phase == 0)
        {
            if (args.ItemContainer is GridViewItem gvi)
                DispatcherQueue.TryEnqueue(() => InitCardVisuals(gvi));
            MotionHelper.AnimateCardEntrance(args.ItemContainer, args.ItemIndex);
        }
    }

    private static void InitCardVisuals(GridViewItem item)
    {
        try
        {
            FrameworkElement? coverClipHost = null;
            FrameworkElement? shadowHost = null;
            foreach (var child in Descendants(item))
            {
                if (child is FrameworkElement fe)
                {
                    if (coverClipHost == null && fe.Name == "CoverClipHost") coverClipHost = fe;
                    else if (shadowHost == null && fe.Name == "CardShadowHost") shadowHost = fe;
                }
                if (coverClipHost != null && shadowHost != null) break;
            }
            if (coverClipHost != null) MotionHelper.EnsureRoundedClip(coverClipHost, 21f);
            if (shadowHost != null) MotionHelper.EnsureCardShadow(shadowHost, false);
        }
        catch { }
    }

    private void CardGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var item = FindAncestor<GridViewItem>(e.OriginalSource as DependencyObject);
        if (!ReferenceEquals(item, _hoveredVideoItem))
        {
            if (_hoveredVideoItem != null) SetVideoCardHover(_hoveredVideoItem, false);
            _hoveredVideoItem = item;
            if (item != null) SetVideoCardHover(item, true);
        }
        if (item != null && _visualMode != "eco")
        {
            UpdateCardHover3DTilt(item, e);
        }
    }

    private void CardGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hoveredVideoItem == null) return;
        SetVideoCardHover(_hoveredVideoItem, false);
        _hoveredVideoItem = null;
    }

    private void UpdateCardHover3DTilt(GridViewItem item, PointerRoutedEventArgs e)
    {
        Border? cardRoot = null;
        FrameworkElement? glare = null;
        foreach (var child in Descendants(item))
        {
            if (child is Border b && b.Name == "CardRoot") cardRoot = b;
            else if (child is FrameworkElement fe && fe.Name == "CardGlareLight") glare = fe;
            if (cardRoot != null && glare != null) break;
        }
        if (cardRoot != null)
            MotionHelper.UpdateCard3DTilt(cardRoot, glare, e.GetCurrentPoint(cardRoot).Position, 6.2f);
    }

    private void CollItems_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var item = FindAncestor<GridViewItem>(e.OriginalSource as DependencyObject);
        if (ReferenceEquals(item, _hoveredCollItem)) return;
        if (_hoveredCollItem != null) ApplyCardGlassHover(_hoveredCollItem, false);
        _hoveredCollItem = item;
        if (item != null) ApplyCardGlassHover(item, true);
    }

    private void CollItems_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_hoveredCollItem == null) return;
        ApplyCardGlassHover(_hoveredCollItem, false);
        _hoveredCollItem = null;
    }

    private void SetVideoCardHover(GridViewItem item, bool hovered)
    {
        SetVideoCardActions(item, hovered);
        ApplyCardGlassHover(item, hovered);
    }

    private void ApplyCardGlassHover(GridViewItem item, bool hovered)
    {
        Border? cardRoot = null;
        FrameworkElement? coverClipHost = null;
        FrameworkElement? coverImg = null;
        FrameworkElement? shadowHost = null;
        FrameworkElement? playBadge = null;
        FrameworkElement? hoverSheen = null;
        FrameworkElement? lineArt = null;
        FrameworkElement? glare = null;
        foreach (var child in Descendants(item))
        {
            if (child is Border b && b.Name == "CardRoot") cardRoot = b;
            else if (child is FrameworkElement fe)
            {
                if (coverClipHost == null && fe.Name == "CoverClipHost") coverClipHost = fe;
                else if (coverImg == null && fe.Name == "CoverImg") coverImg = fe;
                else if (shadowHost == null && fe.Name == "CardShadowHost") shadowHost = fe;
                else if (playBadge == null && fe.Name == "PlayBadge") playBadge = fe;
                else if (hoverSheen == null && fe.Name == "CardHoverSheen") hoverSheen = fe;
                else if (fe.Name == "CardLineArt") lineArt = fe;
                else if (glare == null && fe.Name == "CardGlareLight") glare = fe;
            }
        }
        if (lineArt != null) MotionHelper.FadeDetail(lineArt, hovered && _ambientRunning ? 0.92f : 0.38f);
        if (!hovered) MotionHelper.ResetCard3DTilt(cardRoot, glare);
        Brush? idleBorder = ((FrameworkElement)Content).Resources.TryGetValue("GlassBorderBrush", out var gb) && gb is Brush br ? br : null;
        MotionHelper.SetCardHoverState(
            cardRoot ?? (FrameworkElement)item,
            coverClipHost,
            coverImg,
            cardRoot,
            shadowHost,
            playBadge,
            hovered,
            idleBorder,
            coverClipRadius: 21f,
            hoverSheen: hoverSheen);
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match) return match;
            node = VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private static void SetVideoCardActions(object sender, bool show)
    {
        if (sender is not DependencyObject root) return;
        foreach (var child in Descendants(root))
        {
            if (child is Button button)
            {
                button.IsHitTestVisible = show;
                MotionHelper.AnimateFadePop(button, show);
            }
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private async void CardAddToCollection_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VideoItem vi || vi.Id <= 0) { ShowStatus("仅库内视频可加入合集（本地导入的视频没有库记录）"); return; }
        await PlaylistMenu.ShowAsync((FrameworkElement)sender, vi.Id, vi.Title, RootXamlRoot, name =>
        {
            if (name == "__fail__") ShowStatus("仅库内视频可加入合集（本地导入的视频没有库记录）");
            else if (name.StartsWith("__err__")) ShowStatus("加入合集失败：" + name.Substring(7));
            else if (name.StartsWith("__dup__")) ShowStatus($"《{vi.Title}》已经在合集「{name.Substring(7)}」里了");
            else { ShowStatus($"已加入合集「{name}」"); LoadPlaylistsAsync(); }
        });
    }

    // 删除主页视频卡片（删本地文件 + 记录）
    private async void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VideoItem vi || vi.Id <= 0) { ShowStatus("仅可删除带记录的视频"); return; }
        if (!await ConfirmAsync($"删除《{vi.Title}》？\n将删除本地文件及记录。", "删除视频")) return;
        try
        {
            // ★ 一个卡片 = 一个视频（一个分P），可能包含多个画质版本 → 按 (Bvid, 分P) 整个删掉，
            //   否则只会删掉"画质最高"那一条，留下同视频的其它画质（看起来像没删干净）。
            if (!string.IsNullOrEmpty(vi.Bvid)) await Backend.DeleteVideoByBvidAsync(vi.Bvid, vi.Page);
            else await Backend.DeleteVideoAsync(vi.Id);
            ShowStatus($"已删除《{vi.Title}》");
            LoadVideosAsync();
        }
        catch (Exception ex) { ShowStatus("删除失败：" + ex.Message); }
    }

    // 删除合集
    private async void PlaylistDelete_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PlaylistVm pl) return;
        if (!await ConfirmAsync($"删除合集《{pl.Name}》？\n（合集内的视频文件不会删除）", "删除合集")) return;
        try
        {
            await Backend.DeletePlaylistAsync(pl.Id);
            _currentPlaylistId = 0;
            _collLoading = true;
            _collItems.Clear();
            _allCollItems.Clear();
            _collLoading = false;
            CollTitle.Text = "合集内容";
            CollSubTitle.Text = "从左侧选择一个合集即可浏览与拖拽排序";
            CollBannerBg.Source = null;
            CollEmptyTitle.Text = "选择一个合集";
            CollEmptyHint.Text = "从左侧选择合集查看视频，或点「＋ 新建合集」创建新的收藏分组。";
            CollEmptyState.Visibility = Visibility.Visible;
            LoadPlaylistsAsync();
        }
        catch (Exception ex) { ShowStatus("删除失败：" + ex.Message); }
    }

    // 从当前合集移除单个视频
    private async void CollItemRemove_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CollItemVm it || _currentPlaylistId <= 0) return;
        if (!await ConfirmAsync($"从合集移除《{it.Title}》？\n（不影响本地文件）", "移除")) return;
        try { await Backend.RemovePlaylistItemAsync(_currentPlaylistId, it.VideoId); LoadPlaylistsAsync(); if (PlaylistList.SelectedItem is PlaylistVm pl) Playlist_SelectionChanged(null, null); }
        catch (Exception ex) { ShowStatus("移除失败：" + ex.Message); }
    }

    private async Task<bool> ConfirmAsync(string msg, string title)
    {
        var dlg = new ContentDialog { Title = title, Content = msg, PrimaryButtonText = "确定", CloseButtonText = "取消", XamlRoot = RootXamlRoot };
        return await dlg.ShowAsync() == ContentDialogResult.Primary;
    }

    private static void ApplyResumeFromMap(VideoItem vi, Dictionary<string, (long posMs, long durMs)> map)
    {
        if (string.IsNullOrWhiteSpace(vi.FilePath)) return;
        string key;
        try { key = Path.GetFullPath(vi.FilePath).Trim().ToLowerInvariant(); }
        catch { key = vi.FilePath.Trim().ToLowerInvariant(); }
        if (map.TryGetValue(key, out var rec))
            vi.ApplyResume(rec.posMs, rec.durMs > 0 ? rec.durMs : vi.DurationMs);
        else
            vi.ApplyResume(0, 0);
    }

    public void RefreshResumeProgressUi()
    {
        try
        {
            var map = Backend.LoadAllResumeProgress();
            foreach (var vi in _allCards) ApplyResumeFromMap(vi, map);
            foreach (var vi in _cards) ApplyResumeFromMap(vi, map);
            UpdateHomeTelemetryAndFeatured();
        }
        catch { }
    }

    // ================= ★ 视觉模式切换（光追 3D 水晶 / 静谧节能 / 曜石影院）+ 零卡顿环境动画 =================
    private ImageSource? _bgCelestialCache;
    private ImageSource? _bgObsidianCache;

    private ImageSource? LoadStudioBackdrop(bool obsidian)
    {
        try
        {
            if (obsidian && _bgObsidianCache != null) return _bgObsidianCache;
            if (!obsidian && _bgCelestialCache != null) return _bgCelestialCache;
            string name = obsidian ? "bg_obsidian_3d.jpg" : "bg_celestial_3d.jpg";
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
            if (!File.Exists(path)) return null;
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path));
            if (obsidian) _bgObsidianCache = bmp; else _bgCelestialCache = bmp;
            return bmp;
        }
        catch { return null; }
    }

    private void StartAllAmbientAnimations()
    {
        if (_ambientRunning) return;
        _ambientRunning = true;
        MotionHelper.StartBackdropBreathing(StudioBackdropImg);
        MotionHelper.StartGlowPulse(LogoHalo, 0.55f, 1.0f, 3);
        MotionHelper.StartSlowSpin(LogoSpinHalo, 24, reverse: false);
        MotionHelper.StartGlowPulse(TopPrecisionMarks, 0.35f, 0.98f, 6);
        SyncOrnaments();
        MotionHelper.StartShimmerSweep(HomeHeroBorder, HomeHeroSheen, -360f, 1950f, 8, 26f);
        MotionHelper.StartShimmerSweep(DlHeroBorder, DlHeroSheen, -360f, 1950f, 9, 24f);
        MotionHelper.StartShimmerSweep(CollHeroBorder, CollHeroSheen, -360f, 1950f, 9, 24f);
        MotionHelper.StartShimmerSweep(ExtHeroBorder, ExtHeroSheen, -360f, 1950f, 9, 24f);
    }

    private void StopAllAmbientAnimations()
    {
        if (!_ambientRunning) return;
        _ambientRunning = false;
        MotionHelper.StopAmbientAnimations(
            StudioBackdropImg, LogoHalo, LogoSpinHalo,
            HomeHeroSheen, DlHeroSheen, CollHeroSheen, ExtHeroSheen, TopPrecisionMarks);
        SyncOrnaments();
        try { HomeHeroSheen.Opacity = 0; DlHeroSheen.Opacity = 0; CollHeroSheen.Opacity = 0; ExtHeroSheen.Opacity = 0; } catch { }
    }

    // 区分首页与宽屏镜盘：切走、缩小或节能时不让隐藏的装饰继续自转。
    private bool _deckMoving, _dialMoving;
    private void SyncOrnaments()
    {
        bool deck = _ambientRunning && _activeTab == "home";
        bool dial = deck && LensOrnament.Visibility == Visibility.Visible;
        if (deck != _deckMoving)
        {
            _deckMoving = deck;
            if (deck)
            {
                MotionHelper.StartGlowPulse(HeroSilk, 0.12f, 0.55f, 7);
                MotionHelper.StartGlowPulse(HeroPlume, 0.45f, 0.96f, 5);
                MotionHelper.StartGlowPulse(VideosGlint, 0.20f, 0.95f, 4);
                MotionHelper.StartGlowPulse(HdGlint, 0.24f, 0.96f, 5);
                MotionHelper.StartGlowPulse(CollGlint, 0.18f, 0.90f, 6);
                MotionHelper.StartGlowPulse(DlGlint, 0.22f, 0.95f, 7);
            }
            else MotionHelper.StopAmbientAnimations(HeroSilk, HeroPlume, VideosGlint, HdGlint, CollGlint, DlGlint);
        }
        if (dial == _dialMoving) return;
        _dialMoving = dial;
        if (!dial)
        {
            MotionHelper.StopAmbientAnimations(LensAstrolabe, LensOrbitOuter, LensOrbitInner, LensOrbitPulse, LensStarA, LensStarB, LensStarC);
            return;
        }
        MotionHelper.StartSlowSpin(LensAstrolabe, 56);
        MotionHelper.StartSlowSpin(LensOrbitOuter, 27, reverse: true);
        MotionHelper.StartSlowSpin(LensOrbitInner, 19);
        MotionHelper.StartSlowSpin(LensOrbitPulse, 42, reverse: true);
        MotionHelper.StartStarTwinkle(LensStarA, -5f, 4);
        MotionHelper.StartStarTwinkle(LensStarB, -7f, 5, 800);
        MotionHelper.StartStarTwinkle(LensStarC, -4f, 6, 1600);
    }

    private void SyncAmbientAnimations()
    {
        bool shouldRun = !_isMinimized && _visualMode == "celestial" && MotionHelper.AnimationsEnabled;
        if (shouldRun) StartAllAmbientAnimations();
        else StopAllAmbientAnimations();
    }

    private static LinearGradientBrush MakeShellBg(params (byte r, byte g, byte b, double off)[] stops)
    {
        var br = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        foreach (var s in stops)
            br.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, s.r, s.g, s.b), Offset = s.off });
        return br;
    }

    private void ApplyVisualMode(string mode, bool save, bool showToast)
    {
        _visualMode = mode is "celestial" or "eco" or "obsidian" ? mode : "celestial";
        if (save) Backend.SaveVisualMode(_visualMode);
        try
        {
            if (_visualMode == "obsidian")
            {
                VisualModeBtn.Content = "❖ 曜石影院";
                RootShell.Background = MakeShellBg((0x05, 0x07, 0x0E, 0), (0x09, 0x0D, 0x1A, 1));
                StudioBackdropImg.Source = LoadStudioBackdrop(obsidian: true);
                AmbientCanvas.Opacity = 0.96;
                BackdropVeil.Opacity = 0.72;
            }
            else if (_visualMode == "eco")
            {
                VisualModeBtn.Content = "☾ 静谧节能";
                RootShell.Background = MakeShellBg((0x09, 0x10, 0x26, 0), (0x12, 0x18, 0x38, 1));
                StudioBackdropImg.Source = LoadStudioBackdrop(obsidian: false);
                AmbientCanvas.Opacity = 0.96;
                BackdropVeil.Opacity = 0.70;
            }
            else
            {
                VisualModeBtn.Content = "✦ 星璃穹境";
                RootShell.Background = MakeShellBg((0x09, 0x10, 0x26, 0), (0x12, 0x18, 0x38, 1));
                StudioBackdropImg.Source = LoadStudioBackdrop(obsidian: false);
                AmbientCanvas.Opacity = 1.0;
                BackdropVeil.Opacity = 0.58;
            }
            LensArt.Opacity = _visualMode == "obsidian" ? 0.42 : 1.0;
            LensOrnament.Opacity = _visualMode == "obsidian" ? 0.17 : 0.86;
            SyncAmbientAnimations();
            DispatcherQueue.TryEnqueue(UpdateTitleBarDragRegion);
            if (showToast)
            {
                string desc = _visualMode switch
                {
                    "eco" => "已切换「静谧节能」：暂停背景循环动效",
                    "obsidian" => "已切换「曜石影院」：降低背景和镜头亮度",
                    _ => "已切换「星璃穹境」：开启星盘旋转、羽纹流光与星芒",
                };
                ShowStatus(desc);
            }
        }
        catch { }
    }

    private void VisualModeBtn_Click(object sender, RoutedEventArgs e)
    {
        string next = _visualMode switch
        {
            "celestial" => "eco",
            "eco" => "obsidian",
            _ => "celestial",
        };
        ApplyVisualMode(next, save: true, showToast: true);
    }

    // ================= ★ 卡片右键菜单 + 拖拽视频入库 =================
    private void CardMenuPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is VideoItem vi && !string.IsNullOrEmpty(vi.FilePath))
            ShowVideo(vi.FilePath);
    }

    private async void CardMenuAddColl_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VideoItem vi || vi.Id <= 0)
        {
            ShowStatus("仅库内视频可加入合集（请先导入视频库）");
            return;
        }
        await PlaylistMenu.ShowAsync(CardGrid, vi.Id, vi.Title, RootXamlRoot, name =>
        {
            if (name == "__fail__") ShowStatus("仅库内视频可加入合集");
            else if (name.StartsWith("__err__")) ShowStatus("加入合集失败：" + name.Substring(7));
            else if (name.StartsWith("__dup__")) ShowStatus($"《{vi.Title}》已经在合集「{name.Substring(7)}」里了");
            else { ShowStatus($"已加入合集「{name}」"); LoadPlaylistsAsync(); }
        });
    }

    private void CardMenuOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VideoItem vi || string.IsNullOrEmpty(vi.FilePath)) return;
        try
        {
            if (File.Exists(vi.FilePath))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{vi.FilePath}\"") { UseShellExecute = true });
            else
                ShowStatus("打开失败：文件不存在");
        }
        catch (Exception ex) { ShowStatus("打开目录失败：" + ex.Message); }
    }

    private void CardMenuCopyTitle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VideoItem vi || string.IsNullOrEmpty(vi.Title)) return;
        try
        {
            var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
            dp.SetText(vi.Title);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            ShowStatus($"已复制标题：{vi.Title}");
        }
        catch (Exception ex) { ShowStatus("复制失败：" + ex.Message); }
    }

    private void CardMenuDelete_Click(object sender, RoutedEventArgs e) => CardDelete_Click(sender, e);

    private void Main_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "导入视频到璃鸢镜媒体库";
            MainDropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void Main_DragLeave(object sender, DragEventArgs e)
    {
        MainDropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Main_Drop(object sender, DragEventArgs e)
    {
        MainDropOverlay.Visibility = Visibility.Collapsed;
        try
        {
            if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
            var items = await e.DataView.GetStorageItemsAsync();
            var files = items.OfType<Windows.Storage.StorageFile>()
                .Where(f => Exts.Contains(Path.GetExtension(f.Path), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (files.Count == 0) { ShowStatus("未检测到支持的视频格式（支持 MP4/MKV/WebM/MOV/AVI/FLV）"); return; }

            ShowStatus($"正在导入 {files.Count} 个本地视频并生成高清封面…");
            int ok = 0, dup = 0;
            foreach (var sf in files)
            {
                string resp = await Backend.ImportLocalVideoAsync(sf.Path, Path.GetFileNameWithoutExtension(sf.Path));
                try
                {
                    using var doc = JsonDocument.Parse(resp);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("ok", out var ov) && ov.ValueKind == JsonValueKind.True)
                    {
                        if (r.TryGetProperty("duplicate", out var dv) && dv.ValueKind == JsonValueKind.True) dup++;
                        else ok++;
                    }
                }
                catch { }
            }
            LoadVideosAsync();
            if (ok > 0 && dup > 0) ShowStatus($"已导入 {ok} 个视频并截取封面（{dup} 个已在库中）");
            else if (ok > 0) ShowStatus($"已成功导入 {ok} 个视频并自动生成高清封面");
            else if (dup > 0) ShowStatus($"所选 {dup} 个视频已在视频库中");
            else ShowStatus("导入失败：请确认后端服务已就绪");
        }
        catch (Exception ex) { ShowStatus("拖拽导入失败：" + ex.Message); }
    }

    // ================= ★ 全局玻璃 Toast 通知（替代旧版只写隐藏 CollTitle 的 ShowStatus） =================
    private void ShowStatus(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return;
        try
        {
            bool isErr = msg.Contains("失败") || msg.Contains("错误") || msg.Contains("仅库内") || msg.Contains("仅可");
            bool isOk = msg.Contains("已加入") || msg.Contains("已成功") || msg.Contains("已导入") || msg.Contains("已复制") || msg.Contains("已删除") || msg.Contains("已切换");
            GlobalToastIcon.Text = isErr ? "⚠" : (isOk ? "✓" : "✦");
            GlobalToastIcon.Foreground = new SolidColorBrush(isErr
                ? Windows.UI.Color.FromArgb(255, 0xFF, 0x8C, 0xB4)
                : (isOk ? Windows.UI.Color.FromArgb(255, 0x6C, 0xFF, 0xB8)
                        : Windows.UI.Color.FromArgb(255, 0x7A, 0xF8, 0xFF)));
            GlobalToastText.Text = msg;
            GlobalToastBorder.Visibility = Visibility.Visible;
            MotionHelper.AnimateFadePop(GlobalToastBorder, true);
            if (_toastTimer == null)
            {
                _toastTimer = DispatcherQueue.CreateTimer();
                _toastTimer.Interval = TimeSpan.FromMilliseconds(3800);
                _toastTimer.IsRepeating = false;
                _toastTimer.Tick += (_, _) => { try { GlobalToastBorder.Visibility = Visibility.Collapsed; } catch { } };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }
        catch { }
    }

    private void GlobalToastClose_Click(object sender, RoutedEventArgs e)
    {
        try { GlobalToastBorder.Visibility = Visibility.Collapsed; _toastTimer?.Stop(); } catch { }
    }

    private async void NewPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var tb = new TextBox { PlaceholderText = "合集名称", Width = 300 };
        var dlg = new ContentDialog { Title = "新建合集", Content = tb, PrimaryButtonText = "创建", CloseButtonText = "取消", XamlRoot = RootXamlRoot };
        if (await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(tb.Text))
        {
            try
            {
                await Backend.PostAsync("/api/playlists", new { name = tb.Text.Trim() });
                LoadPlaylistsAsync();
            }
            catch (Exception ex) { CollTitle.Text = "创建失败：" + ex.Message; }
        }
    }

    private void CollItem_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CollItemVm it && !string.IsNullOrEmpty(it.LocalPath))
            ShowVideo(it.LocalPath, _currentPlaylistId);   // ★ 带上来源合集
    }

    // ---- 打开视频文件 ----
    /// <summary>添加视频：复制到视频库（data/local_videos）并登记，随后刷新首页。</summary>
    private async void AddVideoBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            picker.ViewMode = PickerViewMode.Thumbnail;
            foreach (var ext in Exts) picker.FileTypeFilter.Add(ext);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            string resp = await Backend.ImportLocalVideoAsync(file.Path);
            System.Text.Json.JsonElement root;
            try { root = System.Text.Json.JsonDocument.Parse(resp).RootElement; }
            catch { return; }
            bool ok = root.ValueKind == System.Text.Json.JsonValueKind.Object
                      && root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == System.Text.Json.JsonValueKind.True;
            if (!ok)
            {
                string err = "";
                try { if (root.TryGetProperty("detail", out var d)) err = d.ToString(); } catch { }
                HomeCountText.Text = "添加失败：" + (err.Length > 0 ? err : resp);
                return;
            }
            string copied = "";
            try { if (root.TryGetProperty("copied_to", out var p)) copied = p.GetString() ?? ""; } catch { }
            LoadVideosAsync();                // 首页卡片立即出现
            if (!string.IsNullOrEmpty(copied) && File.Exists(copied)) ShowVideo(copied);
        }
        catch (Exception ex) { HomeCountText.Text = "添加失败：" + ex.Message; }
    }

    // ================= 通用扩展 Tab =================
    private readonly Dictionary<string, UserControl> _extensionViews = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _extensionNavButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _nativeNavButtons = new(StringComparer.OrdinalIgnoreCase);

    private async Task ShowNativeExtensionErrorAsync(string message)
    {
        try
        {
            var dlg = new ContentDialog
            {
                Title = "原生扩展",
                Content = message,
                CloseButtonText = "确定",
                XamlRoot = RootXamlRoot,
            };
            await dlg.ShowAsync();
        }
        catch { }
    }

    /// <summary>
    /// 清单驱动：安装/启用一个带 sidebar 的读者扩展后，自动生成左侧 Tab + 书库页。
    /// 这里不出现任何 EPUB/PDF/TXT 分支；它们只是三个普通 ExtensionDefinition。
    /// </summary>
    private void RefreshExtensionTabs()
    {
        try
        {
            ExtensionTabsHost.Children.Clear();
            ExtensionTabsHost.Visibility = Visibility.Collapsed;
            ExtensionNavs.Children.Clear();
            _nativeNavButtons.Clear();
            _extensionViews.Clear();
            _extensionNavButtons.Clear();

            var res = ((FrameworkElement)Content).Resources;
            Brush subBrush = res.TryGetValue("TextSub", out var subObj) && subObj is Brush sb ? sb : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 156, 160, 165));
            foreach (var def in ExtensionCatalog.LoadDefinitions().Where(x => x.Library.Sidebar))
            {
                UserControl view = new ExtensionTabView(def);
                view.Visibility = Visibility.Collapsed;
                ExtensionTabsHost.Children.Add(view);
                _extensionViews[def.Info.Id] = view;

                var icon = new FontIcon
                {
                    Glyph = NormalizeGlyph(def.Library.Glyph, "\uE8A5"),
                    FontSize = 20,
                    Foreground = subBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var label = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(def.Library.NavLabel) ? def.Info.Name : def.Library.NavLabel,
                    Foreground = subBrush,
                    FontSize = 10.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var stack = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
                stack.Children.Add(icon);
                stack.Children.Add(label);
                var button = new Button
                {
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    CornerRadius = new CornerRadius(15),
                    Width = 56,
                    Height = 54,
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Tag = def.Info.Id,
                    Content = stack,
                    Visibility = Visibility.Visible,
                };
                AutomationProperties.SetAutomationId(button, "NavExt_" + def.Info.Id);
                MotionHelper.AttachButtonSpring(button);
                button.Click += Nav_Click;
                ExtensionNavs.Children.Add(button);
                _extensionNavButtons[def.Info.Id] = button;
            }
            // 原生扩展（DLL）：同样挂左侧快捷按钮，点击开一个新的原生窗口。
            foreach (var native in NativeExtensionManager.Discover())
            {
                var manifest = native.Manifest;
                var icon = new FontIcon
                {
                    Glyph = NormalizeGlyph(manifest.Glyph, "\uE7FC"),
                    FontSize = 20,
                    Foreground = subBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var label = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(manifest.NavLabel) ? manifest.Name : manifest.NavLabel,
                    Foreground = subBrush,
                    FontSize = 10.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var stack = new StackPanel
                {
                    Orientation = Orientation.Vertical,
                    Spacing = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                stack.Children.Add(icon);
                stack.Children.Add(label);
                var nativeButton = new Button
                {
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    CornerRadius = new CornerRadius(15),
                    Width = 56,
                    Height = 54,
                    Padding = new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Tag = "native:" + manifest.Id,
                    Content = stack,
                    Visibility = Visibility.Visible,
                };
                AutomationProperties.SetAutomationId(nativeButton, "NavNative_" + manifest.Id);
                AutomationProperties.SetName(nativeButton, manifest.Name);
                MotionHelper.AttachButtonSpring(nativeButton);
                nativeButton.Click += Nav_Click;
                ExtensionNavs.Children.Add(nativeButton);
                _nativeNavButtons[manifest.Id] = nativeButton;
            }
            UpdateExtensionTabVisibility();
        }catch (Exception ex) { try { ExtStatusText.Text = "扩展 Tab 初始化失败：" + ex.Message; } catch { } }
    }

    private void UpdateExtensionTabVisibility()
    {
        foreach (var pair in _extensionViews)
        {
            bool visible = ExtensionCatalog.IsEnabled(pair.Key);
            pair.Value.Visibility = Visibility.Collapsed;
            if (_extensionNavButtons.TryGetValue(pair.Key, out var btn))
                btn.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private bool TryShowExtensionTab(string id)
    {
        if (!_extensionViews.TryGetValue(id, out var view)) return false;
        bool enabled = ExtensionCatalog.IsEnabled(id);
        if (!enabled) return false;
        foreach (var v in _extensionViews.Values) v.Visibility = Visibility.Collapsed;
        view.Visibility = Visibility.Visible;
        if (view is ExtensionTabView tabView)
        {
            tabView.SetSearchQuery(_searchQuery);
            tabView.Refresh();
        }
        return true;
    }

    /// <summary>
    /// 打开一个 .lyrnb：文件关联/双击启动和外部路径共用。
    /// 若笔记本扩展已安装，则链接式加入书库（不复制文件）并打开编辑窗口。
    /// </summary>
    /// <summary>用已安装的 reader 扩展打开一个文件（命令行 / 拖放 / 关联启动）。</summary>
    public bool OpenReaderFile(string path, bool startEdit = false)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) return false;
            string ext = Path.GetExtension(full).ToLowerInvariant();
            var def = ExtensionCatalog.LoadDefinitions().FirstOrDefault(d =>
                d.IsReader && d.Info.FileTypes.Any(t => string.Equals(t, ext, StringComparison.OrdinalIgnoreCase)));
            if (def == null || ExtensionCatalog.MissingRequires(def).Count > 0) return false;
            var existing = ExtensionLibraryService.Load(def.Info.Id)
                .FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Path), full, StringComparison.OrdinalIgnoreCase));
            if (existing == null) ExtensionLibraryService.AddLinkedFile(def, full);
            if (_extensionViews.TryGetValue(def.Info.Id, out var view) && view is ExtensionTabView tv) tv.Refresh();
            var win = ExtensionManager.OpenReader(def, full, startEdit: startEdit);
            if (win == null) return false;
            win.Activate();
            return true;
        }
        catch { return false; }
    }

    public bool OpenNotebookFile(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full)) return false;
            string ext = Path.GetExtension(full).ToLowerInvariant();
            var def = ExtensionCatalog.LoadDefinitions().FirstOrDefault(d =>
                d.IsNotebook && d.Info.FileTypes.Any(t => string.Equals(t, ext, StringComparison.OrdinalIgnoreCase)));
            if (def == null) return false;
            var existing = ExtensionLibraryService.Load(def.Info.Id)
                .FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Path), full, StringComparison.OrdinalIgnoreCase));
            if (existing == null) ExtensionLibraryService.AddLinkedFile(def, full);
            if (_extensionViews.TryGetValue(def.Info.Id, out var view) && view is ExtensionTabView tv) tv.Refresh();
            var win = ExtensionManager.OpenReader(def, full);
            if (win == null) return false;
            win.Activate();
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// 通用宿主桥接：工具扩展下载完文件后，交给对应读者扩展的书库。
    /// 例如工具扩展下载了 .epub，就找已安装且支持 .epub 的读者扩展，调用它的书库添加逻辑。
    /// </summary>
    public (bool ok, string extensionId, string title, string error) ImportDownloadedBook(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string novelRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "data", "novel_library"));
            if (!full.StartsWith(novelRoot, StringComparison.OrdinalIgnoreCase))
                return (false, "", "", "只允许导入 data/novel_library 下的文件");
            if (!File.Exists(full)) return (false, "", "", "文件不存在");
            string ext = Path.GetExtension(full).ToLowerInvariant();
            var def = ExtensionCatalog.LoadDefinitions().FirstOrDefault(d =>
                d.IsReader && d.Library.Sidebar &&
                d.Info.FileTypes.Any(t => string.Equals(t, ext, StringComparison.OrdinalIgnoreCase)));
            if (def == null) return (false, "", "", "没有安装支持 " + ext + " 的阅读器扩展");

            // 下载工具会在书目录写 book.json；优先用它拿真实书名/作者/封面，
            // 这样阅读器书库里不会再显示“本地 EPUB”和空白封面。
            string sourceId = "", title = "", author = "", cover = "";
            try
            {
                string sidecar = Path.Combine(Path.GetDirectoryName(full)!, "book.json");
                if (File.Exists(sidecar))
                {
                    using var sd = JsonDocument.Parse(File.ReadAllText(sidecar));
                    if (sd.RootElement.TryGetProperty("book", out var bk) && bk.ValueKind == JsonValueKind.Object)
                    {
                        if (bk.TryGetProperty("book_id", out var bid) && bid.ValueKind == JsonValueKind.String) sourceId = bid.GetString() ?? "";
                        if (bk.TryGetProperty("book_name", out var bn) && bn.ValueKind == JsonValueKind.String) title = bn.GetString() ?? "";
                        if (bk.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.String) author = au.GetString() ?? "";
                        if (bk.TryGetProperty("cover", out var cv) && cv.ValueKind == JsonValueKind.String) cover = cv.GetString() ?? "";
                    }
                }
            }
            catch { }
            var item = ExtensionLibraryService.ImportOrUpdate(def, full, sourceId, title, author, cover);
            if (_extensionViews.TryGetValue(def.Info.Id, out var view) && view is ExtensionTabView tv) tv.Refresh();
            return (true, def.Info.Id, item.Title, "");
        }
        catch (Exception ex) { return (false, "", "", ex.Message); }
    }

    public void NotifyBookSaved(string extensionId, string path)
    {
        try
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    var synced = ExtensionLibraryService.SyncBookMetadata(extensionId, path);
                    if (_extensionViews.TryGetValue(extensionId, out var view) && view is ExtensionTabView tv)
                        tv.RefreshAfterBookSaved(synced?.Id);
                    if (synced != null) ShowStatus($"✓ 已保存并同步书库：《{synced.Title}》");
                }
                catch { }
            });
        }
        catch { }
    }


    // ---- 扩展更新检查：查 GitHub 最新 Release，显示是否有新版本 ----
    private async Task CheckExtensionUpdatesAsync()
    {
        if (_extChecking) return;
        _extChecking = true;
        _extLatestFailed.Clear();
        try
        {
            var installedIds = ExtensionCatalog.LoadAll().Select(ext => ext.Id)
                .Concat(NativeExtensionManager.Discover().Select(desc => desc.Manifest.Id))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var ext in installedIds)
            {
                var av = AvailableExtensions.FirstOrDefault(a => string.Equals(a.Id, ext, StringComparison.OrdinalIgnoreCase));
                if (av == null || string.IsNullOrEmpty(av.Repo)) continue;
                string latestTag = await FetchLatestTagAsync(av.Repo);
                if (latestTag.Length > 0) _extLatest[ext] = latestTag;
                else _extLatestFailed.Add(ext);
            }
        }
        catch { }
        finally
        {
            _extChecking = false;
            _extCheckDone = true;
            RefreshExtensionsPage();
        }
    }

    /// <summary>
    /// 取仓库最新 Release 的版本号。先走网页跳转 github.com/…/releases/latest → …/releases/tag/vX.Y.Z，
    /// 这条路不受 GitHub API 每小时 60 次/IP 的匿名限流（限流时 API 返回 403，以前就一直显示「正在检查更新…」）；
    /// 跳转拿不到再退回 API。都失败返回空串。
    /// </summary>
    private static async Task<string> FetchLatestTagAsync(string repo)
    {
        try
        {
            using var handler = new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false };
            using var http = new System.Net.Http.HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LyraViewer-ExtUpdate/1.0");
            using var resp = await http.GetAsync($"https://github.com/{repo}/releases/latest");
            string loc = resp.Headers.Location?.ToString() ?? "";
            int i = loc.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                string tag = Uri.UnescapeDataString(loc.Substring(i + 5)).Trim().TrimStart('v', 'V');
                if (Version.TryParse(tag, out _)) return tag;
            }
        }
        catch { }
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LyraViewer-ExtUpdate/1.0");
            string json = await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("tag_name", out var t))
            {
                string tag = (t.GetString() ?? "").TrimStart('v', 'V');
                if (Version.TryParse(tag, out _)) return tag;
            }
        }
        catch { }
        return "";
    }

    private static bool IsNewerVersion(string latest, string installed)
    {
        if (!Version.TryParse(latest.TrimStart('v', 'V'), out var l)) return false;
        if (!Version.TryParse(installed.TrimStart('v', 'V'), out var i)) return true;
        return l > i;
    }

    private static (string Title, string Author) ReadEpubMeta(string path)
    {
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            var container = zip.GetEntry("META-INF/container.xml");
            if (container == null) return ("", "");
            using var cs = container.Open();
            var cdoc = System.Xml.Linq.XDocument.Load(cs);
            var root = cdoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
            string opf = root?.Attribute("full-path")?.Value ?? "";
            if (opf.Length == 0) return ("", "");
            var oe = zip.GetEntry(opf);
            if (oe == null) return ("", "");
            using var os = oe.Open();
            var odoc = System.Xml.Linq.XDocument.Load(os);
            string title = odoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim() ?? "";
            string author = odoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "creator")?.Value?.Trim() ?? "";
            return (title, author);
        }
        catch { return ("", ""); }
    }

    // ================= ★ 扩展中心：下载 / 管理 =================
    private void RefreshExtBtn_Click(object sender, RoutedEventArgs e)
    {
        _extCheckDone = false;
        _extLatest.Clear();
        RefreshExtensionsPage();
    }

    private void RefreshExtensionsPage(bool rebuildTabs = true)
    {
        try
        {
            ExtItemsPanel.Children.Clear();
            var installed = ExtensionCatalog.LoadAll();
            var nativeInstalled = NativeExtensionManager.Discover();
            var installedIds = new HashSet<string>(installed.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var native in nativeInstalled) installedIds.Add(native.Manifest.Id);
            bool hasQuery = !string.IsNullOrWhiteSpace(_searchQuery);
            bool showInstalled = _extFilterMode != "available";
            bool showAvailable = _extFilterMode != "installed";
            int shown = 0;
            if (showInstalled)
            {
                foreach (var ext in installed)
                {
                    if (hasQuery &&
                        !(ext.Name?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(ext.Description?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(ext.Id?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false))
                        continue;
                    ExtItemsPanel.Children.Add(BuildInstalledExtCard(ext));
                    shown++;
                }
                foreach (var native in nativeInstalled)
                {
                    var m = native.Manifest;
                    if (hasQuery &&
                        !(m.Name?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(m.Description?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(m.Id?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false))
                        continue;
                    ExtItemsPanel.Children.Add(BuildInstalledNativeExtCard(native));
                    shown++;
                }
            }
            if (showAvailable)
            {
                foreach (var av in AvailableExtensions)
                {
                    if (installedIds.Contains(av.Id)) continue;
                    if (hasQuery &&
                        !(av.Name?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(av.Description?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) &&
                        !(av.Id?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false))
                        continue;
                    ExtItemsPanel.Children.Add(BuildAvailableExtCard(av));
                    shown++;
                }
            }
            if (shown == 0)
            {
                ExtItemsPanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 12, 22, 33)),
                    BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 27, 42, 57)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(24),
                    Child = new TextBlock
                    {
                        Text = hasQuery ? $"未找到包含「{_searchQuery}」的扩展" : "当前筛选下暂无扩展",
                        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 127, 153, 174)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                });
            }
            int installedCount = installed.Count + nativeInstalled.Count;
            ExtStatusText.Text = hasQuery || _extFilterMode != "all"
                ? $"当前显示 {shown} 个 · 已安装 {installedCount} 个扩展"
                : (installedCount == 0 ? "尚未安装扩展" : $"已安装 {installedCount} 个扩展");
            if (rebuildTabs) RefreshExtensionTabs();
            if (!_extChecking && !_extCheckDone) _ = CheckExtensionUpdatesAsync();
        }
        catch (Exception ex) { ExtStatusText.Text = "读取扩展失败：" + ex.Message; }
    }

    private Border MakeExtCard()
    {
        var res = ((FrameworkElement)Content).Resources;
        Brush idleBorder = res.TryGetValue("GlassBorderBrush", out var gb) && gb is Brush br
            ? br
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0x52, 0x9E, 0xF2, 0xFF));
        Brush cardBg = res.TryGetValue("CardSurfaceBrush", out var cb) && cb is Brush cbr
            ? cbr
            : new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 25, 49, 86));
        var card = new Border
        {
            Background = cardBg,
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(18, 15, 18, 15),
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 3),
        };
        card.PointerEntered += (_, _) => MotionHelper.SetSimpleCardHover(card, null, true, idleBorder);
        card.PointerExited += (_, _) => MotionHelper.SetSimpleCardHover(card, null, false, idleBorder);
        return card;
    }

    private static Border MakeExtIconBadge(string id, string name)
    {
        string key = (id + " " + name).ToLowerInvariant();
        string glyph;
        Windows.UI.Color c1, c2;
        if (key.Contains("editor") || key.Contains("编辑"))
        {
            glyph = "\uE70F";
            c1 = Windows.UI.Color.FromArgb(0x66, 0xB4, 0x90, 0xFF);
            c2 = Windows.UI.Color.FromArgb(0x44, 0xF0, 0x93, 0xFB);
        }
        else if (key.Contains("note") || key.Contains("笔记"))
        {
            glyph = "\uE70B";
            c1 = Windows.UI.Color.FromArgb(0x66, 0x5C, 0xF0, 0xE6);
            c2 = Windows.UI.Color.FromArgb(0x44, 0x66, 0xCC, 0xFF);
        }
        else if (key.Contains("epub") || key.Contains("pdf") || key.Contains("txt") || key.Contains("html") || key.Contains("阅读"))
        {
            glyph = "\uE82D";
            c1 = Windows.UI.Color.FromArgb(0x66, 0x7C, 0xEE, 0xFF);
            c2 = Windows.UI.Color.FromArgb(0x44, 0x6A, 0x9E, 0xFF);
        }
        else
        {
            glyph = "\uEA86";
            c1 = Windows.UI.Color.FromArgb(0x66, 0xFF, 0xC4, 0x78);
            c2 = Windows.UI.Color.FromArgb(0x44, 0xFF, 0x86, 0xA8);
        }
        var bg = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        bg.GradientStops.Add(new GradientStop { Color = c1, Offset = 0 });
        bg.GradientStops.Add(new GradientStop { Color = c2, Offset = 1 });
        return new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(14),
            Background = bg,
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0xD2, 0xF4, 0xFF)),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 14, 0),
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 19,
                Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFA, 0xFD, 0xFF)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private Button MakeExtButton(string text, bool primary = false)
    {
        bool danger = text == "删除";
        var res = RootShell.Resources;
        var button = new Button
        {
            Content = text,
            Background = danger && !primary ? new SolidColorBrush(Windows.UI.Color.FromArgb(72, 255, 92, 148))
                : (Brush)res[primary ? "LyraAccentGradient" : "MetalKey"],
            Foreground = new SolidColorBrush(primary ? Windows.UI.Color.FromArgb(255, 10, 16, 38) : (danger ? Windows.UI.Color.FromArgb(255, 255, 224, 236) : Windows.UI.Color.FromArgb(255, 255, 255, 255))),
            BorderBrush = new SolidColorBrush(danger ? Windows.UI.Color.FromArgb(148, 255, 136, 180) : Windows.UI.Color.FromArgb(104, 164, 242, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 6, 16, 6),
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
        };
        if (primary)
        {
            button.Resources["ButtonBackgroundPointerOver"] = res["AccentButtonBackgroundPointerOver"];
            button.Resources["ButtonBackgroundPressed"] = res["AccentButtonBackgroundPressed"];
            button.Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 10, 16, 38));
            button.Resources["ButtonForegroundPressed"] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 10, 16, 38));
        }
        MotionHelper.AttachButtonSpring(button);
        return button;
    }

    private UIElement BuildInstalledExtCard(ExtensionCatalog.ExtensionInfo ext)
    {
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(new TextBlock { Text = ext.Name + "  v" + ext.Version, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 244, 250, 255)), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        info.Children.Add(new TextBlock { Text = ext.Description, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 142, 166, 186)), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        info.Children.Add(new TextBlock { Text = ext.Enabled ? "已启用" : "已禁用", Foreground = new SolidColorBrush(ext.Enabled ? Windows.UI.Color.FromArgb(255, 110, 231, 160) : Windows.UI.Color.FromArgb(255, 142, 166, 186)), FontSize = 11 });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var open = MakeExtButton("打开", true); open.Click += (_, _) => OpenExtension(ext); buttons.Children.Add(open);
        var toggle = MakeExtButton(ext.Enabled ? "禁用" : "启用"); toggle.Click += (_, _) => { ExtensionCatalog.SetEnabled(ext.Id, !ext.Enabled); RefreshExtensionsPage(); }; buttons.Children.Add(toggle);
        var av = AvailableExtensions.FirstOrDefault(a => string.Equals(a.Id, ext.Id, StringComparison.OrdinalIgnoreCase));
        if (av != null)
        {
            string latest = _extLatest.TryGetValue(ext.Id, out var lv) ? lv : "";
            string updateLine = latest.Length == 0
                ? (_extLatestFailed.Contains(ext.Id) && !_extChecking ? "检查更新失败（网络或 GitHub 暂时不可用），点刷新重试" : "正在检查更新…")
                : (IsNewerVersion(latest, ext.Version) ? "发现新版本 v" + latest : "已是最新版本 v" + latest);
            info.Children.Add(new TextBlock
            {
                Text = updateLine,
                Foreground = new SolidColorBrush(latest.Length > 0 && IsNewerVersion(latest, ext.Version)
                    ? Windows.UI.Color.FromArgb(255, 255, 184, 108)
                    : Windows.UI.Color.FromArgb(255, 127, 153, 174)),
                FontSize = 11,
            });
            bool hasUpdate = latest.Length == 0 || IsNewerVersion(latest, ext.Version);
            if (hasUpdate)
            {
                var upd = MakeExtButton(latest.Length > 0 ? "更新到 v" + latest : "更新");
                upd.Click += async (_, _) => await InstallExtensionAsync(av);
                buttons.Children.Add(upd);
            }
        }
        var del = MakeExtButton("删除"); del.Click += (_, _) => DeleteExtension(ext); buttons.Children.Add(del);

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = MakeExtIconBadge(ext.Id, ext.Name);
        Grid.SetColumn(badge, 0); grid.Children.Add(badge);
        Grid.SetColumn(info, 1); grid.Children.Add(info);
        Grid.SetColumn(buttons, 2); grid.Children.Add(buttons);
        var b = MakeExtCard(); b.Child = grid; return b;
    }

    private UIElement BuildInstalledNativeExtCard(NativeExtensionDescriptor native)
    {
        var m = native.Manifest;
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(new TextBlock
        {
            Text = m.Name + "  v" + m.Version,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 244, 250, 255)),
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        });
        info.Children.Add(new TextBlock
        {
            Text = m.Description,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 142, 166, 186)),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });
        info.Children.Add(new TextBlock
        {
            Text = "原生 DLL 扩展 · 独立窗口",
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 110, 231, 160)),
            FontSize = 11,
        });
        var av = AvailableExtensions.FirstOrDefault(a => string.Equals(a.Id, m.Id, StringComparison.OrdinalIgnoreCase));
        if (av != null)
        {
            string latest = _extLatest.TryGetValue(m.Id, out var lv) ? lv : "";
            string updateLine = latest.Length == 0
                ? (_extLatestFailed.Contains(m.Id) && !_extChecking ? "检查更新失败（网络或 GitHub 暂时不可用），点刷新重试" : "正在检查更新…")
                : (IsNewerVersion(latest, m.Version) ? "发现新版本 v" + latest : "已是最新版本 v" + latest);
            info.Children.Add(new TextBlock
            {
                Text = updateLine,
                Foreground = new SolidColorBrush(latest.Length > 0 && IsNewerVersion(latest, m.Version)
                    ? Windows.UI.Color.FromArgb(255, 255, 184, 108)
                    : Windows.UI.Color.FromArgb(255, 127, 153, 174)),
                FontSize = 11,
            });
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var open = MakeExtButton("打开", true);
        open.Click += (_, _) =>
        {
            if (!NativeExtensionManager.Open(native, out string err))
                ExtStatusText.Text = "打开原生扩展失败：" + err;
        };
        buttons.Children.Add(open);
        if (av != null)
        {
            string latest = _extLatest.TryGetValue(m.Id, out var lv2) ? lv2 : "";
            if (latest.Length == 0 || IsNewerVersion(latest, m.Version))
            {
                var update = MakeExtButton(latest.Length > 0 ? "更新到 v" + latest : "更新");
                update.Click += async (_, _) => await InstallExtensionAsync(av);
                buttons.Children.Add(update);
            }
        }
        var del = MakeExtButton("删除");
        del.Click += (_, _) => DeleteNativeExtension(native);
        buttons.Children.Add(del);

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = MakeExtIconBadge(m.Id, m.Name);
        Grid.SetColumn(badge, 0); grid.Children.Add(badge);
        Grid.SetColumn(info, 1); grid.Children.Add(info);
        Grid.SetColumn(buttons, 2); grid.Children.Add(buttons);
        var card = MakeExtCard(); card.Child = grid; return card;
    }

    private void DeleteNativeExtension(NativeExtensionDescriptor native)
    {
        try
        {
            string dir = Path.Combine(NativeExtensionManager.RootDirectory, native.Manifest.Id);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            _extLatest.Remove(native.Manifest.Id);
            _extCheckDone = false;
            RefreshExtensionTabs();
            RefreshExtensionsPage();
            ExtStatusText.Text = "已删除原生扩展：" + native.Manifest.Name;
        }
        catch (Exception ex)
        {
            ExtStatusText.Text = "删除失败（原生扩展可能正在运行，请先关闭它的窗口）：" + ex.Message;
        }
    }

    private UIElement BuildAvailableExtCard(ExtensionCatalog.AvailableExtensionInfo av)
    {
        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(new TextBlock { Text = av.Name, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 244, 250, 255)), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        info.Children.Add(new TextBlock { Text = av.Description, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 142, 166, 186)), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var btn = MakeExtButton("下载安装", true);
        btn.VerticalAlignment = VerticalAlignment.Center;
        btn.Click += async (_, _) => await InstallExtensionAsync(av);
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badge = MakeExtIconBadge(av.Id, av.Name);
        Grid.SetColumn(badge, 0); grid.Children.Add(badge);
        Grid.SetColumn(info, 1); grid.Children.Add(info);
        Grid.SetColumn(btn, 2); grid.Children.Add(btn);
        var b = MakeExtCard(); b.Child = grid; return b;
    }

    private void OpenExtension(ExtensionCatalog.ExtensionInfo ext)
    {
        try
        {
            if (!ext.Enabled) { ExtStatusText.Text = "扩展已禁用，请先启用"; return; }
            string dir = Path.Combine(ExtensionCatalog.ExtensionsDir, ext.Id);
            if (!Directory.Exists(dir)) { ExtStatusText.Text = "扩展目录不存在"; return; }
            var win = new ExtensionHostWindow(ext.Id, ext.Name, dir, string.IsNullOrWhiteSpace(ext.Entry) ? "index.html" : ext.Entry);
            win.Closed += (_, _) => _extHosts.Remove(win);
            _extHosts.Add(win);
            win.Activate();
        }
        catch (Exception ex) { ExtStatusText.Text = "打开扩展失败：" + ex.Message; }
    }

    private void DeleteExtension(ExtensionCatalog.ExtensionInfo ext)
    {
        try
        {
            string dir = Path.Combine(ExtensionCatalog.ExtensionsDir, ext.Id);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            _extLatest.Remove(ext.Id);
            _extCheckDone = false;
            RefreshExtensionTabs();
            RefreshExtensionsPage();
            ExtStatusText.Text = "已删除扩展：" + ext.Name;
        }
        catch (Exception ex) { ExtStatusText.Text = "删除失败：" + ex.Message; }
    }

    private async Task InstallExtensionAsync(ExtensionCatalog.AvailableExtensionInfo av)
    {
        try
        {
            if (ExtProgress.Visibility == Visibility.Visible) return;
            if (av.RequiresAny.Count > 0)
            {
                var installedOk = ExtensionCatalog.LoadAll()
                    .Where(e => e.Enabled)
                    .Select(e => e.Id)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!av.RequiresAny.Any(id => installedOk.Contains(id)))
                {
                    ExtStatusText.Text = "需要先安装以下任一扩展：" + string.Join(" / ", av.RequiresAny);
                    return;
                }
            }
            ExtProgress.Visibility = Visibility.Visible;
            ExtProgress.Value = 0;
            ExtStatusText.Text = "正在下载 " + av.Name + "…";
            string zip = Path.Combine(Path.GetTempPath(), "lyra_ext_" + av.Id + ".zip");
            using var http = new System.Net.Http.HttpClient();
            http.Timeout = TimeSpan.FromMinutes(10);
            // 原生扩展必须拿到 Release 里的二进制 zip；main 源码包没有 DLL，不能作为兜底。
            string[] urls = av.Native
                ? new[] { $"https://github.com/{av.Repo}/releases/latest/download/{av.Asset}" }
                : new[]
                {
                    $"https://github.com/{av.Repo}/releases/latest/download/{av.Asset}",
                    $"https://github.com/{av.Repo}/archive/refs/heads/main.zip",
                };
            Exception? last = null;
            foreach (var url in urls)
            {
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        using var resp = await http.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
                        if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode);
                        long total = resp.Content.Headers.ContentLength ?? 0;
                        await using var src = await resp.Content.ReadAsStreamAsync();
                        await using var dst = File.Create(zip);
                        byte[] buf = new byte[81920];
                        long done = 0;
                        while (true)
                        {
                            int n = await src.ReadAsync(buf);
                            if (n <= 0) break;
                            await dst.WriteAsync(buf.AsMemory(0, n));
                            done += n;
                            if (total > 0)
                            {
                                ExtProgress.Value = done * 100.0 / total;
                                ExtStatusText.Text = $"正在下载 {av.Name}… {done / 1048576.0:0.0}/{total / 1048576.0:0.0} MB";
                            }
                        }
                        last = null;
                        break;
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        if (attempt < 3) await Task.Delay(700 * attempt);
                    }
                }
                if (last == null) break;
            }
            if (last != null) throw last;

            string tmp = Path.Combine(Path.GetTempPath(), "lyra_ext_" + av.Id + "_unzip");
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
            string? manifest = Directory.GetFiles(tmp, "extension.json", SearchOption.AllDirectories).FirstOrDefault();
            if (manifest == null) throw new Exception("扩展包里没有 extension.json");
            string srcDir = Path.GetDirectoryName(manifest)!;
            if (av.Native)
            {
                var nativeManifest = NativeExtensionManifestReader.TryRead(srcDir)
                    ?? throw new Exception("原生扩展的 extension.json 无效");
                string entryPath = Path.Combine(srcDir, nativeManifest.EntryAssembly);
                if (!File.Exists(entryPath))
                    throw new Exception("原生扩展包缺少入口程序集：" + nativeManifest.EntryAssembly);
            }
            string destRoot = av.Native ? NativeExtensionManager.RootDirectory : ExtensionCatalog.ExtensionsDir;
            string dest = Path.Combine(destRoot, av.Id);
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.CreateDirectory(dest);
            CopyDir(srcDir, dest);
            try { File.Delete(zip); Directory.Delete(tmp, true); } catch { }

            ExtProgress.Value = 100;
            _extLatest.Remove(av.Id);
            _extCheckDone = false;
            RefreshExtensionTabs();
            RefreshExtensionsPage();
            ExtStatusText.Text = $"已安装 {av.Name}，点「打开」启动";
        }
        catch (Exception ex) { ExtStatusText.Text = "安装失败：" + ex.Message; }
        finally { ExtProgress.Visibility = Visibility.Collapsed; }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    // ================= ★ 自动更新 =================
    private bool _updateBusy;
    private async Task AutoCheckUpdatesAsync()
    {
        try { await Task.Delay(5000); } catch { }
        await CheckUpdatesAsync(true);
    }

    private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(false);

    private async Task CheckUpdatesAsync(bool silent)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        try
        {
            var info = await UpdateChecker.CheckAsync();
            if (info == null)
            {
                if (!silent)
                {
                    var ok = new ContentDialog
                    {
                        Title = "检查更新",
                        Content = "当前已是最新版本：v" + UpdateChecker.CurrentVersionText,
                        CloseButtonText = "好",
                        XamlRoot = Content.XamlRoot,
                    };
                    await ok.ShowAsync();
                }
                return;
            }

            string notes = (info.Notes ?? "").Trim();
            if (notes.Length > 700) notes = notes.Substring(0, 700) + "…";
            var dlg = new ContentDialog
            {
                Title = "发现新版本 v" + info.Version.ToString(3),
                Content = "当前版本：v" + UpdateChecker.CurrentVersionText + "\n\n" + notes,
                PrimaryButtonText = "下载并安装",
                CloseButtonText = "以后再说",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Content.XamlRoot,
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            var text = new TextBlock { Text = "准备下载…", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 230, 230, 230)) };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0, Width = 360 };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(text); panel.Children.Add(bar);
            var pd = new ContentDialog
            {
                Title = "正在下载更新",
                Content = panel,
                XamlRoot = Content.XamlRoot,
            };
            var showTask = pd.ShowAsync();
            string path;
            try
            {
                path = await UpdateChecker.DownloadAsync(info.AssetUrl, info.AssetName, pct =>
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        bar.Value = pct;
                        text.Text = $"正在下载 {info.AssetName}：{pct:0.0}%";
                    });
                });
            }
            finally
            {
                try { pd.Hide(); } catch { }
            }
            text.Text = "下载完成，正在启动安装程序…";
            var psi = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
            try { await Task.Delay(500); } catch { }
            Microsoft.UI.Xaml.Application.Current.Exit();
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                try
                {
                    await new ContentDialog
                    {
                        Title = "更新失败",
                        Content = ex.Message,
                        CloseButtonText = "好",
                        XamlRoot = Content.XamlRoot,
                    }.ShowAsync();
                }
                catch { }
            }
        }
        finally { _updateBusy = false; }
    }

    private async void OpenBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.ViewMode = PickerViewMode.Thumbnail;
        foreach (var ext in Exts) picker.FileTypeFilter.Add(ext);
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file != null) ShowVideo(file.Path);
    }

    // ---- B站下载（对齐老版 DownloadPage）----
    // ★ YouTube 播放列表条目（勾选 + 每条单独画质）
    private readonly List<(CheckBox Chk, ComboBox Cmb, string Url, string Title)> _playlistRows = new();
    private string _playlistTitleForDownload = "";
    private int _playlistProbeGen = 0;   // 逐条探测清晰度的代次（重新解析时旧任务作废）
    private async void ParseBtn_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!Backend.Start().StartsWith("ok")) return;
        // ★ 解析用长超时：B 站通常 1~3 秒；YouTube（yt-dlp）首次可能要 30 秒以上
        //   （以前走 30 秒默认超时 → 报 "The request was canceled due to the configured HttpClient.Timeout"）
        try
        {
            ParsePanel.Visibility = Visibility.Collapsed;
            ParseTitle.Text = "正在解析…";
            ParseSub.Text = "B 站通常几秒；YouTube 等站点首次可能需要 30 秒以上（走代理会更慢），请稍候";
            ParsePanel.Visibility = Visibility.Visible;
            if (sender is Button pb) pb.IsEnabled = false;
            JsonElement root;
            try
            {
                root = await Backend.GetLongAsync<JsonElement>("/api/bilibili/parse?url=" + Uri.EscapeDataString(url));
            }
            finally
            {
                if (sender is Button pb2) pb2.IsEnabled = true;
            }
            if (root.ValueKind != JsonValueKind.Object) return;
            // ★ 非 B 站（YouTube 等）：后端走 yt-dlp，返回 error 时直接显示
            if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
            {
                ParseTitle.Text = "解析失败";
                ParseSub.Text = errEl.GetString() ?? "";
                ParsePanel.Visibility = Visibility.Visible;
                return;
            }
            bool isBili = !(root.TryGetProperty("is_bilibili", out var ib) && ib.ValueKind == JsonValueKind.False);
            bool isPlaylistRoot = root.TryGetProperty("is_playlist", out var ipRoot) && ipRoot.ValueKind == JsonValueKind.True;
            string playlistTitle = GetStr(root, "playlist_title");
            int playlistCount = GetInt(root, "playlist_count");
            string title = GetStr(root, "title");
            string uploader = GetStr(root, "uploader");
            double durSec = GetDouble(root, "duration");
            ParseTitle.Text = string.IsNullOrEmpty(title) ? url : title;
            ParseSub.Text = (!isBili && isPlaylistRoot)
                ? ((string.IsNullOrEmpty(uploader) ? "" : "频道：" + uploader + " ｜ ") + "播放列表：共 " + playlistCount + " 个视频（可勾选其中任意几个，每条还能单独选画质）")
                : ((isBili ? "UP主：" : "频道：") + (string.IsNullOrEmpty(uploader) ? "未知" : uploader) + " ｜ 时长：" + Math.Round(durSec / 60) + " 分钟" + (isBili ? "" : " ｜ YouTube / 其它站点（通用 yt-dlp 通道）"));

            bool already = root.TryGetProperty("already_downloaded", out var ad) && ad.GetBoolean();
            ParseDlHint.Visibility = already ? Visibility.Visible : Visibility.Collapsed;
            if (already)
            {
                // ★ 按画质提示：下过 720P 仍可以下 4K，别让用户以为不能再下别的画质
                var have = new List<string>();
                if (root.TryGetProperty("downloaded_qualities", out var dq) && dq.ValueKind == JsonValueKind.Array)
                    foreach (var q in dq.EnumerateArray()) { string s = q.GetString() ?? ""; if (s.Length > 0) have.Add(s); }
                ParseDlHint.Text = have.Count > 0
                    ? "已在库：" + string.Join("、", have) + "（可选其他画质继续下载）"
                    : "已在库（可选其他画质继续下载）";
            }

            var formats = new List<FmtItem>();
            if (root.TryGetProperty("formats", out var fmts))
                foreach (var f in fmts.EnumerateArray())
                {
                    bool dl = f.TryGetProperty("downloaded", out var dw) && dw.GetBoolean();
                    formats.Add(new FmtItem
                    {
                        Label = isBili
                            ? (GetStr(f, "note") + " " + GetStr(f, "height") + "P" + (dl ? "（已下载）" : ""))
                            : (GetStr(f, "note") + (GetStr(f, "height").Length > 0 && GetStr(f, "height") != "0" ? "（yt-dlp）" : "")),
                        Qn = isBili ? GetInt(f, "format_id") : 0,
                        FormatSel = isBili ? "" : GetStr(f, "format_id"),
                    });
                }
            if (formats.Count == 0) formats.Add(new FmtItem { Label = "自动", Qn = 120 });
            FormatCombo.ItemsSource = formats; FormatCombo.SelectedIndex = 0;
            // 记下解析出的画质档位与 qn（format_id 是字符串数字，曾因只认 Number 被读成 0 → 下错档）
            VideoWindow.DmLog("[解析] 画质档位: " + string.Join(" / ", formats.Select(f => f.Label + "#" + f.Qn)));

            bool multi = root.TryGetProperty("pages", out var pages) && pages.GetArrayLength() > 1;
            PageRow.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
            if (multi)
            {
                var pis = new List<PageItem>(); int i = 1;
                foreach (var pg in pages.EnumerateArray()) { pis.Add(new PageItem { Label = "P" + (GetInt(pg, "page") != 0 ? GetInt(pg, "page") : i) + " " + GetStr(pg, "part"), Page = GetInt(pg, "page") != 0 ? GetInt(pg, "page") : i }); i++; }
                PageCombo.ItemsSource = pis; PageCombo.SelectedIndex = 0;
            }

            // ★ B 站多P：合集按钮（在分P行里，PageRow 显示时才可见）
            CollectionBtn.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
            // ★ YouTube 播放列表：显示条目列表（勾选 + 每条单独画质）；单个视频则隐藏
            bool showPlaylistPanel = !isBili && isPlaylistRoot;
            PlaylistPanel.Visibility = showPlaylistPanel ? Visibility.Visible : Visibility.Collapsed;
            if (showPlaylistPanel)
                BuildPlaylistRows(root, formats, playlistTitle);
            else
            {
                _playlistRows.Clear();
                PlaylistItemsHost.Children.Clear();
            }

            bool hires = root.TryGetProperty("hires_available", out var ha) && ha.GetBoolean();
            HiresCheck.Visibility = hires ? Visibility.Visible : Visibility.Collapsed;
            ParsePanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { ParseSub.Text = "解析失败：" + ex.Message; ParsePanel.Visibility = Visibility.Visible; }
    }

    private async void DownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!Backend.Start().StartsWith("ok")) return;
        var sel = FormatCombo.SelectedItem as FmtItem;
        int qn = sel?.Qn ?? 120;
        int page = (PageCombo.SelectedItem as PageItem)?.Page ?? 0;
        bool hires = HiresCheck.IsChecked == true;
        string formatSel = sel?.FormatSel ?? "";
        // 记下这次真正提交的画质参数（qn 曾经因为 format_id 是字符串而被读成 0 → 每次都下最高档，很难查）
        VideoWindow.DmLog($"[下载] 提交 qn={qn}（{sel?.Label ?? "?"}） page={page} hi_res={hires} format_sel={formatSel}");
        try { await Backend.SubmitDownloadAsync(url, qn, page, hires, formatSel); } catch { }
        await RefreshTasksAsync();
    }

    // ================= ★ YouTube 播放列表：条目列表（勾选 + 每条画质）=================
    private void BuildPlaylistRows(System.Text.Json.JsonElement root, List<FmtItem> formats, string plTitle)
    {
        try
        {
            _playlistRows.Clear();
            PlaylistItemsHost.Children.Clear();
            _playlistTitleForDownload = string.IsNullOrEmpty(plTitle) ? "YouTube 合集" : plTitle;
            // ★ 默认选中"最佳画质（自动）"：避免探测失败/风控回退（只拿到 360P 列表）时默认下低画质
            int defaultIdx = formats.FindIndex(f => f.Label.Contains("最佳")) ;
            if (defaultIdx < 0) defaultIdx = FormatCombo.SelectedIndex >= 0 ? FormatCombo.SelectedIndex : 0;
            var fgMain = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 232, 238, 245));
            var fgSub = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 178, 186, 196));
            int i = 1;
            if (root.TryGetProperty("playlist_entries", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var e in arr.EnumerateArray())
                {
                    string t = GetStr(e, "title"); if (t.Length == 0) t = "第 " + i + " 个视频";
                    string u = GetStr(e, "url"); if (u.Length == 0) continue;
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var chk = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
                    var titleTb = new TextBlock { Text = i + ". " + t, Foreground = fgMain, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, Margin = new Thickness(0, 0, 8, 0) };
                    var cmb = new ComboBox
                    {
                        Width = 132, MinHeight = 30, FontSize = 12,
                        ItemsSource = formats, DisplayMemberPath = "Label",
                        SelectedIndex = (defaultIdx >= 0 && defaultIdx < formats.Count) ? defaultIdx : 0,
                        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 26, 29, 34)),
                    };
                    Grid.SetColumn(titleTb, 1);
                    Grid.SetColumn(cmb, 2);
                    row.Children.Add(chk); row.Children.Add(titleTb); row.Children.Add(cmb);
                    PlaylistItemsHost.Children.Add(row);
                    _playlistRows.Add((chk, cmb, u, t));
                    chk.Checked += (_, _) => { try { UpdatePlaylistSelText(); } catch { } };
                    chk.Unchecked += (_, _) => { try { UpdatePlaylistSelText(); } catch { } };
                    i++;
                }
            }
            PlaylistHint.Text = string.IsNullOrEmpty(plTitle)
                ? "播放列表（勾选要下载的视频；每条都能单独选画质）"
                : "播放列表：" + plTitle + "（勾选要下载的视频；每条都能单独选画质）";
            UpdatePlaylistSelText();
            // ★ 逐条读取每一集自己的真实清晰度（列表里各集画质不一样，不能用第一条代表全部）
            int gen = ++_playlistProbeGen;
            _ = ProbePlaylistQualitiesAsync(gen);
        }
        catch (Exception ex) { ParseSub.Text = "播放列表条目生成失败：" + ex.Message; }
    }

    /// <summary>逐条调用解析接口，把每一集的画质下拉换成该集真实可用的清晰度（如第1集4K、第2集1080P）。</summary>
    private async Task ProbePlaylistQualitiesAsync(int gen)
    {
        try
        {
            int total = _playlistRows.Count;
            if (total == 0) return;
            for (int i = 0; i < total; i++)
            {
                if (gen != _playlistProbeGen) return;   // 重新解析了 → 旧任务作废
                var row = _playlistRows[i];
                try
                {
                    string prevLabel = (row.Cmb.SelectedItem as FmtItem)?.Label ?? "";
                    var root = await Backend.GetLongAsync<JsonElement>("/api/bilibili/parse?url=" + Uri.EscapeDataString(row.Url));
                    if (gen != _playlistProbeGen) return;
                    if (!(root.TryGetProperty("formats", out var fmts) && fmts.ValueKind == JsonValueKind.Array)) continue;
                    var items = new List<FmtItem>();
                    foreach (var f in fmts.EnumerateArray())
                    {
                        string note = GetStr(f, "note");
                        string fid = GetStr(f, "format_id");
                        if (string.IsNullOrEmpty(fid)) continue;
                        items.Add(new FmtItem { Label = note + (note.Contains("自动") ? "" : "（yt-dlp）"), Qn = 0, FormatSel = fid });
                    }
                    if (items.Count == 0) continue;
                    int sel = Math.Max(0, items.FindIndex(x => x.Label.StartsWith(prevLabel.Split('（')[0])));
                    if (sel < 0) sel = 0;
                    row.Cmb.ItemsSource = items;
                    row.Cmb.SelectedIndex = sel;
                    string maxNote = items.Count > 0 ? items[0].Label : "";
                    VideoWindow.DmLog($"[播放列表] 第 {i + 1}/{total} 集清晰度: " + string.Join(" / ", items.Select(x => x.Label)));
                    await Task.Delay(60);
                }
                catch (Exception ex)
                {
                    VideoWindow.DmLog($"[播放列表] 第 {i + 1} 集清晰度读取失败: " + ex.Message);
                }
                if (gen == _playlistProbeGen)
                    PlaylistHint.Text = $"正在读取每集实际清晰度… {i + 1}/{total}（每条下拉会按该集真实可用画质刷新）";
            }
            if (gen == _playlistProbeGen)
            {
                PlaylistHint.Text = (_playlistTitleForDownload.Length > 0 ? "播放列表：" + _playlistTitleForDownload : "播放列表")
                    + "（每条画质已按该集实际可用清晰度刷新）";
                UpdatePlaylistSelText();
            }
        }
        catch { }
    }

    private void UpdatePlaylistSelText()
    {
        try
        {
            int n = _playlistRows.Count(r => r.Chk.IsChecked == true);
            PlaylistSelText.Text = $"已选 {n} / {_playlistRows.Count} 个";
            PlaylistDownloadBtn.Content = n > 0 ? $"⬇ 下载选中的 {n} 个视频" : "⬇ 下载选中的视频";
        }
        catch { }
    }

    private void PlaylistSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _playlistRows) r.Chk.IsChecked = true;
        UpdatePlaylistSelText();
    }

    private void PlaylistSelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _playlistRows) r.Chk.IsChecked = false;
        UpdatePlaylistSelText();
    }

    private async void PlaylistDownload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var items = new List<Dictionary<string, string>>();
            foreach (var r in _playlistRows)
            {
                if (r.Chk.IsChecked != true) continue;
                var fmt = (r.Cmb.SelectedItem as FmtItem)?.FormatSel ?? "";
                items.Add(new Dictionary<string, string>
                {
                    ["url"] = r.Url,
                    ["title"] = r.Title,
                    ["format_sel"] = fmt,
                });
            }
            if (items.Count == 0) { PlaylistHint.Text = "⚠ 请先勾选至少一个视频"; return; }
            if (!Backend.Start().StartsWith("ok")) return;
            string json = System.Text.Json.JsonSerializer.Serialize(items);
            VideoWindow.DmLog($"[播放列表] 提交 {items.Count} 个视频（每条单独画质）");
            try { await Backend.SubmitPlaylistItemsAsync(json, _playlistTitleForDownload); } catch { }
            await RefreshTasksAsync();
            PlaylistHint.Text = $"已提交 {items.Count} 个视频下载（进度见下方任务列表；下载完成后出现在「合集」页）";
        }
        catch (Exception ex) { PlaylistHint.Text = "提交失败：" + ex.Message; }
    }
    private async void CollectionBtn_Click(object sender, RoutedEventArgs e)
    {
        string url = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!Backend.Start().StartsWith("ok")) return;
        var sel = FormatCombo.SelectedItem as FmtItem;
        int qn = sel?.Qn ?? 120;
        bool hires = HiresCheck.IsChecked == true;
        string formatSel = sel?.FormatSel ?? "";
        // ★ 非 B 站播放列表：formatSel 是 yt-dlp 的格式串；B 站仍用 qn
        try { await Backend.SubmitCollectionAsync(url, qn, hires, formatSel); } catch { }
        await RefreshTasksAsync();
    }

    // ★ 打开下载文件夹：问后端实际使用的目录（安装版=安装目录\data\downloads，开发版=项目\data\downloads）
    // ================= ★ YouTube 登录 Cookie（WebView2 登录窗口）=================
    private void YtCookieLogin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var w = new YouTubeLoginWindow();
            w.Closed += async (_, _) =>
            {
                try
                {
                    YtCookieStatus.Text = w.Saved
                        ? (w.LoggedIn ? "✓ YouTube Cookie 已保存，且校验已登录（解析/下载会自动带上）"
                                      : "⚠ Cookie 已保存但 YouTube 未登录 —— 再点一次红色按钮，登录后等窗口提示成功")
                        : "YouTube Cookie：未设置（登录窗口没抓到 YouTube 登录态）";
                    await RefreshYtCookieStatusAsync();
                }
                catch { }
            };
            w.Activate();
            YtCookieStatus.Text = "已打开登录窗口：登录 Google 账号后会自动抓取 Cookie";
        }
        catch (Exception ex) { YtCookieStatus.Text = "打开登录窗口失败：" + ex.Message; }
    }

    private async void YtCookieClear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await Backend.SaveYtCookieAsync("");
            YtCookieStatus.Text = "已清除 YouTube Cookie（回到免登录模式，可能遇到风控）";
        }
        catch (Exception ex) { YtCookieStatus.Text = "清除失败：" + ex.Message; }
    }

    private async Task RefreshYtCookieStatusAsync()
    {
        try
        {
            string resp = await Backend.YtCookieStatusAsync();
            var d = System.Text.Json.JsonDocument.Parse(resp).RootElement;
            bool has = d.TryGetProperty("has_cookie", out var hc) && hc.ValueKind == System.Text.Json.JsonValueKind.True;
            int cnt = d.TryGetProperty("count", out var le) && le.ValueKind == System.Text.Json.JsonValueKind.Number ? le.GetInt32() : 0;
            bool loggedIn = d.TryGetProperty("logged_in", out var li) && li.ValueKind == System.Text.Json.JsonValueKind.True;
            if (!has) YtCookieStatus.Text = "YouTube Cookie：未设置（YouTube 风控时会要求登录）";
            else if (loggedIn) YtCookieStatus.Text = $"✓ YouTube Cookie：已设置且**已登录**（{cnt} 条，解析/下载会自动带上）";
            else YtCookieStatus.Text = $"⚠ YouTube Cookie：已设置但**未登录**（{cnt} 条）—— 点红色按钮重新登录一次";
        }
        catch { }
    }
    private async void OpenDownloadDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = "";
            try
            {
                string resp = await Backend.PathsAsync();
                var d = JsonDocument.Parse(resp).RootElement;
                if (d.TryGetProperty("download_dir", out var dd) && dd.ValueKind == JsonValueKind.String)
                    dir = dd.GetString() ?? "";
            }
            catch { }
            if (dir.Length == 0)
            {
                // 后端没起来：用 exe 同级的 data\downloads
                dir = System.IO.Path.Combine(AppContext.BaseDirectory, "data", "downloads");
            }
            if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + dir + "\"",
                UseShellExecute = true,
            });
            VideoWindow.DmLog("下载: 打开下载文件夹 " + dir);
        }
        catch (Exception ex) { VideoWindow.DmLog("下载: 打开下载文件夹失败 " + ex.Message); }
    }
    private async void RefreshDl_Click(object sender, RoutedEventArgs e) => await RefreshTasksAsync();
    private async void ClearDl_Click(object sender, RoutedEventArgs e) { try { await Backend.ClearTasksAsync(); } catch { } await RefreshTasksAsync(); }
    private async void CancelTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadTaskVm vm || vm.Id <= 0) return;
        try
        {
            await Backend.CancelTaskAsync(vm.Id);   // POST /api/download/tasks/{id}/cancel
            System.Diagnostics.Debug.WriteLine($"[Dl] cancel task {vm.Id}");
        }
        catch (System.Exception ex) { System.Diagnostics.Debug.WriteLine($"[Dl] cancel fail: {ex.Message}"); }
        await RefreshTasksAsync();
    }

    // ★ 失败任务一键重试（A2-9）：不需要后端新接口 —— 手里就有该任务的 URL，直接 POST /api/download/submit 重新排队。
    //   后端会顺带做重复检测，返回三种 status；同时兼容旧的"只返回 task_id"格式。
    //   点了立刻禁用按钮（防连点），失败才恢复可点；结果用行内小字告诉用户（已排队 / 已在队列 / 已在本地）。
    private async void RetryTask_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not DownloadTaskVm vm || vm.Id <= 0) return;
        if (!vm.RetryEnabled) return;                                  // ★ 防连点
        if (string.IsNullOrWhiteSpace(vm.Url)) { vm.RetryHint = "该任务没有链接，无法重试"; return; }
        vm.RetryEnabled = false;
        vm.RetryHint = "正在重新提交…";
        try
        {
            string resp = await Backend.SubmitDownloadAsync(vm.Url);   // POST /api/download/submit
            var d = JsonDocument.Parse(resp).RootElement;
            string st = GetStr(d, "status");
            string note = GetStr(d, "note");                           // ★ 实测：已在本地时后端给的是 note（人话说明），不是 status=duplicate
            int tid = GetInt(d, "task_id");
            if (!string.IsNullOrEmpty(note))
                vm.RetryHint = (tid > 0 ? $"#{tid}：" : "") + note;     // 后端给了说明就直接说（如"同一分P已有本地文件…"）
            else
                vm.RetryHint = st switch
                {
                    "queued_already" => tid > 0 ? $"该任务已在队列中（#{tid}）" : "该任务已在队列中",
                    "duplicate"      => "这个视频已经在本地了（未重复下载）",
                    "submitted"      => tid > 0 ? $"已重新排队（#{tid}）" : "已重新排队",
                    _                => tid > 0 ? $"已重新提交（#{tid}）" : "已重新提交",   // ★ 兼容旧返回：只有 task_id
                };
            System.Diagnostics.Debug.WriteLine($"[Dl] retry task {vm.Id} url={vm.Url} → status={st} task_id={tid} note={note}");
        }
        catch (Exception ex)
        {
            vm.RetryHint = "重试失败：" + ex.Message;
            vm.RetryEnabled = true;                                    // 只有失败才允许再点
        }
        await RefreshTasksAsync();                                     // 立刻刷一次，让新任务/状态尽快出现
    }

    // ★ 保存手动粘贴的 Cookie
    private async void CookieSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string text = (CookieInput.Text ?? "").Trim();
            if (text.Length == 0) { CookieMsg.Text = "请先把 Cookie 粘贴到上面的输入框（或点「从剪贴板粘贴」）"; return; }
            CookieMsg.Text = "正在保存…";
            string resp = await Backend.SaveCookieAsync(text);
            bool ok = false; string err = "";
            try
            {
                var d = JsonDocument.Parse(resp).RootElement;
                ok = d.TryGetProperty("has_cookie", out var hc) && hc.ValueKind == JsonValueKind.True;
                if (d.TryGetProperty("error", out var er)) err = er.ToString();
            }
            catch { }
            CookieMsg.Text = ok ? "✓ Cookie 已保存（登录状态见右侧）" : ("保存失败：" + (err.Length > 0 ? err : resp));
            await LoadCookieStatusAsync();
        }
        catch (Exception ex) { CookieMsg.Text = "保存失败：" + ex.Message; }
    }

    // ★ 从剪贴板粘贴到输入框
    private async void CookiePaste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dp = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
            if (!dp.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
            {
                CookieMsg.Text = "剪贴板里没有文本（先在浏览器里复制 Cookie）";
                return;
            }
            string text = await dp.GetTextAsync();
            CookieInput.Text = (text ?? "").Trim();
            CookieMsg.Text = text != null && text.Length > 0 ? $"已粘贴 {text.Length} 个字符，点「保存 Cookie」生效" : "剪贴板是空的";
        }
        catch (Exception ex) { CookieMsg.Text = "读取剪贴板失败：" + ex.Message; }
    }

    // ★ 清空 Cookie
    private async void CookieClear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CookieInput.Text = "";
            string resp = await Backend.SaveCookieAsync("");
            CookieMsg.Text = "已清空 Cookie（回到 480p）";
            await LoadCookieStatusAsync();
        }
        catch (Exception ex) { CookieMsg.Text = "清空失败：" + ex.Message; }
    }

    // ★ 自动获取 Cookie：用系统自带 WebView2 弹登录窗口，登录后自动抓取并保存
    private void CookieImport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var w = new BiliLoginWindow();
            w.Closed += async (_, _) =>
            {
                try
                {
                    CookieMsg.Text = w.Saved
                        ? "✓ 已自动获取并保存 B 站 Cookie"
                        : "未获取到 Cookie —— 可改用「从剪贴板粘贴」（F12 里复制 SESSDATA），或点「怎么获取？」看步骤";
                    await LoadCookieStatusAsync();
                }
                catch { }
            };
            w.Activate();
            CookieMsg.Text = "已打开登录窗口：在里面登录 B 站，登录成功后会自动抓取并保存 Cookie";
        }
        catch (Exception ex)
        {
            CookieMsg.Text = "打开登录窗口失败：" + ex.Message + "（可改用「从剪贴板粘贴」手动导入）";
        }
    }

    // ★ 教程弹窗（手动获取 Cookie 的步骤）
    private async void CookieHowTo_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ContentDialog
        {
            Title = "怎么获取 B 站 Cookie",
            Content = "方式一（推荐）：点「🔑 自动获取 Cookie」→ 在弹出的窗口里登录 B 站 → 自动保存\n\n" +
                      "方式二（手动）：\n" +
                      "1) 浏览器打开 bilibili.com 并登录\n" +
                      "2) 按 F12 → 选 Application（应用）→ 左侧 Cookies → https://www.bilibili.com\n" +
                      "3) 找到 SESSDATA，双击 Value 全选复制\n" +
                      "   （下 4K 需要再复制 bili_jct、DedeUserID、buvid3）\n" +
                      "4) 回到这里粘贴到输入框 → 点「💾 保存 Cookie」\n\n" +
                      "★ 也可以直接复制整条 Cookie 串粘贴进来\n" +
                      "★ 至少要有 SESSDATA 才能解锁 1080p",
            CloseButtonText = "知道了",
            XamlRoot = this.Content.XamlRoot,
        };
        await dlg.ShowAsync();
    }

    private async void CookieImportAutoUnused_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CookieMsg.Text = "正在尝试从浏览器自动导入…";
            var r = await Backend.ImportCookieAsync();
            // ★ 必须检查 ok 字段，否则会假成功
            bool ok = false; string err = "";
            int savedLen = 0;
            try
            {
                var d = JsonDocument.Parse(r).RootElement;
                ok = d.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
                if (d.TryGetProperty("error", out var er)) err = er.ToString();
                if (d.TryGetProperty("cookie", out var ck) && ck.ValueKind == JsonValueKind.String) savedLen = (ck.GetString() ?? "").Length;
            }
            catch { }
            if (ok)
            {
                CookieMsg.Text = "✓ 自动导入成功";
            }
            else
            {
                CookieMsg.Text = "自动导入不可用：" + (err.Length > 0 ? err : r) + " → 请改用上面的输入框手动粘贴 + 「保存 Cookie」";
            }
            await LoadCookieStatusAsync();
        }
        catch (Exception ex) { CookieMsg.Text = "导入失败：" + ex.Message + "（可改用手动粘贴）"; }
    }

    private async Task LoadCookieStatusAsync()
    {
        try
        {
            var s = await Backend.CookieStatusAsync();
            var d = JsonDocument.Parse(s).RootElement;
            bool has = d.TryGetProperty("has_cookie", out var hc) && hc.GetBoolean();
            bool login = d.TryGetProperty("is_login", out var li) && li.GetBoolean();
            bool vip = d.TryGetProperty("is_vip", out var iv) && iv.GetBoolean();
            string uname = d.TryGetProperty("uname", out var un) && un.ValueKind == JsonValueKind.String ? un.GetString() ?? "" : "";
            CookieStatus.Text = has ? (login ? (vip ? $"已登录：{uname}（大会员 ✓ 可下4K）" : $"已登录：{uname}（可下1080p）") : "已设置但登录无效（Cookie 过期）") : "未设置（当前 480p）";
            CookieStatus.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(has ? (login ? 132 : 255) : 206), (byte)(has ? (login ? 255 : 148) : 230), (byte)(has ? (login ? 204 : 180) : 255)));
        }
        catch { }
    }

    private bool _pollingTasks;

    // 轮询后端下载任务，刷新列表（防重入）
    private async Task RefreshTasksAsync()
    {
        if (_pollingTasks || !Backend.IsRunning) return;
        _pollingTasks = true;
        try
        {
            if (Backend.IsRunning)
            {
            try
            {
                var root = await Backend.TasksAsync();
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("tasks", out var tasks))
                {
                    bool newDone = false;
                    var seen = new HashSet<int>();
                    DateTime now = DateTime.Now;
                    foreach (var t in tasks.EnumerateArray())
                    {
                        int id = GetInt(t, "id");
                        string st = GetStr(t, "status");
                        seen.Add(id);
                        if (st == "done")
                        {
                            // 首次轮询只登记已完成 id（避免启动即重载）；以后出现"新完成"才刷新首页
                            if (_tasksSeeded) { if (_seenDoneTasks.Add(id)) newDone = true; }
                            else _seenDoneTasks.Add(id);
                        }
                        var vm = _dlTasks.FirstOrDefault(x => x.Id == id);
                        if (vm != null)
                        {
                            // ★ 状态变了 → 允许再点重试（防连点只在"同一次失败"期间生效）
                            if (vm.RawStatus != st) vm.RetryEnabled = true;
                            vm.RawStatus = st;
                            vm.Status = StatusText(st);
                            vm.Progress = GetDouble(t, "progress");
                            vm.Error = GetStr(t, "error");     // 下载器报的错（如"未达所选画质"）
                            vm.Reason = GetStr(t, "reason");   // ★ 系统判定的原因（如"进程中断（超过 10 分钟无进度更新）"）——不覆盖 error
                        }
                        else
                        {
                            _dlTasks.Add(new DownloadTaskVm
                            {
                                Id = id,
                                Url = GetStr(t, "url"),
                                Title = GetStr(t, "title"),
                                RawStatus = st,
                                Status = StatusText(st),
                                Progress = GetDouble(t, "progress"),
                                Error = GetStr(t, "error"),
                                Reason = GetStr(t, "reason"),
                            });
                        }
                    }
                    // 移除后端已不存在的任务
                    foreach (var rm in _dlTasks.Where(x => !seen.Contains(x.Id)).ToList()) _dlTasks.Remove(rm);
                    _tasksSeeded = true;
                    // ★ 下载中心：任务计数 + 空列表提示
                    try
                    {
                        int done = _dlTasks.Count(x => x.RawStatus == "done");
                        int running = _dlTasks.Count(x => x.RawStatus == "running" || x.RawStatus == "pending" || x.RawStatus == "queued");
                        DlTasksCountText.Text = _dlTasks.Count == 0 ? "" : $"( {_dlTasks.Count} 个 · 已完成 {done} · 进行中 {running} )";
                        DlEmptyHint.Visibility = _dlTasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    }
                    catch { }
                    if (newDone)
                    {
                        // ★ 立刻刷一次；再延迟 1.5 秒补一次兜底 ——
                        //   后端"任务标完成"与"视频入库"之间哪怕只差几毫秒，也只刷一次就永远刷不到了。
                        LoadVideosAsync();
                        _ = Task.Delay(1500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
                        {
                            LoadVideosAsync();
                            LoadPlaylistsAsync();
                        }));
                    }
                }
            }
            catch { }
        }
        }
        finally { _pollingTasks = false; }
    }

    private static string FormatDur(int ms)
    {
        if (ms <= 0) return "";
        long s = Math.Max(0, ms / 1000);
        return $"{s / 60:D2}:{s % 60:D2}";
    }

    private static string StatusText(string st)
        => st switch { "done" => "已完成", "running" => "下载中", "failed" => "失败", "cancelled" => "已取消", _ => "等待中" };

    private static double GetDouble(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static string GetStr(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number)
            return v.TryGetInt32(out int n) ? n : (int)v.GetDouble();
        // ★ 2026-10-14 关键修复：后端有些字段是**字符串数字**（如 formats[].format_id = "125"）。
        //   以前只认 Number → 画质选择被读成 0 → 后端按"未指定"处理、永远选最高那路（杜比视界），
        //   于是"选 480P 却下成杜比视界""选什么都没用"。这里补上字符串数字的解析。
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int s)) return s;
        return 0;
    }

    private Microsoft.UI.Xaml.XamlRoot RootXamlRoot => ((FrameworkElement)Content).XamlRoot;
}

public class PlaylistVm
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Count { get; set; }
    public string CountText => Count + "个视频";
}

public class CollItemVm : System.ComponentModel.INotifyPropertyChanged
{
    public string Title { get; set; } = "";
    public string UpName { get; set; } = "";
    private string _pos = "";
    // ★ P几：拖拽排序后要就地更新，所以带属性通知（否则界面上的 P 号不会刷新）
    public string Pos { get => _pos; set { _pos = value; OnPC(nameof(Pos)); } }
    public string LocalPath { get; set; } = "";
    public int VideoId { get; set; }
    // ★ 与首页同款卡片所需的展示字段
    public ImageSource? Cover { get; set; }
    public Visibility PlaceholderVisibility => Cover == null ? Visibility.Visible : Visibility.Collapsed;
    public string DurationText { get; set; } = "";
    public string QualityText { get; set; } = "";
    public Brush ThumbBrush { get; set; } = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 42, 42, 42));

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnPC(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}

// 下载任务（列表显示用；支持属性通知，进度就地更新不闪烁）
public class DownloadTaskVm : System.ComponentModel.INotifyPropertyChanged
{
    // 静态缓存画刷：避免 1.5s 轮询反复分配 COM 画刷
    private static readonly SolidColorBrush DoneFg  = new(Windows.UI.Color.FromArgb(255, 0x7A, 0xFF, 0xC4));
    private static readonly SolidColorBrush FailFg  = new(Windows.UI.Color.FromArgb(255, 0xFF, 0x8C, 0xB4));
    private static readonly SolidColorBrush RunFg   = new(Windows.UI.Color.FromArgb(255, 0x7A, 0xF8, 0xFF));
    private static readonly SolidColorBrush IdleFg  = new(Windows.UI.Color.FromArgb(255, 0xB8, 0xCE, 0xEC));
    private static readonly SolidColorBrush DoneBg  = new(Windows.UI.Color.FromArgb(0x48, 0x1E, 0x6A, 0x4E));
    private static readonly SolidColorBrush FailBg  = new(Windows.UI.Color.FromArgb(0x48, 0x78, 0x1E, 0x3C));
    private static readonly SolidColorBrush RunBg   = new(Windows.UI.Color.FromArgb(0x48, 0x1C, 0x56, 0x8A));
    private static readonly SolidColorBrush IdleBg  = new(Windows.UI.Color.FromArgb(0x38, 0x26, 0x38, 0x62));
    private static readonly SolidColorBrush RunProg = new(Windows.UI.Color.FromArgb(255, 0x7A, 0xF8, 0xFF));

    public int Id { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";   // 视频名（合集分P则为"视频名（分P名）"）
    public string DisplayTitle => string.IsNullOrEmpty(Title) ? Url : Title;   // 无标题回退显示链接
    // ★ 后端原始状态（failed/running/done/cancelled…）：相等则跳过通知，零无效重绘
    private string _rawStatus = "";
    public string RawStatus
    {
        get => _rawStatus;
        set
        {
            string nv = value ?? "";
            if (_rawStatus == nv) return;
            _rawStatus = nv;
            OnPC(nameof(RawStatus)); OnPC(nameof(CancelVisibility)); OnPC(nameof(RetryVisibility));
            OnPC(nameof(FailureVisibility)); OnPC(nameof(StatusColor)); OnPC(nameof(StatusBg)); OnPC(nameof(ProgressColor));
        }
    }
    private string _status = "";
    public string Status
    {
        get => _status;
        set
        {
            string nv = value ?? "";
            if (_status == nv) return;
            _status = nv;
            OnPC(nameof(Status)); OnPC(nameof(CancelVisibility));
        }
    }
    public Brush StatusColor => _rawStatus switch { "done" => DoneFg, "failed" => FailFg, "running" => RunFg, _ => IdleFg };
    public Brush StatusBg => _rawStatus switch { "done" => DoneBg, "failed" => FailBg, "running" => RunBg, _ => IdleBg };
    public Brush ProgressColor => _rawStatus switch { "done" => DoneFg, "failed" => FailFg, _ => RunProg };
    private double _progress;
    public double Progress
    {
        get => _progress;
        set
        {
            if (Math.Abs(_progress - value) < 0.05) return;
            _progress = value;
            OnPC(nameof(Progress)); OnPC(nameof(ProgressText));
        }
    }
    public string ProgressText => Math.Round(Progress) + "%";
    private string _error = "";
    public string Error
    {
        get => _error;
        set
        {
            string nv = value ?? "";
            if (_error == nv) return;
            _error = nv;
            OnPC(nameof(Error)); OnPC(nameof(FailureText));
        }
    }
    private string _reason = "";
    public string Reason
    {
        get => _reason;
        set
        {
            string nv = value ?? "";
            if (_reason == nv) return;
            _reason = nv;
            OnPC(nameof(Reason)); OnPC(nameof(FailureText));
        }
    }
    public string FailureText => !string.IsNullOrEmpty(_error) ? _error : _reason;
    // "取消"按钮仅在可取消状态显示（下载中/等待中/失败）
    public Visibility CancelVisibility => (Status == "下载中" || Status == "等待中" || Status == "失败") ? Visibility.Visible : Visibility.Collapsed;
    // ★ "重试"按钮只给失败任务（文字按钮）；点了立刻禁用防连点
    public Visibility RetryVisibility => _rawStatus == "failed" ? Visibility.Visible : Visibility.Collapsed;
    // ★ 失败原因只在"失败"时显示（以前已取消的任务下面也会再显示一行"已取消"，和状态标签重复）
    public Visibility FailureVisibility => _rawStatus == "failed" ? Visibility.Visible : Visibility.Collapsed;
    private bool _retryBusy;
    public bool RetryEnabled { get => !_retryBusy; set { _retryBusy = !value; OnPC(nameof(RetryEnabled)); } }
    private string _retryHint = "";
    public string RetryHint { get => _retryHint; set { _retryHint = value ?? ""; OnPC(nameof(RetryHint)); OnPC(nameof(RetryHintVisibility)); } }
    public Visibility RetryHintVisibility => string.IsNullOrEmpty(_retryHint) ? Visibility.Collapsed : Visibility.Visible;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void OnPC(string n) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
}

public class FmtItem { public string Label { get; set; } = ""; public int Qn { get; set; } public string FormatSel { get; set; } = ""; }
public class PageItem { public string Label { get; set; } = ""; public int Page { get; set; } }
