using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage.Pickers;

namespace WinUIGui
{
    /// <summary>
    /// 一个扩展贡献的书库 Tab。构造时只吃 ExtensionDefinition（清单数据），
    /// 不包含任何 EPUB/PDF/TXT 专属分支，新增读者扩展不需要再改 C#。
    /// </summary>
    public sealed partial class ExtensionTabView : UserControl
    {
        private readonly ExtensionDefinition _def;
        private readonly HashSet<string> _coverTried = new(StringComparer.OrdinalIgnoreCase);
        private List<ExtensionLibraryCard> _allCards = new();
        private string _searchQuery = "";
        private string _sortMode = "default";
        private bool _showActions;
        private GridViewItem? _hoveredBookItem;
        private bool IsProjectMode => _def.Library.ProjectMode;

        public string ExtensionId => _def.Info.Id;
        public string SearchPlaceholder => IsProjectMode
            ? $"搜索 {_def.Library.Title} 项目名称或路径…"
            : $"搜索 {_def.Library.Title} 书名或作者…";

        public ExtensionTabView(ExtensionDefinition def)
        {
            InitializeComponent();
            _def = def;
            TitleText.Text = def.Library.Title;
            DescriptionText.Text = def.Library.Description;
            OpenFileBtn.Content = def.Library.OpenLabel;
            AddFileBtn.Content = def.Library.AddLabel;
            if (!string.IsNullOrWhiteSpace(def.Library.NewLabel))
            {
                NewFileBtn.Content = def.Library.NewLabel;
                NewFileBtn.Visibility = Visibility.Visible;
            }
            if (string.Equals(def.Info.Id, "epub", StringComparison.OrdinalIgnoreCase) && !EpubEditorInstalled())
                NewFileBtn.Visibility = Visibility.Collapsed;
            MotionHelper.AttachButtonSpring(OpenFileBtn);
            MotionHelper.AttachButtonSpring(AddFileBtn);
            MotionHelper.AttachButtonSpring(NewFileBtn);
            MotionHelper.AttachButtonSpring(ManageToggle);
            LibraryGrid.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(LibraryGrid_PointerMoved), true);
            LibraryGrid.PointerExited += LibraryGrid_PointerExited;
            Loaded += (_, _) =>
            {
                MotionHelper.StartShimmerSweep(LibHeroBorder, LibHeroSheen, -340f, 1900f, 6, 24f);
                MotionHelper.EnsureCardShadow(LibHeroShadow, false);
                Refresh();
            };
        }

