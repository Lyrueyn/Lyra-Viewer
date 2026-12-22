using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinUIGui.NativeExtensions;

namespace WinUIGui;

/// <summary>原生扩展的新窗口：和 HTML 扩展一样独立开窗，但内容由 DLL 创建。</summary>
public sealed class NativeExtensionHostWindow : Window
{
    private readonly object? _view;

    public NativeExtensionHostWindow(NativeExtensionDescriptor descriptor)
    {
        var manifest = descriptor.Manifest;
        Title = "璃鸢镜 · " + manifest.Name;
        var (view, _) = NativeExtensionManager.CreateView(descriptor);
        _view = view;

        FrameworkElement content;
        if (_view is FrameworkElement element)
        {
            content = element;
        }
        else
        {
            content = new TextBlock
            {
                Text = "这个原生扩展没有提供可显示的界面。",
                Margin = new Thickness(32),
                TextWrapping = TextWrapping.Wrap,
            };
        }

        content.RequestedTheme = ElementTheme.Dark;
        var root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 10, 18, 30)),
            Children = { content },
        };
        Content = root;
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var wa = area.WorkArea;
            int w = (int)Math.Min(wa.Width - 60, wa.Width * 0.88);
            int h = (int)Math.Min(wa.Height - 60, wa.Height * 0.90);
            AppWindow.MoveAndResize(new RectInt32(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h));
        }
        catch
        {
            try { AppWindow.Resize(new SizeInt32(1400, 900)); } catch { }
        }
        Closed += (_, _) => DisposeView();
    }

    private void DisposeView()
    {
        try { if (_view is IDisposable disposable) disposable.Dispose(); } catch { }
    }
}
