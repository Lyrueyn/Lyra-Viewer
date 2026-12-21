using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace WinUIGui;

public sealed partial class MainWindow
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int ht,uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h,int cmd);
    delegate bool EnumProc(nint h,nint arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,nint arg);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint h,System.Text.StringBuilder name,int size);
    static nint RenderWindow(int id)
    {
        nint found=0;
        EnumWindows((h,_)=>{
            GetWindowThreadProcessId(h,out var pid); if(pid!=id)return true;
            var name=new System.Text.StringBuilder(256);GetClassName(h,name,256);
            if(!GetClientRect(h,out var rect)||rect.R<100||rect.B<100)return true;
            if(name.ToString()!="UnrealWindow")return true;
            found=h;return false;
        },0);
        return found;
    }
    [DllImport("user32.dll")] static extern bool GetClientRect(nint h,out Bounds rect);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool PostMessage(nint h,uint msg,nint w,nint l);
    [StructLayout(LayoutKind.Sequential)] record struct Bounds(int L,int T,int R,int B);
    Process? _source;
    WgcBackground? _wgc;
    nint _sourceHandle;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _sourceMonitor;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _resizeTimer;
    // Only the host HWND receives the native move/size loop notifications.
    delegate nint ResizeProc(nint hwnd,uint msg,nuint w,nint l,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint hwnd,ResizeProc proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint hwnd,ResizeProc proc,nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd,uint msg,nuint w,nint l);
    const uint ResizeId=0x4c595241;
    ResizeProc? _resizeProc;
    nint _resizeHost;
    bool _inMoveSize;
    (int Width,int Height) _requestedSize;
    long _start;
    static readonly bool TraceBackground = Environment.GetEnvironmentVariable("LYRA_TRACE_BACKGROUND")=="1";
    static void LogBg(string message)
    {
        if(!TraceBackground)return;
        try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"bg.log"),$"{Stopwatch.GetTimestamp()} {message}\n"); }
        catch(Exception ex){Trace.WriteLine(ex);}
    }
    Microsoft.UI.Xaml.Media.Brush? _oldHero;
    bool _liveBackdrop;
    void SetLive(bool enabled)
    {
        _liveBackdrop=enabled;
        if(enabled)
        {
            _oldHero=HomeHeroBorder.Background;
            HomeHeroBorder.Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(24,9,17,32));
        }
        else if(_oldHero!=null){HomeHeroBorder.Background=_oldHero;_oldHero=null;}
        var state=enabled?Visibility.Collapsed:Visibility.Visible;
        StudioBackdropImg.Visibility=HomeHeroShadow.Visibility=state;
        ArrangeLibrary(RootShell.ActualWidth);
        StaticHeroShade.Opacity=enabled?0.08:1;
        FeaturedBackdropImg.Opacity=enabled?0.07:0.22;
        UeState.Text=enabled?"关闭":"3D背景";
    }
    internal void BackgroundVisibilityChanged(bool minimized)
    {
        if(_sourceHandle==0)return;
        _resizeTimer?.Stop();
        if(minimized){_inMoveSize=false;ShowWindow(_sourceHandle,0);}
        else RestoreSource();
    }
    void RestoreSource()
    {
        try { Align(force:true); } catch(Exception error){ FailBg(error); }
    }
    void UeCinemaBtn_Click(object sender,RoutedEventArgs e)
    {
        if(_source!=null){StopBackground();ShowStatus("已恢复原背景");return;}
        try
        {
            var path=Path.Combine(AppContext.BaseDirectory,"Cinema","LyraCinema","Binaries","Win64","LyraCinema.exe");
            if(!File.Exists(path))throw new FileNotFoundException("未找到三维背景组件，请检查 Cinema 目录");
            _start=Stopwatch.GetTimestamp();
            _source=BackgroundLaunch.Start(path);
            LogBg($"START {_source.Id}");
            UeState.Text="启动中";
            _sourceMonitor=DispatcherQueue.CreateTimer();_sourceMonitor.Interval=TimeSpan.FromMilliseconds(100);
            _sourceMonitor.Tick+=CheckSource;_sourceMonitor.Start();
            _resizeTimer=DispatcherQueue.CreateTimer();
            _resizeTimer.IsRepeating=false;
            _resizeTimer.Interval=TimeSpan.FromMilliseconds(135);
            _resizeTimer.Tick+=ResizeSource;
            AppWindow.Changed+=Follow;
            _resizeHost=WindowNative.GetWindowHandle(this);
            _resizeProc??=WatchResize;
            if(!SetWindowSubclass(_resizeHost,_resizeProc,ResizeId,0))
                LogBg("No native sizing notifications; using resize timer");
        }
        catch(Exception error){ FailBg(error); }
    }
    nint WatchResize(nint hwnd,uint msg,nuint w,nint l,nuint id,nuint data)
    {
        const uint EnterSizeMove=0x231, ExitSizeMove=0x232;
        if(hwnd==_resizeHost && (msg==EnterSizeMove || msg==ExitSizeMove))
        {
            _inMoveSize=msg==EnterSizeMove;
            try
            {
                _resizeTimer?.Stop();
                LogBg(_inMoveSize?"BEGIN_DRAG":"END_DRAG");
                if(!_inMoveSize)Align();
            }
            catch(Exception error){LogBg(error.ToString());}
        }
        return DefSubclassProc(hwnd,msg,w,l);
    }
    void Follow(Microsoft.UI.Windowing.AppWindow window,Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if(_sourceHandle==0 || _isMinimized || _inMoveSize || !args.DidSizeChange)return;
        // Keyboard, snap and programmatic resizes may have no drag lifecycle.
        _resizeTimer?.Stop();
        _resizeTimer?.Start();
    }
    void ResizeSource(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args)
    {
        if(_inMoveSize || sender!=_resizeTimer)return;
        try { Align(); } catch(Exception error){ FailBg(error); }
    }
    void Align(bool force=false)
    {
        if(_sourceHandle==0 || _isMinimized)return;
        nint main=WindowNative.GetWindowHandle(this);
        if(!GetClientRect(main,out var rc)||rc.R<=0||rc.B<=0)return;
        if(!force && _requestedSize==(rc.R,rc.B))return;
        // Do not let a larger source peek out from behind a shrinking host.
        // WGC captures the renderer HWND, not pixels from the visible desktop.
        const int VirtualLeft=76, VirtualTop=77;
        int x=GetSystemMetrics(VirtualLeft)-rc.R-64, y=GetSystemMetrics(VirtualTop);
        if(!SetWindowPos(_sourceHandle,(nint)1,x,y,rc.R,rc.B,0x0010|0x0200|0x4000|0x0040))
            throw new InvalidOperationException("无法将 UE 背景窗置于 WinUI 后方");
        _requestedSize=(rc.R,rc.B);
        LogBg($"ALIGN {x},{y} {rc.R}x{rc.B}");
    }
    void CheckSource(Microsoft.UI.Dispatching.DispatcherQueueTimer timer,object args)
    {
        var source=_source;
        if(source==null || timer!=_sourceMonitor)return;
        try
        {
            if(source.HasExited) throw new InvalidOperationException($"渲染器退出：{source.ExitCode}");
            // A dispatcher tick already in flight may resume after StopBackground.
            if(_source!=source || _isMinimized || _liveBackdrop)return;
            if((_wgc?.Frames??0)<3 && Stopwatch.GetElapsedTime(_start).TotalSeconds>60)throw new TimeoutException("获取背景帧超时");
            if(_sourceHandle==0)
            {
                _sourceHandle=RenderWindow(source.Id);
                if(_sourceHandle==0)return;
                Align();LogBg($"HWND {_sourceHandle}");return;
            }
            if(_wgc==null)
            {
                _wgc=new WgcBackground(LiveBackground,ex=>DispatcherQueue.TryEnqueue(()=>{if(_source==source)FailBg(ex);}));
                _wgc.Start(_sourceHandle);return;
            }
            if(_wgc.Frames>=3)
            {
                SetLive(true);LogBg("LIVE");
            }
        }
        catch(Exception ex){if(_source==source)FailBg(ex);}
    }
    void FailBg(Exception error){LogBg("ERROR "+error); StopBackground();ShowStatus("背景切换失败："+error.Message);}
    void StopBackground(bool closing=false)
    {
        if(_source==null&&_wgc==null)return;
        AppWindow.Changed-=Follow;
        if(_resizeHost!=0 && _resizeProc!=null)RemoveWindowSubclass(_resizeHost,_resizeProc,ResizeId);
        _resizeHost=0;
        _inMoveSize=false;
        if(_resizeTimer!=null){_resizeTimer.Stop();_resizeTimer.Tick-=ResizeSource;_resizeTimer=null;}
        _requestedSize=default;
        if(_sourceMonitor!=null){_sourceMonitor.Stop();_sourceMonitor.Tick-=CheckSource;_sourceMonitor=null;}
        if(_sourceHandle!=0)PostMessage(_sourceHandle,0x0010,0,0);
        _sourceHandle=0;
        var process=_source;_source=null;
        if(process!=null)
        {
            void Reap()
            {
                using(process)
                {
                    try
                    {
                        if(!process.WaitForExit(2500)) { process.Kill(true);process.WaitForExit(1000); }
                    }
                    catch(Exception ex){LogBg(ex.ToString());}
                }
            }
            // 关窗时不能依赖线程池：应用退出会回收后台线程。
            if(closing)Reap();
            else new Thread(Reap){Name="Lyra background shutdown",IsBackground=false}.Start();
        }
        if(_wgc!=null)
        {
            _wgc.Dispose();LogBg($"STOP {_wgc.Frames}");
            if(TraceBackground)
            {
                try{File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"samples.tsv"),_wgc.Samples.Select(s=>$"{s.time}\t{s.source}"));}
                catch(Exception ex){Trace.WriteLine(ex);}
            }
            _wgc=null;
        }
        SetLive(false);
    }
}
