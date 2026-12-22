using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WinUIGui;

internal static class BackgroundLaunch
{
    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfo
    {
        public int cb;
        public nint reserved,desktop,title;
        public uint x,y,width,height,xChars,yChars,fill,flags;
        public ushort show,reserved2;
        public nint data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {public nint process,thread;public int pid,tid;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string app,StringBuilder cmd,nint p,nint t,bool inherit,uint flags,nint env,string current,ref StartupInfo si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    internal static Process Start(string exe)
    {
        // Start outside every monitor. The renderer also enforces this during native moves.
        int left=GetSystemMetrics(76)-8192, top=GetSystemMetrics(77);
        var si=new StartupInfo{cb=Marshal.SizeOf<StartupInfo>(),flags=1,show=4};
        var cmd=new StringBuilder($"\"{exe}\" -LyraBackground -windowed -ForceRes -ResX=1600 -ResY=900 -WinX={left} -WinY={top} -NoFocus -NoSound -NoSplash -Unattended -NoScreenMessages");
        if(!CreateProcess(exe,cmd,0,0,false,0,0,Path.GetDirectoryName(exe)!,ref si,out var pi))throw new Win32Exception();
        try {return Process.GetProcessById(pi.pid);}
        finally {CloseHandle(pi.thread);CloseHandle(pi.process);}
    }
}
