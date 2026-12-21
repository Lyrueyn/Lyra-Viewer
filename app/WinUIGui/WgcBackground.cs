using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Foundation;
using WinRT;

namespace WinUIGui;

internal sealed class WgcBackground : IDisposable
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICaptureFactory
    {
        [PreserveSig] int CreateForWindow(nint window, ref Guid id, out nint result);
    }
    private static GraphicsCaptureItem FromWindow(nint hwnd)
    {
        var factory = GraphicsCaptureItem.As<ICaptureFactory>();
        var id = new Guid("79c3f95b-31f7-4ec2-a464-632ef5d30760");
        Marshal.ThrowExceptionForHR(factory.CreateForWindow(hwnd, ref id, out var raw));
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(raw); }
        finally { Marshal.Release(raw); }
    }

    readonly CanvasDevice device=new();
    readonly CompositionGraphicsDevice graphics;
    readonly CompositionSurfaceBrush brush;
    readonly SpriteVisual layer;
    readonly Grid host;
    readonly object gate=new();
    readonly Action<Exception> failure;
    GraphicsCaptureItem? item;
    GraphicsCaptureSession? capture;
    Direct3D11CaptureFramePool? pool;
    CompositionDrawingSurface? surface;
    bool done;
    Windows.Graphics.SizeInt32 size;
    public long Frames;
    public readonly List<(long time,long source)> Samples = new();
    readonly bool trace = Environment.GetEnvironmentVariable("LYRA_TRACE_BACKGROUND")=="1";

    public WgcBackground(Grid host,Action<Exception> failure)
    {
        this.host=host;
        this.failure=failure;
        // The compositor follows the host's layout in the same commit, even if
        // the next full-resolution engine frame has not arrived yet.
        var compositor=ElementCompositionPreview.GetElementVisual(host).Compositor;
        graphics=CanvasComposition.CreateCompositionGraphicsDevice(compositor,device);
        brush=compositor.CreateSurfaceBrush();
        brush.Stretch=CompositionStretch.Fill;
        layer=compositor.CreateSpriteVisual();
        layer.RelativeSizeAdjustment=Vector2.One;
        layer.Brush=brush;
        ElementCompositionPreview.SetElementChildVisual(host,layer);
    }
    public void Start(nint hwnd)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("当前系统不支持捕获单个窗口");
        item = FromWindow(hwnd);
        size=item.Size;
        surface=graphics.CreateDrawingSurface(new Size(size.Width,size.Height),
            Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,
            Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
        brush.Surface=surface;
        pool=Direct3D11CaptureFramePool.CreateFreeThreaded(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
        pool.FrameArrived+=Frame;
        capture=pool.CreateCaptureSession(item);
        capture.IsCursorCaptureEnabled=false;
        capture.StartCapture();
    }
    void Frame(Direct3D11CaptureFramePool sender,object args)
    {
        try
        {
            lock(gate)
            {
                if(done) return;
                using(var frame=sender.TryGetNextFrame())
                {
                    if(frame==null || frame.ContentSize.Width<=0 || frame.ContentSize.Height<=0) return;
                    if(size.Width==frame.ContentSize.Width && size.Height==frame.ContentSize.Height)
                    {
                        using var image=CanvasBitmap.CreateFromDirect3D11Surface(device,frame.Surface);
                        // Capture and drawing surface are in physical pixels.
                        // Keep the previous image until a complete resized frame is available.
                        if(surface!.Size.Width!=size.Width || surface.Size.Height!=size.Height)
                            CanvasComposition.Resize(surface,new Size(size.Width,size.Height));
                        using (var draw=CanvasComposition.CreateDrawingSession(surface))
                            draw.DrawImage(image,new Rect(0,0,size.Width,size.Height));
                        Interlocked.Increment(ref Frames);
                        if(trace && Samples.Count<20000) Samples.Add((Stopwatch.GetTimestamp(),frame.SystemRelativeTime.Ticks));
                        return;
                    }
                    size=frame.ContentSize;
                }
                sender.Recreate(device,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
            }
        }
        catch(Exception error){failure(error);}
    }
    public void Dispose()
    {
        lock(gate) { if(done)return; done=true; }
        if(pool!=null)pool.FrameArrived-=Frame;
        capture?.Dispose();pool?.Dispose();
        ElementCompositionPreview.SetElementChildVisual(host,null);
        brush.Surface=null;
        layer.Dispose();brush.Dispose();surface?.Dispose();graphics.Dispose();device.Dispose();item=null;
    }
}
