using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace WinUIGui;

public sealed partial class MainWindow
{
    [DllImport("user32.dll")] static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int ht,uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(nint h,int cmd);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h,out Bounds rect);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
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
    bool _backgroundStopping, _closingBackground;
    long _lastFrame, _lastProgress;
    int _captureRetries;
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
    void SyncHostMinimized()
    {
        bool minimized=IsIconic(WindowNative.GetWindowHandle(this));
        if(_isMinimized==minimized)return;
        _isMinimized=minimized;
        SyncAmbientAnimations();
        if(_source==null || _backgroundStopping)return;
        _resizeTimer?.Stop();
        _inMoveSize=false;
        if(minimized)
        {
            // Do not SW_HIDE the source. A hidden surface can stop delivering
            // frames permanently. Disconnect this session before the host sleeps.
            LogBg("SUSPEND");
            ReleaseCapture();
            return;
        }
        _start=Stopwatch.GetTimestamp();
        _captureRetries=0;
        LogBg("RESUME");
        _requestedSize=default;
        // The monitor waits for the host client size before creating a new pool.
    }
    bool Owned(nint hwnd,Process process)
    {
        return hwnd!=0 && !process.HasExited && GetWindowThreadProcessId(hwnd,out var pid)!=0 && pid==process.Id;
    }
    void ReleaseCapture()
    {
        var capture=_wgc;
        _wgc=null; // invalidate queued callbacks before disposal
        if(capture==null)return;
        try { capture.Dispose(); } catch(Exception error){LogBg("DISPOSE "+error);}
        LogBg($"DETACH {capture.Frames}");
        if(TraceBackground)
        {
            try { File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"samples.tsv"),capture.Samples.Select(s=>$"{s.time}\t{s.source}")); }
            catch(Exception ex){Trace.WriteLine(ex);}
        }
    }
    void RetryCapture(Exception error)
    {
        if(_isMinimized || _backgroundStopping || _source==null)return;
        if(++_captureRetries>2){FailBg(error);return;}
        LogBg("RECONNECT "+error.Message);
        ReleaseCapture();
        _requestedSize=default;
    }
    void UeCinemaBtn_Click(object sender,RoutedEventArgs e)
    {
        if(_backgroundStopping){ShowStatus("正在关闭三维背景，请稍候再试");return;}
        if(_source!=null){StopBackground();ShowStatus("已恢复原背景");return;}
        if(_closingBackground)return;
        try
        {
            var path=Path.Combine(AppContext.BaseDirectory,"Cinema","LyraCinema","Binaries","Win64","LyraCinema.exe");
            if(!File.Exists(path))throw new FileNotFoundException("未找到三维背景组件，请检查 Cinema 目录");
            _start=Stopwatch.GetTimestamp();
            _captureRetries=0;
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
        if(_source==null || _isMinimized || !Owned(_sourceHandle,_source))return;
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
            SyncHostMinimized(); // presenter change notifications are not guaranteed on every minimize
            if(_source!=source || _backgroundStopping || _isMinimized)return;
            if(!_liveBackdrop && Stopwatch.GetElapsedTime(_start).TotalSeconds>90)throw new TimeoutException("获取背景帧超时");
            if(!Owned(_sourceHandle,source))
            {
                ReleaseCapture();
                _sourceHandle=RenderWindow(source.Id);
                if(_sourceHandle==0)
                {
                    if(_liveBackdrop && Stopwatch.GetElapsedTime(_lastProgress).TotalSeconds>15)throw new TimeoutException("背景窗口失效");
                    return;
                }
                _requestedSize=default;
                LogBg($"HWND {_sourceHandle}");
            }
            if(IsIconic(_sourceHandle))ShowWindowAsync(_sourceHandle,4);
            if(_requestedSize==default || !IsWindowVisible(_sourceHandle) ||
                !GetWindowRect(_sourceHandle,out var bounds) || bounds.R>GetSystemMetrics(76))
            {
                Align(force:true);
                if(Stopwatch.GetElapsedTime(_start).TotalSeconds>90 && _requestedSize==default)throw new TimeoutException("背景窗口不可用");
                return;
            }
            if(_wgc==null)
            {
                var dispatcher=DispatcherQueue;
                WgcBackground? capture=null;
                capture=new WgcBackground(LiveBackground,ex=>dispatcher.TryEnqueue(()=>
                {
                    if(_source==source && _wgc==capture)RetryCapture(ex);
                }));
                _wgc=capture;
                _lastFrame=0;
                _lastProgress=Stopwatch.GetTimestamp();
                try { capture.Start(_sourceHandle); }
                catch(Exception ex){RetryCapture(ex);}
                return;
            }
            long frames=Interlocked.Read(ref _wgc.Frames);
            if(frames!=_lastFrame)
            {
                _lastProgress=Stopwatch.GetTimestamp();
                if(frames>=3 && _lastFrame<3)
                {
                    if(!_liveBackdrop)SetLive(true);
                    LogBg($"LIVE {source.Id} {frames}");
                }
                _lastFrame=frames;
                if(frames>=60)_captureRetries=0;
            }
            else if(Stopwatch.GetElapsedTime(_lastProgress).TotalSeconds>5)
                RetryCapture(new TimeoutException("背景画面停止更新"));
        }
        catch(Exception ex){if(_source==source)FailBg(ex);}
    }
    void FailBg(Exception error){LogBg("ERROR "+error); StopBackground();ShowStatus("背景切换失败："+error.Message);}
    void StopBackground(bool closing=false)
    {
        if(closing)_closingBackground=true;
        if(_backgroundStopping)return;
        if(_source==null&&_wgc==null)return;
        _backgroundStopping=true;
        UeCinemaBtn.IsEnabled=false;
        AppWindow.Changed-=Follow;
        if(_resizeHost!=0 && _resizeProc!=null)RemoveWindowSubclass(_resizeHost,_resizeProc,ResizeId);
        _resizeHost=0;
        _inMoveSize=false;
        if(_resizeTimer!=null){_resizeTimer.Stop();_resizeTimer.Tick-=ResizeSource;_resizeTimer=null;}
        _requestedSize=default;
        if(_sourceMonitor!=null){_sourceMonitor.Stop();_sourceMonitor.Tick-=CheckSource;_sourceMonitor=null;}
        var process=_source;_source=null;
        ReleaseCapture();
        if(process!=null && Owned(_sourceHandle,process))PostMessage(_sourceHandle,0x0010,0,0);
        _sourceHandle=0;
        if(!closing)SetLive(false);
        if(process==null){_backgroundStopping=false;UeCinemaBtn.IsEnabled=true;return;}
        var dispatcher=DispatcherQueue;
        void WaitForOwnedProcess()
        {
            bool exited=false;
            try
            {
                if(!process.WaitForExit(2500))process.Kill(entireProcessTree:true);
                exited=process.WaitForExit(1500);
            }
            catch(Exception ex){LogBg(ex.ToString());exited=process.HasExited;}
            if(exited)LogBg($"EXIT {process.Id}");
            if(closing){process.Dispose();return;}
            if(!dispatcher.TryEnqueue(()=>
            {
                if(exited || _closingBackground)process.Dispose();
                if(_closingBackground)return;
                if(!exited){_source=process;UeState.Text="重试关闭";ShowStatus("背景进程尚未退出，请重试关闭");}
                _backgroundStopping=false;
                UeCinemaBtn.IsEnabled=true;
            }))process.Dispose();
        }
        if(closing)WaitForOwnedProcess();
        else new Thread(WaitForOwnedProcess){Name="Lyra background shutdown",IsBackground=false}.Start();
    }
}
