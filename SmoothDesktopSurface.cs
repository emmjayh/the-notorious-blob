using System.Runtime.InteropServices;

namespace LavaLamp;
internal sealed class SmoothDesktopSurface : IDisposable
{
    [DllImport("LavaComposition.dll")] static extern int LLCreateComposition(IntPtr hwnd,uint w,uint h,uint winW,uint winH,out IntPtr handle);
    [DllImport("LavaComposition.dll")] static extern int LLPresentComposition(IntPtr handle,IntPtr pixels,uint rowBytes);
    [DllImport("LavaComposition.dll")] static extern void LLFreeComposition(IntPtr handle);
    IntPtr _handle;
    public int Width { get; }
    public int Height { get; }
    public SmoothDesktopSurface(IntPtr hwnd,int w,int h,int winW,int winH)
    {
        Marshal.ThrowExceptionForHR(LLCreateComposition(hwnd,(uint)w,(uint)h,(uint)winW,(uint)winH,out _handle));
        Width=w;Height=h;
    }
    public void Present(IntPtr bits)=>Marshal.ThrowExceptionForHR(LLPresentComposition(_handle,bits,(uint)(Width*4)));
    public void Dispose(){ if(_handle!=IntPtr.Zero){LLFreeComposition(_handle);_handle=IntPtr.Zero;} }
}