        private void LibraryGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (!args.InRecycleQueue && args.Phase == 0)
            {
                if (args.ItemContainer is GridViewItem gvi)
                    DispatcherQueue.TryEnqueue(() => InitBookVisuals(gvi));
                MotionHelper.AnimateCardEntrance(args.ItemContainer, args.ItemIndex);
            }
        }

        private static void InitBookVisuals(GridViewItem item)
        {
            try
            {
                FrameworkElement? coverClipHost = null;
                FrameworkElement? shadowHost = null;
                foreach (var child in Descendants(item))
                {
                    if (child is FrameworkElement fe)
                    {
                        if (coverClipHost == null && fe.Name == "BookCoverClipHost") coverClipHost = fe;
                        else if (shadowHost == null && fe.Name == "BookShadowHost") shadowHost = fe;
                    }
                    if (coverClipHost != null && shadowHost != null) break;
                }
                if (coverClipHost != null) MotionHelper.EnsureRoundedClip(coverClipHost, 12f);
                if (shadowHost != null) MotionHelper.EnsureCardShadow(shadowHost, false);
            }
            catch { }
        }

        private void LibraryGrid_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            var item = FindAncestor<GridViewItem>(e.OriginalSource as DependencyObject);
            if (ReferenceEquals(item, _hoveredBookItem)) return;
            if (_hoveredBookItem != null) ApplyBookHover(_hoveredBookItem, false);
            _hoveredBookItem = item;
            if (item != null) ApplyBookHover(item, true);
        }

        private void LibraryGrid_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (_hoveredBookItem == null) return;
            ApplyBookHover(_hoveredBookItem, false);
            _hoveredBookItem = null;
        }

        private void ApplyBookHover(GridViewItem item, bool hovered)
        {
            Border? cardRoot = null;
            FrameworkElement? coverClipHost = null;
            FrameworkElement? coverImg = null;
            FrameworkElement? shadowHost = null;
            FrameworkElement? hoverSheen = null;
            foreach (var child in Descendants(item))
            {
                if (child is Border b && b.Name == "BookCardRoot") cardRoot = b;
                else if (child is FrameworkElement fe)
                {
                    if (coverClipHost == null && fe.Name == "BookCoverClipHost") coverClipHost = fe;
                    else if (coverImg == null && fe.Name == "BookCoverImg") coverImg = fe;
                    else if (shadowHost == null && fe.Name == "BookShadowHost") shadowHost = fe;
                    else if (hoverSheen == null && fe.Name == "BookHoverSheen") hoverSheen = fe;
                }
            }
            Brush? idleBorder = LibRoot.Resources.TryGetValue("LibGlassBorder", out var gb) && gb is Brush br ? br : null;
            MotionHelper.SetCardHoverState(
                cardRoot ?? (FrameworkElement)item,
                coverClipHost,
                coverImg,
                cardRoot,
                shadowHost,
                null,
                hovered,
                idleBorder,
                coverClipRadius: 13f,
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

        public void SetSearchQuery(string query)
        {
            _searchQuery = (query ?? "").Trim();
            ApplyFilterAndSort();
        }

        private void LibSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_def == null) return;
            if (LibSortCombo?.SelectedItem is ComboBoxItem item && item.Tag is string mode)
            {
                _sortMode = mode;
                ApplyFilterAndSort();
            }
        }

        private static bool EpubEditorInstalled()
        {
            try
            {
                return ExtensionCatalog.LoadDefinitions().Any(d => d.IsEditorPlugin &&
                    string.Equals(d.Info.Id, "epub-editor", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        public void Refresh()
        {
            try
            {
                var items = ExtensionLibraryService.Load(_def.Info.Id)
                    .Where(x => IsProjectMode ? Directory.Exists(x.Path) : File.Exists(x.Path)).ToList();
                _allCards = items.Select(x => new ExtensionLibraryCard
                {
                    Id = x.Id,
                    Title = x.Title,
                    Author = IsProjectMode ? x.Path : x.Author,
                    Path = x.Path,
                    DateText = x.AddedAt.Length >= 10 ? x.AddedAt.Substring(0, 10) : x.AddedAt,
                    EntryRel = x.EntryRel,
                    Cover = ExtensionLibraryService.LoadCover(x.CoverPath),
                    CoverButtonVisibility = _showActions ? Visibility.Visible : Visibility.Collapsed,
                    EditButtonVisibility = !IsProjectMode && x.Path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) && EpubEditorInstalled()
                        ? Visibility.Visible : Visibility.Collapsed,
                }).ToList();
                ApplyFilterAndSort();
                if (!IsProjectMode && _def.Library.Cover == "first-page") _ = EnsureMissingCoversAsync(items);
            }
            catch (Exception ex) { StatusText.Text = "刷新失败：" + ex.Message; }
        }

        private void ApplyFilterAndSort()
        {
            if (_def == null || LibraryGrid == null) return;
            IEnumerable<ExtensionLibraryCard> list = _allCards;
            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                list = list.Where(c =>
                    (c.Title?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (c.Author?.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            list = _sortMode switch
            {
                "title" => list.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase),
                "date" => list.OrderByDescending(c => c.DateText, StringComparer.Ordinal),
                _ => list,
            };
            var cards = list.ToList();
            LibraryGrid.ItemsSource = cards;
            if (_allCards.Count == 0)
            {
                LibraryEmptyTitle.Text = IsProjectMode ? "还没有导入项目" : "书库还是空的";
                LibraryEmptyDesc.Text = IsProjectMode
                    ? "导入一个本地项目文件夹，或新建项目开始编辑。"
                    : "打开一本本地文件，或添加文件到书库。新建的 EPUB 也会出现在这里。";
                LibraryEmptyActionBtn.Visibility = Visibility.Visible;
                LibraryEmptyState.Visibility = Visibility.Visible;
                StatusText.Text = "书库还是空的，点「" + _def.Library.AddLabel + "」加入";
            }
            else if (cards.Count == 0)
            {
                LibraryEmptyTitle.Text = "没有匹配的结果";
                LibraryEmptyDesc.Text = $"未找到包含「{_searchQuery}」的条目，请尝试更换关键词。";
                LibraryEmptyActionBtn.Visibility = Visibility.Collapsed;
                LibraryEmptyState.Visibility = Visibility.Visible;
                StatusText.Text = $"匹配 0 / {_allCards.Count} 个" + (IsProjectMode ? "项目" : "文件");
            }
            else
            {
                LibraryEmptyState.Visibility = Visibility.Collapsed;
                if (!string.IsNullOrWhiteSpace(_searchQuery))
                    StatusText.Text = $"匹配 {cards.Count} / {_allCards.Count} 个" + (IsProjectMode ? "项目" : "文件");
                else
                    StatusText.Text = IsProjectMode ? $"共 {cards.Count} 个项目（只记录路径，不复制）" : $"共 {cards.Count} 个文件";
            }
        }

        private void ManageToggle_Click(object sender, RoutedEventArgs e)
        {
            _showActions = ManageToggle.IsChecked == true;
            Refresh();
        }

        private async void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (IsProjectMode)
                {
                    var folder = await PickFolderAsync();
                    if (folder == null) return;
                    var item = ExtensionLibraryService.AddLinkedFolder(_def, folder.Path);
                    Refresh();
                    OpenPath(item.Path, item.EntryRel);
                    return;
                }
                var picker = new FileOpenPicker { ViewMode = PickerViewMode.List };
                foreach (var t in _def.Info.FileTypes) picker.FileTypeFilter.Add(t);
                if (picker.FileTypeFilter.Count == 0) picker.FileTypeFilter.Add("*");
                InitializePicker(picker);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                OpenPath(file.Path);
            }
            catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
        }

        private async void AddFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_def.IsNotebook)
                {
                    await CreateNotebookAsync();
                    return;
                }
                if (IsProjectMode)
                {
                    var folder = await PickFolderAsync();
                    if (folder == null) return;
                    var project = ExtensionLibraryService.AddLinkedFolder(_def, folder.Path);
                    Refresh();
                    StatusText.Text = "已导入项目：" + project.Path + "（只记录路径，未复制文件）";
                    OpenPath(project.Path);
                    return;
                }
                var picker = new FileOpenPicker { ViewMode = PickerViewMode.List };
                foreach (var t in _def.Info.FileTypes) picker.FileTypeFilter.Add(t);
                if (picker.FileTypeFilter.Count == 0) picker.FileTypeFilter.Add("*");
                InitializePicker(picker);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                var item = ExtensionLibraryService.AddFile(_def, file.Path);
                Refresh();
                _ = EnsureCoverAsync(item, force: false);
                StatusText.Text = "已添加：" + item.Title;
            }
            catch (Exception ex) { StatusText.Text = "导入失败：" + ex.Message; }
        }
        private async void NewFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_def.Info.FileTypes.Any(t => string.Equals(t, ".epub", StringComparison.OrdinalIgnoreCase)))
                {
                    await CreateEpubBookAsync();
                    return;
                }
                if (IsProjectMode)
                {
                    var folder = await PickFolderAsync();
                    if (folder == null) return;
                    string index = Path.Combine(folder.Path, "index.html");
                    if (!File.Exists(index))
                    {
                        const string template = "<!DOCTYPE html>\n<html lang=\"zh-CN\">\n<head>\n  <meta charset=\"UTF-8\">\n  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">\n  <title>新建项目</title>\n  <style>\n    body { margin: 0; padding: 24px; font-family: \"Microsoft YaHei\", \"Segoe UI\", sans-serif; line-height: 1.7; color: #1f2937; background: #ffffff; }\n  </style>\n</head>\n<body>\n  <h1>新建项目</h1>\n  <p>这是项目根目录的 index.html，可以直接开始编辑。</p>\n</body>\n</html>\n";
                        File.WriteAllText(index, template, new System.Text.UTF8Encoding(false));
                    }
                    Directory.CreateDirectory(Path.Combine(folder.Path, "assets"));
                    var project = ExtensionLibraryService.AddLinkedFolder(_def, folder.Path);
                    Refresh();
                    StatusText.Text = "已新建项目：" + project.Path;
                    OpenPath(project.Path);
                    return;
                }
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                    SuggestedFileName = "新建 HTML " + DateTime.Now.ToString("yyyyMMdd-HHmm"),
                };
                picker.FileTypeChoices.Add("HTML 文件", new List<string> { ".html" });
                InitializePicker(picker);
                var file = await picker.PickSaveFileAsync();
                if (file == null) return;
                if (!File.Exists(file.Path))
                {
                    const string template = "<!DOCTYPE html>\n<html lang=\"zh-CN\">\n<head>\n  <meta charset=\"UTF-8\">\n  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">\n  <title>新建 HTML</title>\n  <style>\n    body { margin: 0; padding: 24px; font-family: \"Microsoft YaHei\", \"Segoe UI\", sans-serif; line-height: 1.7; color: #1f2937; background: #ffffff; }\n  </style>\n</head>\n<body>\n  <h1>新建 HTML</h1>\n  <p>在这里开始写内容。</p>\n</body>\n</html>\n";
                    File.WriteAllText(file.Path, template, new System.Text.UTF8Encoding(false));
                }
                var item = ExtensionLibraryService.AddLinkedFile(_def, file.Path);
                Refresh();
                StatusText.Text = "已新建：" + item.Path;
                OpenPath(item.Path);
            }
            catch (Exception ex) { StatusText.Text = "新建失败：" + ex.Message; }
        }
        
        public void RefreshAfterBookSaved(string? itemId)
        {
            if (!string.IsNullOrWhiteSpace(itemId)) _coverTried.Remove(itemId);
            Refresh();
        }

        private void EditEpubBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string path && !string.IsNullOrWhiteSpace(path))
                OpenPath(path, startEdit: true);
        }

        private void LibRoot_DragOver(object sender, DragEventArgs e)
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "拖入导入到书库";
            }
        }

        private async void LibRoot_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
                var items = await e.DataView.GetStorageItemsAsync();
                int added = 0;
                foreach (var si in items)
                {
                    if (IsProjectMode)
                    {
                        if (si is Windows.Storage.StorageFolder sf)
                        {
                            ExtensionLibraryService.AddLinkedFolder(_def, sf.Path);
                            added++;
                        }
                    }
                    else if (si is Windows.Storage.StorageFile sf)
                    {
                        string ext = Path.GetExtension(sf.Path);
                        if (_def.Info.FileTypes.Count == 0 ||
                            _def.Info.FileTypes.Any(t => string.Equals(t, ext, StringComparison.OrdinalIgnoreCase)))
                        {
                            var item = ExtensionLibraryService.AddFile(_def, sf.Path);
                            _ = EnsureCoverAsync(item, force: false);
                            added++;
                        }
                    }
                }
                if (added > 0)
                {
                    Refresh();
                    StatusText.Text = $"已通过拖放导入 {added} 个条目";
                }
            }
            catch (Exception ex) { StatusText.Text = "拖放导入失败：" + ex.Message; }
        }

        private async Task CreateEpubBookAsync()
        {
            var titleBox = new TextBox
            {
                Header = "书名",
                Text = "新建书籍",
                PlaceholderText = "输入书名",
                SelectionStart = 0,
                SelectionLength = 4,
            };
            var authorBox = new TextBox
            {
                Header = "作者",
                Text = "本地作者",
                PlaceholderText = "输入作者名",
            };
            var descBox = new TextBox
            {
                Header = "简介（可选）",
                PlaceholderText = "一句话介绍这本书…",
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 96,
            };
            var dialog = new ContentDialog
            {
                Title = "✦ 新建 EPUB 典藏书籍",
                Content = new StackPanel
                {
                    Spacing = 10,
                    MinWidth = 360,
                    Children =
                    {
                        new TextBlock { Text = "将创建标准 EPUB 3 电子书到书库，可在编辑工坊中自由编写章节、更换封面与自定义样式。", TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 178, 206, 238)), FontSize = 12.5 },
                        titleBox,
                        authorBox,
                        descBox,
                    },
                },
                PrimaryButtonText = EpubEditorInstalled() ? "创建并进入编辑工坊" : "创建并阅读",
                SecondaryButtonText = EpubEditorInstalled() ? "仅创建并阅读" : "",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = this.XamlRoot,
            };
            var res = await dialog.ShowAsync();
            if (res == ContentDialogResult.None) return;
            string title = titleBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(title)) title = "未命名书籍";
            string author = authorBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(author)) author = "本地作者";
            string desc = descBox.Text.Trim();
            string safe = new string(title.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray()).Trim();
            if (string.IsNullOrWhiteSpace(safe)) safe = "未命名书籍";
            string dir = ExtensionLibraryService.LibraryDir(_def.Info.Id);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, safe + ".epub");
            int n = 2;
            while (File.Exists(path)) path = Path.Combine(dir, safe + "-" + n++ + ".epub");
            File.WriteAllBytes(path, BuildNewEpub(title, author, desc));
            var item = ExtensionLibraryService.AddLinkedFile(_def, path);
            Refresh();
            _ = EnsureCoverAsync(item, force: false);
            StatusText.Text = "已新建：" + item.Title;
            OpenPath(item.Path, startEdit: EpubEditorInstalled() && res == ContentDialogResult.Primary);
        }

        /// <summary>
        /// 生成一本最小可用的 EPUB 3：mimetype 必须第一条且不压缩，OPF/nav/一章正文/CSS。
        /// 之后由编辑工坊继续增删章节、封面和元数据。
        /// </summary>
        private static byte[] BuildNewEpub(string title, string author = "本地作者", string description = "")
        {
            string safeTitle = SecurityElement.Escape(title) ?? "未命名书籍";
            string safeAuthor = SecurityElement.Escape(string.IsNullOrWhiteSpace(author) ? "本地作者" : author) ?? "本地作者";
            string safeDesc = SecurityElement.Escape(description ?? "") ?? "";
            string bookId = "urn:uuid:" + Guid.NewGuid().ToString("D");
            string modified = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                AddZipText(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
                AddZipText(zip, "META-INF/container.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<container version=\"1.0\" xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\">\n" +
                    "  <rootfiles><rootfile full-path=\"OEBPS/package.opf\" media-type=\"application/oebps-package+xml\"/></rootfiles>\n" +
                    "</container>\n");
                AddZipText(zip, "OEBPS/package.opf",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"bookid\" xml:lang=\"zh-CN\">\n" +
                    "  <metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\">\n" +
                    "    <dc:identifier id=\"bookid\">" + bookId + "</dc:identifier>\n" +
                    "    <dc:title>" + safeTitle + "</dc:title>\n" +
                    "    <dc:creator>" + safeAuthor + "</dc:creator>\n" +
                    (string.IsNullOrWhiteSpace(safeDesc) ? "" : "    <dc:description>" + safeDesc + "</dc:description>\n") +
                    "    <dc:language>zh-CN</dc:language>\n" +
                    "    <meta property=\"dcterms:modified\">" + modified + "</meta>\n" +
                    "  </metadata>\n" +
                    "  <manifest>\n" +
                    "    <item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>\n" +
                    "    <item id=\"chapter1\" href=\"text/chapter1.xhtml\" media-type=\"application/xhtml+xml\"/>\n" +
                    "    <item id=\"style\" href=\"styles/style.css\" media-type=\"text/css\"/>\n" +
                    "  </manifest>\n" +
                    "  <spine><itemref idref=\"chapter1\"/></spine>\n" +
                    "</package>\n");
                AddZipText(zip, "OEBPS/nav.xhtml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<!DOCTYPE html>\n" +
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" xml:lang=\"zh-CN\" lang=\"zh-CN\">\n" +
                    "  <head><title>目录</title><link rel=\"stylesheet\" type=\"text/css\" href=\"styles/style.css\"/></head>\n" +
                    "  <body><nav epub:type=\"toc\" id=\"toc\"><h1>目录</h1><ol><li><a href=\"text/chapter1.xhtml\">第一章 序章</a></li></ol></nav></body>\n" +
                    "</html>\n");
                AddZipText(zip, "OEBPS/text/chapter1.xhtml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                    "<!DOCTYPE html>\n" +
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\" xml:lang=\"zh-CN\" lang=\"zh-CN\">\n" +
                    "  <head><title>第一章 序章</title><link rel=\"stylesheet\" type=\"text/css\" href=\"../styles/style.css\"/></head>\n" +
                    "  <body><h1>第一章 序章</h1><p>在这里开始书写你的故事。点击顶部「编辑工坊」可自由排版、插图、管理章节与封面。</p></body>\n" +
                    "</html>\n");
                AddZipText(zip, "OEBPS/styles/style.css",
                    "body { font-family: \"Noto Serif SC\", \"Source Han Serif SC\", \"Songti SC\", \"SimSun\", serif; line-height: 1.9; margin: 2em; }\n" +
                    "h1 { font-size: 1.6em; margin: 0 0 1em; }\n" +
                    "p { margin: 0 0 1em; text-indent: 2em; }\n");
            }
            return ms.ToArray();
        }

        private static void AddZipText(ZipArchive zip, string path, string text, CompressionLevel level = CompressionLevel.Optimal)
        {
            var entry = zip.CreateEntry(path, level);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(text);
        }

        private async Task<Windows.Storage.StorageFolder?> PickFolderAsync()
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializePicker(picker);
            return await picker.PickSingleFolderAsync();
        }


        /// <summary>
        /// 笔记本包由扩展自己初始化；主程序只负责让用户选一个 .lyrnb 路径、
        /// 建一个空文件并加入书库，不在这里实现任何笔记本格式逻辑。
        /// </summary>
        private async Task CreateNotebookAsync()
        {
            var picker = new FileSavePicker { SuggestedFileName = "新建笔记本" };
            string ext = _def.Info.FileTypes.FirstOrDefault() ?? ".lyrnb";
            picker.FileTypeChoices.Add("笔记本", new List<string> { ext });
            InitializePicker(picker);
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            if (!File.Exists(file.Path)) using (File.Create(file.Path)) { }
            var item = ExtensionLibraryService.AddLinkedFile(_def, file.Path);
            Refresh();
            StatusText.Text = "已创建：" + item.Title;
            OpenPath(item.Path);
        }

        private void LibraryGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is ExtensionLibraryCard card) OpenPath(card.Path, card.EntryRel);
        }

        private void OpenPath(string path, string entryRel = "", string preferredPlugin = "", bool startEdit = false)
        {
            try
            {
                if (startEdit && string.Equals(_def.Info.Id, "epub", StringComparison.OrdinalIgnoreCase) && !EpubEditorInstalled())
                {
                    startEdit = false;
                    StatusText.Text = "未安装 EPUB 编辑器扩展，已按只读方式打开";
                }
                var missing = ExtensionCatalog.MissingRequires(_def);
                if (missing.Count > 0)
                {
                    StatusText.Text = "需要先安装前置扩展：" + string.Join(" / ", missing);
                    return;
                }
                if (_def.IsEditorHost)
                {
                    OpenEditorProject(path, entryRel, preferredPlugin);
                    return;
                }
                var win = ExtensionManager.OpenReader(_def, path, entryRel, startEdit);
                if (win == null) { StatusText.Text = "扩展目录不存在或未启用"; return; }
                win.Closed += (_, _) => { };
                win.Activate();
                StatusText.Text = (startEdit ? "正在进入编辑工坊：" : "正在打开：") + Path.GetFileName(path);
            }
            catch (Exception ex) { StatusText.Text = "打开失败：" + ex.Message; }
        }

        private void OpenEditorProject(string path, string entryRel, string preferredPlugin)
        {
            var defs = ExtensionCatalog.LoadDefinitions();
            if (string.IsNullOrWhiteSpace(preferredPlugin))
            {
                var shellDef = defs.FirstOrDefault(d => d.IsEditorShell);
                if (shellDef != null)
                {
                    var shellWin = ExtensionManager.OpenReader(shellDef, path, entryRel);
                    if (shellWin != null)
                    {
                        shellWin.Activate();
                        StatusText.Text = "正在打开编辑器窗口：" + Path.GetFileName(path);
                        return;
                    }
                }
            }
            var plugins = defs.Where(d => d.IsEditorPlugin).ToList();
            if (plugins.Count == 0)
            {
                StatusText.Text = "还没有安装编辑器插件（HTML 编辑器 / JavaScript 编辑器）";
                return;
            }
            if (!string.IsNullOrWhiteSpace(preferredPlugin))
            {
                var wanted = plugins.FirstOrDefault(d => string.Equals(d.Info.Id, preferredPlugin, StringComparison.OrdinalIgnoreCase));
                if (wanted == null)
                {
                    StatusText.Text = "指定的编辑器插件没有安装：" + preferredPlugin;
                    return;
                }
                plugins = new List<ExtensionDefinition> { wanted };
            }
            else
            {
                bool hasHtml = false;
                bool hasJs = false;
                try
                {
                    if (Directory.Exists(path))
                    {
                        hasHtml = Directory.EnumerateFiles(path, "*.html", SearchOption.AllDirectories).Any() ||
                                  Directory.EnumerateFiles(path, "*.htm", SearchOption.AllDirectories).Any();
                        hasJs = Directory.EnumerateFiles(path, "*.js", SearchOption.AllDirectories).Any() ||
                                Directory.EnumerateFiles(path, "*.mjs", SearchOption.AllDirectories).Any() ||
                                Directory.EnumerateFiles(path, "*.cjs", SearchOption.AllDirectories).Any() ||
                                File.Exists(Path.Combine(path, "package.json"));
                    }
                }
                catch { }
                bool hasHtmlPlugin = plugins.Any(d => string.Equals(d.Info.Id, "html-editor", StringComparison.OrdinalIgnoreCase));
                bool hasJsPlugin = plugins.Any(d => string.Equals(d.Info.Id, "js-editor", StringComparison.OrdinalIgnoreCase));
                bool hasPackageJson = false;
                try { hasPackageJson = Directory.Exists(path) && File.Exists(Path.Combine(path, "package.json")); } catch { }
                string pick = "";
                if (hasPackageJson && hasJs && hasJsPlugin) pick = "js-editor";
                else if (hasHtml && hasHtmlPlugin) pick = "html-editor";
                else if (hasJs && hasJsPlugin) pick = "js-editor";
                else if (hasHtmlPlugin) pick = "html-editor";
                else if (hasJsPlugin) pick = "js-editor";
                else pick = plugins[0].Info.Id;
                plugins = new List<ExtensionDefinition> { plugins.First(d => string.Equals(d.Info.Id, pick, StringComparison.OrdinalIgnoreCase)) };
            }
            var plugin = plugins[0];
            if (string.Equals(plugin.Info.Id, "html-editor", StringComparison.OrdinalIgnoreCase))
            {
                var readerDef = defs.FirstOrDefault(d => string.Equals(d.Info.Id, "html-reader", StringComparison.OrdinalIgnoreCase));
                if (readerDef == null)
                {
                    StatusText.Text = "需要先安装 HTML 阅读器扩展";
                    return;
                }
                var editorWin = ExtensionManager.OpenReader(readerDef, path, entryRel, true);
                if (editorWin == null) { StatusText.Text = "HTML 阅读器扩展目录不存在或未启用"; return; }
                editorWin.Activate();
                StatusText.Text = "正在打开 HTML 编辑窗口：" + Path.GetFileName(path);
                return;
            }
            var jsWin = ExtensionManager.OpenReader(plugin, path, entryRel);
            if (jsWin == null) { StatusText.Text = "编辑器插件目录不存在或未启用：" + plugin.Info.Id; return; }
            jsWin.Activate();
            string label = plugin.Info.Editor?.Name ?? plugin.Info.Name;
            StatusText.Text = "正在打开 " + label + " 窗口：" + Path.GetFileName(path);
        }

        private void LibraryGrid_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (e.OriginalSource is not FrameworkElement fe || fe.DataContext is not ExtensionLibraryCard card) return;
            var flyout = new MenuFlyout();
            if (_def.IsEditorHost)
            {
                var plugins = ExtensionCatalog.LoadDefinitions().Where(d => d.IsEditorPlugin).ToList();
                if (plugins.Count == 0) return;
                foreach (var plugin in plugins)
                {
                    string label = plugin.Info.Editor?.Name ?? plugin.Info.Name;
                    var item = new MenuFlyoutItem { Text = "用 " + label + " 打开" };
                    item.Click += (_, _) => OpenPath(card.Path, card.EntryRel, plugin.Info.Id);
                    flyout.Items.Add(item);
                }
                flyout.ShowAt(fe);
                e.Handled = true;
                return;
            }
            var readItem = new MenuFlyoutItem { Text = "沉浸阅读", Icon = new FontIcon { Glyph = "\uE82D" } };
            readItem.Click += (_, _) => OpenPath(card.Path, card.EntryRel);
            flyout.Items.Add(readItem);
            if (!IsProjectMode && card.Path.EndsWith(".epub", StringComparison.OrdinalIgnoreCase) && EpubEditorInstalled())
            {
                var editItem = new MenuFlyoutItem { Text = "进入 EPUB 编辑工坊", Icon = new FontIcon { Glyph = "\uE70F" } };
                editItem.Click += (_, _) => OpenPath(card.Path, card.EntryRel, startEdit: true);
                flyout.Items.Add(editItem);
            }
            flyout.Items.Add(new MenuFlyoutSeparator());
            var coverPick = new MenuFlyoutItem { Text = "更换封面图片…", Icon = new FontIcon { Glyph = "\uE91B" } };
            coverPick.Click += async (_, _) => await PickCoverAsync(card.Id);
            flyout.Items.Add(coverPick);
            var coverReset = new MenuFlyoutItem { Text = "重新生成第一页封面", Icon = new FontIcon { Glyph = "\uE72C" } };
            coverReset.Click += async (_, _) => await ResetFirstPageAsync(card.Id);
            flyout.Items.Add(coverReset);
            var reveal = new MenuFlyoutItem { Text = "在资源管理器中显示", Icon = new FontIcon { Glyph = "\uE8DA" } };
            reveal.Click += (_, _) =>
            {
                try
                {
                    if (File.Exists(card.Path))
                        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{card.Path}\"");
                }
                catch { }
            };
            flyout.Items.Add(reveal);
            flyout.Items.Add(new MenuFlyoutSeparator());
            var del = new MenuFlyoutItem { Text = "删除…", Icon = new FontIcon { Glyph = "\uE74D" } };
            del.Click += (_, _) => _ = DeleteItemAsync(card.Id);
            flyout.Items.Add(del);
            flyout.ShowAt(fe);
            e.Handled = true;
        }

        private void CoverBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button b || b.Tag is not string id) return;
            var flyout = new MenuFlyout();
            var choose = new MenuFlyoutItem { Text = "选择封面图片…" };
            choose.Click += async (_, _) => await PickCoverAsync(id);
            var first = new MenuFlyoutItem { Text = "使用第一页作封面" };
            first.Click += async (_, _) => await ResetFirstPageAsync(id);
            var del = new MenuFlyoutItem { Text = "删除封面（回到第一页）" };
            del.Click += async (_, _) => await DeleteCoverAsync(id);
            flyout.Items.Add(choose);
            flyout.Items.Add(first);
            flyout.Items.Add(del);
            flyout.ShowAt(b);
        }

        private void DeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.Tag is string id) _ = DeleteItemAsync(id);
        }

        private async Task PickCoverAsync(string id)
        {
            try
            {
                var picker = new FileOpenPicker { ViewMode = PickerViewMode.Thumbnail };
                foreach (var t in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }) picker.FileTypeFilter.Add(t);
                InitializePicker(picker);
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;
                Directory.CreateDirectory(ExtensionLibraryService.CoversDir);
                string e = Path.GetExtension(file.Path);
                if (string.IsNullOrWhiteSpace(e)) e = ".png";
                string dst = Path.Combine(ExtensionLibraryService.CoversDir, $"{_def.Info.Id}_{id}_custom{e}");
                File.Copy(file.Path, dst, true);
                ExtensionLibraryService.UpdateCover(_def.Info.Id, id, dst);
                Refresh();
            }
            catch { }
        }

        private async Task DeleteCoverAsync(string id)
        {
            var item = ExtensionLibraryService.Find(_def.Info.Id, id);
            if (item == null) return;
            string old = item.CoverPath;
            if (!string.IsNullOrWhiteSpace(old) && old.Contains("_custom", StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(old)) File.Delete(old); } catch { }
            }
            ExtensionLibraryService.UpdateCover(_def.Info.Id, id, "");
            _coverTried.Remove(id);
            Refresh();
            await EnsureCoverAsync(item, force: true);
        }

        private async Task ResetFirstPageAsync(string id)
        {
            var item = ExtensionLibraryService.Find(_def.Info.Id, id);
            if (item == null) return;
            string old = item.CoverPath;
            if (!string.IsNullOrWhiteSpace(old) && old.Contains("_custom", StringComparison.OrdinalIgnoreCase))
            {
                try { if (File.Exists(old)) File.Delete(old); } catch { }
            }
            ExtensionLibraryService.UpdateCover(_def.Info.Id, id, "");
            _coverTried.Remove(id);
            await EnsureCoverAsync(item, force: true);
        }

        private async Task EnsureMissingCoversAsync(List<ExtensionLibraryItem> items)
        {
            foreach (var item in items)
            {
                if (!string.IsNullOrWhiteSpace(item.CoverPath) && File.Exists(item.CoverPath)) continue;
                if (_coverTried.Contains(item.Id)) continue;
                await EnsureCoverAsync(item, force: false);
            }
        }

        private async Task EnsureCoverAsync(ExtensionLibraryItem? item, bool force)
        {
            if (item == null || _def.Library.Cover != "first-page") return;
            _coverTried.Add(item.Id);
            try
            {
                string cover = await LibraryCoverService.EnsureAsync(_def.Info.Id, item.Id, item.Path,
                    force ? "" : item.CoverPath);
                if (!string.IsNullOrWhiteSpace(cover))
                {
                    ExtensionLibraryService.UpdateCover(_def.Info.Id, item.Id, cover);
                    Refresh();
                }
            }
            catch { }
        }

        private async Task DeleteItemAsync(string id)
        {
            var item = ExtensionLibraryService.Find(_def.Info.Id, id);
            if (item == null) return;
            bool isProject = IsProjectMode && Directory.Exists(item.Path);
            bool inLibrary = !isProject && ExtensionLibraryService.IsUnderLibrary(_def.Info.Id, item.Path);
            var dialog = new ContentDialog
            {
                Title = isProject ? "移除项目" : "删除文件",
                Content = isProject ? $"确定从书库移除项目“{item.Title}”吗？\n不会删除磁盘上的项目文件夹。" : $"确定删除“{item.Title}”吗？\n{(inLibrary ? "会同时删除书库里的副本。" : "只从书库移除，不删除原文件。")}",
                PrimaryButtonText = isProject ? "移除" : "删除",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                XamlRoot = XamlRoot,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            ExtensionLibraryService.Remove(_def.Info.Id, id);
            if (!isProject)
            {
                try { if (inLibrary && File.Exists(item.Path)) File.Delete(item.Path); } catch { }
            }
            try
            {
                if (!string.IsNullOrWhiteSpace(item.CoverPath) &&
                    item.CoverPath.StartsWith(ExtensionLibraryService.CoversDir, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(item.CoverPath)) File.Delete(item.CoverPath);
            }
            catch { }
            Refresh();
        }

        private static void InitializePicker(object picker)
        {
            try
            {
                var mw = App.Main;
                if (mw != null)
                    WinRT.Interop.InitializeWithWindow.Initialize(picker,
                        WinRT.Interop.WindowNative.GetWindowHandle(mw));
            }
            catch { }
        }
    }
}