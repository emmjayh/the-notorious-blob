namespace LavaLamp;

/// <summary>Reusable premultiplied BGRA surface for real per-pixel Windows composition.</summary>
internal sealed class AlphaDesktopSurface : IDisposable
{
    IntPtr _dc, _bitmap, _previous;
    readonly Native.SIZE _size;
    public IntPtr Bits { get; }
    public AlphaDesktopSurface(int width, int height)
    {
        _size = new Native.SIZE { X = width, Y = height };
        try
        {
            _dc = Native.CreateCompatibleDC(IntPtr.Zero);
            if (_dc == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            var info = new Native.BITMAPINFO { Size = 40, Width = width, Height = height, Planes = 1, BitCount = 32 };
            _bitmap = Native.CreateDIBSection(_dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            Bits = bits;
            _previous = Native.SelectObject(_dc,_bitmap);
            if (_previous == IntPtr.Zero || _previous == new IntPtr(-1)) throw new System.ComponentModel.Win32Exception();
        }
        catch { Dispose(); throw; }
    }

    public void Present(IntPtr window)
    {
        var size = _size;
        var src = new Native.POINT();
        var blend = new Native.BLENDFUNCTION { SourceConstantAlpha=255, AlphaFormat=1 };
        if (!Native.UpdateLayeredWindow(window,IntPtr.Zero,IntPtr.Zero,ref size,_dc,ref src,0,ref blend,2))
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),"Transparent wallpaper presentation failed.");
    }

    public void Dispose()
    {
        if (_dc != IntPtr.Zero && _previous != IntPtr.Zero && _previous != new IntPtr(-1)) Native.SelectObject(_dc,_previous);
        if (_bitmap != IntPtr.Zero) { Native.DeleteObject(_bitmap); _bitmap=IntPtr.Zero; }
        if (_dc != IntPtr.Zero) { Native.DeleteDC(_dc); _dc=IntPtr.Zero; }
    }
}
