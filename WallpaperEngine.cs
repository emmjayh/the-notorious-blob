using System.Text;

namespace LavaLamp;

/// <summary>Finds the window behind the desktop icons that a wallpaper can live in.</summary>
internal static class DesktopHost
{
    public readonly record struct Host(IntPtr Parent, IntPtr InsertAfter, bool Layered, string Mode);

    public static Host? Find()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman == IntPtr.Zero) return null;

        // Ask Explorer to split the wallpaper into its own WorkerW (the trick all live-wallpaper apps use).
        Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), Native.SMTO_NORMAL, 1000, out _);
        Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, Native.SMTO_NORMAL, 1000, out _);

        IntPtr defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView != IntPtr.Zero)
        {
            // Windows 11 24H2+: the icon view stays inside Progman. The wallpaper must be a layered child of Progman
            // placed directly below SHELLDLL_DefView (and above the static wallpaper WorkerW).
            return new Host(progman, defView, true, "Progman child (Win11 24H2+ layout)");
        }

        // Classic layout: the WorkerW that follows the top-level window hosting SHELLDLL_DefView.
        IntPtr worker = IntPtr.Zero;
        Native.EnumWindows((h, _) =>
        {
            if (Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                IntPtr w = Native.FindWindowEx(IntPtr.Zero, h, "WorkerW", null);
                if (w != IntPtr.Zero) worker = w;
            }
            return true;
        }, IntPtr.Zero);
        if (worker != IntPtr.Zero) return new Host(worker, IntPtr.Zero, false, "WorkerW child (classic layout)");
        return null; // Never use an unverified layer that could cover the desktop icons.
    }

    /// <summary>True when the screen point is over the bare desktop (not over an app window or the taskbar).</summary>
    public static bool IsDesktopAt(Native.POINT pt)
    {
        IntPtr h = Native.WindowFromPoint(pt);
        if (h == IntPtr.Zero) return false;
        IntPtr root = Native.GetAncestor(h, Native.GA_ROOT);
        string cls = Native.ClassOf(root == IntPtr.Zero ? h : root);
        return cls == "Progman" || cls == "WorkerW";
    }
}

/// <summary>Window class + OpenGL context creation shared by wallpaper, windowed and snapshot modes.</summary>
internal static class GlSurface
{
    public const string ClassName = "LavaLampSurface";
    public const string LayeredClass = "LavaLampLayeredSurface";
    private static Native.WndProcDelegate? s_proc;
    public static IntPtr CreateHidden() => Native.CreateWindowEx(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE,
        ClassName, "LavaLamp GL buffer", Native.WS_POPUP, 0, 0, 32, 32,
        IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);

    public static void EnsureClass()
    {
        if (s_proc != null) return;
        s_proc = WndProc;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.WNDCLASSEX>(),
            style = Native.CS_OWNDC | Native.CS_HREDRAW | Native.CS_VREDRAW,
            lpfnWndProc = System.Runtime.InteropServices.Marshal.GetFunctionPointerForDelegate(s_proc),
            hInstance = Native.GetModuleHandle(null),
            hCursor = Native.LoadCursor(IntPtr.Zero, new IntPtr(32512)),
            lpszClassName = ClassName,
        };
        Register(ref wc);
        // Windows explicitly disallows WS_EX_LAYERED on a CS_OWNDC class.
        wc.style = Native.CS_HREDRAW | Native.CS_VREDRAW;
        wc.lpszClassName = LayeredClass;
        Register(ref wc);
    }

    static void Register(ref Native.WNDCLASSEX wc)
    {
        if (Native.RegisterClassEx(ref wc) == 0)
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
    }

    static IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
    {
        bool child = ((long)Native.GetWindowLongPtr(h, Native.GWL_STYLE) & Native.WS_CHILD) != 0;
        switch (msg)
        {
            case Native.WM_ERASEBKGND: return new IntPtr(1);
            case Native.WM_PAINT: Native.ValidateRect(h, IntPtr.Zero); return IntPtr.Zero;
            case Native.WM_NCHITTEST when child: return new IntPtr(Native.HTTRANSPARENT);
            case Native.WM_MOUSEACTIVATE when child: return new IntPtr(Native.MA_NOACTIVATE);
            case Native.WM_CLOSE: Native.DestroyWindow(h); return IntPtr.Zero;
        }
        return Native.DefWindowProc(h, msg, w, l);
    }

    public static bool CreateContext(IntPtr hwnd, out IntPtr hdc, out IntPtr ctx, out string error)
    {
        error = ""; ctx = IntPtr.Zero;
        hdc = Native.GetDC(hwnd);
        if (hdc == IntPtr.Zero) { error = "GetDC failed"; return false; }
        var pfd = new Native.PIXELFORMATDESCRIPTOR
        {
            nSize = (ushort)System.Runtime.InteropServices.Marshal.SizeOf<Native.PIXELFORMATDESCRIPTOR>(),
            nVersion = 1,
            dwFlags = Native.PFD_DRAW_TO_WINDOW | Native.PFD_SUPPORT_OPENGL | Native.PFD_DOUBLEBUFFER | Native.PFD_SUPPORT_COMPOSITION,
            iPixelType = 0,
            cColorBits = 32,
            cAlphaBits = 8,
        };
        int fmt = Native.ChoosePixelFormat(hdc, ref pfd);
        if (fmt == 0 || !Native.SetPixelFormat(hdc, fmt, ref pfd)) { error = "SetPixelFormat failed"; return false; }
        ctx = GL.wglCreateContext(hdc);
        if (ctx == IntPtr.Zero) { error = "wglCreateContext failed"; return false; }
        if (!GL.wglMakeCurrent(hdc, ctx)) { error = "wglMakeCurrent failed"; return false; }
        return true;
    }
}

/// <summary>
/// Runs on its own thread: owns one wallpaper window + GL context + simulation per monitor, pumps their messages,
/// tracks the mouse, pauses when the desktop is covered, and paces frames.
/// </summary>
internal sealed class WallpaperEngine : IDisposable
{
    sealed class Lamp
    {
        public string Device = "";
        public Native.RECT Bounds, Work;
        public int Orientation, Refresh = 60;
        public IntPtr Hwnd, GlHwnd, Hdc, Ctx;
        public bool Layered, Presented, Transparent;
        public IntPtr TintWindow;
        public SmoothDesktopSurface? Smooth;
        public bool UseSmooth;
        public LavaSettings? TintSettings;
        public readonly byte[] TintPixels = new byte[128*80*4];
        public byte[] Pixels = Array.Empty<byte>();
        public int Warnings;
        public LavaRenderer? Renderer;
        public LavaSim Sim = null!;
        public bool Occluded;
        public double LastFrameAt=-1, NextFrameAt=-1;
        public int LastFrameCap, PresentedFrames;
        public bool HadMouse;
        public System.Numerics.Vector2 LastMouse, MouseVel;
        public int W => Bounds.Width;
        public int H => Bounds.Height;
    }

    readonly SettingsStore _store;
    readonly bool _windowed;
    readonly List<Lamp> _lamps = new();
    readonly Dictionary<string, (LavaSim sim, int orientation)> _sims = new();
    readonly System.Collections.Concurrent.ConcurrentQueue<Action> _queue = new();
    Thread? _thread;
    volatile bool _running;
    int _rebuildRequested = 1;
    double _retryAt = -1;
    IntPtr _hostParent;
    bool _reportedError, _transparentDesktop;
    bool _smoothAllowed = Environment.GetEnvironmentVariable("LAVALAMP_SMOOTH_ALPHA") != "0";

    public volatile bool Paused;
    public event Action<string>? Error;
    public event Action? WindowClosed;
    public string Status { get; private set; } = "Starting";

    public WallpaperEngine(SettingsStore store, bool windowed)
    {
        _store = store;
        _windowed = windowed;
    }

    public void Start()
    {
        _running = true;
        _thread = new Thread(Run) { IsBackground = true, Name = "LavaLamp Render", Priority = ThreadPriority.BelowNormal };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public void RequestRebuild() => Interlocked.Exchange(ref _rebuildRequested, 1);

    public void Shake() => _queue.Enqueue(() => { foreach (var l in _lamps) l.Sim.Shake(); });

    /// <summary>Simulates physically turning the lamp (same effect as rotating the monitor).</summary>
    public void Turn(int quarterTurnsCW) => _queue.Enqueue(() =>
    {
        foreach (var l in _lamps) l.Sim.Reconfigure(l.W, l.H, quarterTurnsCW);
    });

    // ------------------------------------------------------------------ thread

    void Run()
    {
        Native.timeBeginPeriod(1);
        try
        {
            GlSurface.EnsureClass();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double nextOcc = 0, nextHealth = 1;
            bool onBattery = false;
            bool logPace = Environment.GetEnvironmentVariable("LAVALAMP_LOG_PACING") == "1";
            double paceAt = 7.0;

            while (_running)
            {
                Pump();
                while (_queue.TryDequeue(out var a)) { try { a(); } catch (Exception ex) { Log.Write("Queued action failed: " + ex); } }

                double now = clock.Elapsed.TotalSeconds;
                bool modeChanged = !_windowed && _lamps.Count>0 && (_store.Current.BackgroundOpacity < .999f) != _transparentDesktop;
                if (Interlocked.Exchange(ref _rebuildRequested, 0) == 1 || modeChanged || (_retryAt > 0 && now >= _retryAt))
                {
                    _retryAt = -1;
                    Rebuild(now);
                }

                var s = _store.Current;
                if (now >= nextOcc) { UpdateOcclusion(); onBattery = Native.OnBattery(); nextOcc = now + 0.75; }
                if (now >= nextHealth) { CheckHealth(now); nextHealth = now + 1.0; }

                double wake = now+.125;
                int target = Math.Clamp(s.MaxFps,10,360);
                if (s.BatterySaver && onBattery) target = Math.Min(target,30);
                if (!Paused && _lamps.Count > 0)
                {
                    Native.GetCursorPos(out var cursor);
                    bool overDesk = !s.MouseOnlyOverDesktop || _windowed || DesktopHost.IsDesktopAt(cursor);
                    foreach (var l in _lamps)
                    {
                        if (l.Renderer == null) continue;
                        if (_windowed) SyncWindowedBounds(l);
                        if (l.Presented && l.Occluded && s.PauseWhenCovered && !_windowed && (!l.Transparent || ReferenceEquals(l.TintSettings,s)))
                        { l.HadMouse = false; l.LastFrameAt=l.NextFrameAt=-1; continue; }
                        int cap=Math.Min(target,Math.Max(10,l.Refresh));
                        double period=1.0/cap;
                        if(l.LastFrameCap!=cap) { l.LastFrameCap=cap; l.NextFrameAt=now; }
                        if (now+.00035 < l.NextFrameAt) { wake=Math.Min(wake,l.NextFrameAt); continue; }
                        float dt=(float)(l.LastFrameAt<0 ? period : Math.Clamp(now-l.LastFrameAt,0.0,.1));
                        l.LastFrameAt=now;
                        l.NextFrameAt=l.NextFrameAt<0 || now-l.NextFrameAt>period*.75 ? now+period : l.NextFrameAt+period;
                        wake=Math.Min(wake,l.NextFrameAt);
                        var mouse = TrackMouse(l, cursor, overDesk, dt);
                        l.Sim.Step(dt, s, mouse);
                        if (!GL.wglMakeCurrent(l.Hdc, l.Ctx)) { RequestRebuild(); continue; }
                        try
                        {
                            if (l.Transparent)
                            {
                                if(l.UseSmooth) PresentSmooth(l,s,mouse,(float)now);
                                else PresentTransparent(l,s,mouse,(float)now);
                            }
                            else if (l.Layered) PresentLayered(l, s, mouse, (float)now);
                            else
                            {
                                l.Renderer.Present(l.Sim, s, mouse, l.W, l.H, (float)now);
                                if (!Native.SwapBuffers(l.Hdc)) throw new InvalidOperationException("OpenGL SwapBuffers failed.");
                            }
                            l.Warnings = 0;
                            if(logPace) l.PresentedFrames++;
                            if (!l.Presented)
                            {
                                l.Presented = true;
                                Log.Write($"First frame presented: {l.Device}, {(l.UseSmooth ? "smooth transparent" : l.Transparent ? "clean keyed" : l.Layered ? "layered" : "direct")}, {l.W}x{l.H}");
                            }
                        }
                        catch (Exception ex)
                        {
                            if (l.Warnings++ == 0) Fail("Render failed: " + ex.Message);
                            if(l.UseSmooth)
                            {
                                _smoothAllowed=false;
                                Log.Write("Smooth composition unavailable; switching to clean-edge compatibility mode.");
                                RequestRebuild();
                            }
                            else if (l.Warnings == 3) RequestRebuild();
                        }
                    }
                }
                else if (Paused)
                {
                    foreach(var l in _lamps) { l.LastFrameAt=l.NextFrameAt=-1; l.HadMouse=false; }
                }
                if (logPace && now >= paceAt)
                {
                    logPace = false;
                    foreach (var lamp in _lamps)
                        Log.Write($"Seven-second pacing check: {lamp.Device}, monitor {lamp.Refresh}Hz, target {lamp.LastFrameCap}fps, {lamp.PresentedFrames} frames, covered={lamp.Occluded}");
                }
                double wait = wake-clock.Elapsed.TotalSeconds;
                if (wait > 0.0005)
                    Native.MsgWaitForMultipleObjectsEx(0, IntPtr.Zero, (uint)Math.Max(1, wait * 1000.0), Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Render thread crashed: " + ex);
            Error?.Invoke("The wallpaper renderer stopped: " + ex.Message);
        }
        finally
        {
            DestroyLamps();
            Native.timeEndPeriod(1);
        }
    }

    static void Pump()
    {
        while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE))
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    MouseInput TrackMouse(Lamp l, Native.POINT pt, bool overDesk, float dt)
    {
        var b = l.Bounds;
        bool inside = pt.X >= b.Left && pt.X < b.Right && pt.Y >= b.Top && pt.Y < b.Bottom;
        if (!inside || !overDesk || dt <= 0)
        {
            l.HadMouse = false;
            return default;
        }
        float unit = Math.Max(1, Math.Min(b.Width, b.Height));
        var pos = new System.Numerics.Vector2((pt.X - b.Left) / unit, (b.Bottom - pt.Y) / unit);
        if (!l.HadMouse) { l.LastMouse = pos; l.MouseVel = default; l.HadMouse = true; }
        var raw = (pos - l.LastMouse) / dt;
        l.MouseVel = System.Numerics.Vector2.Lerp(l.MouseVel, raw, 0.5f);
        var m = new MouseInput { Active = true, Pos = pos, Prev = l.LastMouse, Vel = l.MouseVel };
        l.LastMouse = pos;
        return m;
    }

    // ------------------------------------------------------------------ windows

    void Rebuild(double now)
    {
        DestroyLamps();
        var monitors = Native.GetMonitors();
        if (monitors.Count == 0) { _retryAt = now + 2; return; }

        DesktopHost.Host? host = null;
        if (!_windowed)
        {
            host = DesktopHost.Find();
            if (host == null)
            {
                Status = "Waiting for Explorer";
                Log.Write("Desktop host not found, retrying");
                _retryAt = now + 2;
                return;
            }
            _hostParent = host.Value.Parent;
            Log.Write($"Attaching to desktop via {host.Value.Mode}");
        }

        if (_windowed)
        {
            var prim = monitors[0];
            int w = 1280, h = 720;
            IntPtr hwnd = Native.CreateWindowEx(0, GlSurface.ClassName, "Lava Lamp (preview window)",
                Native.WS_OVERLAPPEDWINDOW | Native.WS_VISIBLE, prim.Bounds.Left + 120, prim.Bounds.Top + 120, w, h,
                IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
            var lamp = new Lamp { Device = "windowed", Hwnd = hwnd, Refresh = prim.Refresh };
            SyncWindowedBounds(lamp, force: true);
            lamp.Sim = GetSim(lamp.Device, lamp.W, lamp.H, 0);
            if (InitGl(lamp)) _lamps.Add(lamp);
        }
        else
        {
            var h = host!.Value;
            bool transparent = _store.Current.BackgroundOpacity < .999f;
            _transparentDesktop = transparent;
            bool layered = h.Layered || transparent;
            bool useSmooth=transparent && _smoothAllowed;
            foreach (var mon in monitors)
            {
                var b = mon.Bounds;
                var origin = new Native.POINT { X = b.Left, Y = b.Top };
                Native.ScreenToClient(h.Parent, ref origin);
                uint ex = Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT |
                    (layered ? Native.WS_EX_LAYERED : 0) | (useSmooth?Native.WS_EX_NOREDIRECTIONBITMAP:0u);
                IntPtr tint=IntPtr.Zero;
                if(transparent && !useSmooth)
                {
                    tint=Native.CreateWindowEx(ex,GlSurface.LayeredClass,"LavaLamp Tint "+mon.Device,
                        Native.WS_CHILD|Native.WS_CLIPSIBLINGS|Native.WS_CLIPCHILDREN,
                        origin.X,origin.Y,b.Width,b.Height,h.Parent,IntPtr.Zero,Native.GetModuleHandle(null),IntPtr.Zero);
                    if(tint==IntPtr.Zero ||
                        (h.InsertAfter!=IntPtr.Zero && !Native.SetWindowPos(tint,h.InsertAfter,0,0,0,0,
                            Native.SWP_NOMOVE|Native.SWP_NOSIZE|Native.SWP_NOACTIVATE)))
                    {
                        if(tint!=IntPtr.Zero)Native.DestroyWindow(tint);
                        Fail("Couldn't place the wallpaper tint behind the desktop icons.");
                        continue;
                    }
                }
                IntPtr hwnd = Native.CreateWindowEx(ex, layered ? GlSurface.LayeredClass : GlSurface.ClassName, "LavaLamp " + mon.Device,
                    Native.WS_CHILD | Native.WS_CLIPSIBLINGS | Native.WS_CLIPCHILDREN,
                    origin.X, origin.Y, b.Width, b.Height, h.Parent, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    if(tint!=IntPtr.Zero)Native.DestroyWindow(tint);
                    Log.Write("CreateWindowEx failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                    continue;
                }
                if ((layered && !Native.SetLayeredWindowAttributes(hwnd,transparent&&!useSmooth?Native.LampKey:0u,255,
                    transparent&&!useSmooth?Native.LWA_COLORKEY:Native.LWA_ALPHA)) ||
                    h.InsertAfter != IntPtr.Zero &&
                    !Native.SetWindowPos(hwnd, h.InsertAfter, 0, 0, 0, 0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE))
                {
                    Fail("Couldn't place Lava Lamp safely behind the desktop icons.");
                    if(tint!=IntPtr.Zero)Native.DestroyWindow(tint);
                    Native.DestroyWindow(hwnd);
                    continue;
                }

                var lamp = new Lamp
                {
                    Device = mon.Device, Hwnd = hwnd, Bounds = b, Work = mon.Work, Layered = layered, Transparent = transparent, TintWindow=tint, UseSmooth=useSmooth,
                    Orientation = mon.Orientation, Refresh = mon.Refresh,
                };
                lamp.Sim = GetSim(mon.Device, b.Width, b.Height, mon.Orientation);
                if (InitGl(lamp)) { Native.ShowWindow(hwnd, 4 /* SW_SHOWNOACTIVATE */); _lamps.Add(lamp); }
                Log.Write($"Lamp {mon.Device} {b} orientation={mon.Orientation * 90}deg {mon.Refresh}Hz at client ({origin.X},{origin.Y})");
            }
        }
        Status = _lamps.Count > 0 ? $"Running on {_lamps.Count} display(s)" : "No displays";
        UpdateOcclusion();
    }

    LavaSim GetSim(string device, int w, int h, int orientation)
    {
        if (_sims.TryGetValue(device, out var entry))
        {
            int turns = 0;
            if (_store.Current.ReactToRotation) turns = ((orientation - entry.orientation) % 4 + 4) % 4;
            entry.sim.Reconfigure(w, h, turns);
            if (turns != 0)
            {
                Log.Write($"{device}: display rotated by {turns * 90} degrees - sloshing the lava");
                entry.sim.Shake(0.35f);
            }
            _sims[device] = (entry.sim, orientation);
            return entry.sim;
        }
        var sim = new LavaSim(w, h, device.GetHashCode() ^ Environment.TickCount);
        _sims[device] = (sim, orientation);
        return sim;
    }

    bool InitGl(Lamp l)
    {
        l.GlHwnd = l.Layered ? GlSurface.CreateHidden() : l.Hwnd;
        string err = "Couldn't create an OpenGL window.";
        if (l.GlHwnd == IntPtr.Zero || !GlSurface.CreateContext(l.GlHwnd, out l.Hdc, out l.Ctx, out err))
        {
            Fail("OpenGL setup failed: " + err);
            DestroyLamp(l);
            return false;
        }
        try
        {
            l.Renderer = new LavaRenderer();
            l.Renderer.Init();
            unsafe { if (GL.SwapIntervalEXT != null) GL.SwapIntervalEXT(0); }
            Log.Write($"GL: {GL.GetString(GL.RENDERER)} / {GL.GetString(GL.VERSION)}");
            return true;
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
            DestroyLamp(l);
            return false;
        }
    }

    void Fail(string msg)
    {
        Log.Write(msg);
        if (_reportedError) return;
        _reportedError = true;
        Error?.Invoke(msg);
    }

    static unsafe void PresentSmooth(Lamp l,LavaSettings s,in MouseInput mouse,float now)
    {
        float scale=Math.Clamp(s.RenderScale,.25f,1f);
        int w=Math.Max(16,(int)(l.W*scale)), h=Math.Max(16,(int)(l.H*scale));
        if(l.Smooth is null||l.Smooth.Width!=w||l.Smooth.Height!=h)
        {
            l.Smooth?.Dispose();
            l.Smooth=new SmoothDesktopSurface(l.Hwnd,w,h,l.W,l.H);
        }
        int bytes=checked(w*h*4);
        if(l.Pixels.Length!=bytes)l.Pixels=new byte[bytes];
        fixed(byte* pixels=l.Pixels)
        {
            l.Renderer!.ReadDesktopPass(l.Sim,s,mouse,w,h,now,(IntPtr)pixels,3);
            l.Smooth.Present((IntPtr)pixels);
        }
        l.TintSettings=s;
    }

    static unsafe void PresentTransparent(Lamp l,LavaSettings s,in MouseInput mouse,float now)
    {
        if(!ReferenceEquals(l.TintSettings,s))
        {
            byte opacity=(byte)Math.Clamp((int)MathF.Round(s.BackgroundOpacity*255),0,255);
            if(opacity==0)Native.ShowWindow(l.TintWindow,Native.SW_HIDE);
            else
            {
                if(!Native.SetLayeredWindowAttributes(l.TintWindow,0,opacity,Native.LWA_ALPHA))
                    throw new InvalidOperationException("Windows rejected the selected background opacity.");
                Native.ShowWindow(l.TintWindow,4 /* SW_SHOWNOACTIVATE */);
                fixed(byte* pix=l.TintPixels)
                {
                    l.Renderer!.ReadDesktopPass(l.Sim,s,default,128,80,now,(IntPtr)pix,2);
                    DrawDib(l.TintWindow,l.W,l.H,128,80,(IntPtr)pix);
                }
            }
            l.TintSettings=s;
        }
        float scale=Math.Clamp(s.RenderScale,.25f,1f);
        int w=Math.Max(16,(int)(scale*l.W)),h=Math.Max(16,(int)(scale*l.H));
        int length=checked(w*h*4);
        if(l.Pixels.Length!=length)l.Pixels=new byte[length];
        fixed(byte* pix=l.Pixels)
        {
            l.Renderer!.ReadDesktopPass(l.Sim,s,mouse,w,h,now,(IntPtr)pix,1);
            DrawDib(l.Hwnd,l.W,l.H,w,h,(IntPtr)pix);
        }
    }

    internal static void DrawDib(IntPtr hwnd,int width,int height,int w,int h,IntPtr bits)
    {
        var info=new Native.BITMAPINFO{Size=40,Width=w,Height=h,Planes=1,BitCount=32};
        IntPtr dc=Native.GetDC(hwnd);
        if(dc==IntPtr.Zero)throw new InvalidOperationException("Wallpaper has no drawing surface.");
        try
        {
            Native.SetStretchBltMode(dc,3);
            if(Native.StretchDIBits(dc,0,0,width,height,0,0,w,h,bits,ref info,0,0x00CC0020u)<=0)
                throw new InvalidOperationException("Windows rejected the wallpaper bitmap.");
        }
        finally { Native.ReleaseDC(hwnd,dc); }
    }

    static unsafe void PresentLayered(Lamp l, LavaSettings s, in MouseInput mouse, float now)
    {
        float scale = Math.Clamp(s.RenderScale, .25f, 1f);
        int w = Math.Max(16, (int)(l.W * scale)), h = Math.Max(16, (int)(l.H * scale));
        int bytes = checked(w * h * 4);
        if (l.Pixels.Length != bytes) l.Pixels = new byte[bytes];
        var info = new Native.BITMAPINFO { Size = 40, Width = w, Height = h, Planes = 1, BitCount = 32 };
        IntPtr dest = Native.GetDC(l.Hwnd);
        if (dest == IntPtr.Zero) throw new InvalidOperationException("Wallpaper window has no drawing surface.");
        try
        {
            fixed (byte* bits = l.Pixels)
            {
                l.Renderer!.ReadFrame(l.Sim, s, mouse, w, h, now, (IntPtr)bits);
                Native.SetStretchBltMode(dest, 3);
                if (Native.StretchDIBits(dest, 0, 0, l.W, l.H, 0, 0, w, h,
                    (IntPtr)bits, ref info, 0, 0x00CC0020u) <= 0)
                    throw new InvalidOperationException("Windows rejected the layered wallpaper frame.");
            }
        }
        finally { Native.ReleaseDC(l.Hwnd, dest); }
    }

    void SyncWindowedBounds(Lamp l, bool force = false)
    {
        if (!Native.GetClientRect(l.Hwnd, out var rc)) return;
        var tl = new Native.POINT { X = 0, Y = 0 };
        Native.ClientToScreen(l.Hwnd, ref tl);
        var nb = new Native.RECT { Left = tl.X, Top = tl.Y, Right = tl.X + Math.Max(rc.Width, 16), Bottom = tl.Y + Math.Max(rc.Height, 16) };
        bool resized = nb.Width != l.Bounds.Width || nb.Height != l.Bounds.Height;
        l.Bounds = nb;
        l.Work = nb;
        if (resized && !force && l.Sim != null) l.Sim.Reconfigure(nb.Width, nb.Height, 0);
    }

    void DestroyLamp(Lamp l)
    {
        l.Smooth?.Dispose();
        l.Smooth=null;
        if(l.TintWindow!=IntPtr.Zero && Native.IsWindow(l.TintWindow)) Native.DestroyWindow(l.TintWindow);
        l.TintWindow=IntPtr.Zero;
        if (l.Ctx != IntPtr.Zero)
        {
            GL.wglMakeCurrent(l.Hdc, l.Ctx);
            try { l.Renderer?.Dispose(); } catch { }
            GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            GL.wglDeleteContext(l.Ctx);
            l.Ctx = IntPtr.Zero;
        }
        if (l.Hdc != IntPtr.Zero) { Native.ReleaseDC(l.GlHwnd, l.Hdc); l.Hdc = IntPtr.Zero; }
        if (l.GlHwnd != IntPtr.Zero && l.GlHwnd != l.Hwnd && Native.IsWindow(l.GlHwnd))
            Native.DestroyWindow(l.GlHwnd);
        l.GlHwnd = IntPtr.Zero;
        if (l.Hwnd != IntPtr.Zero && Native.IsWindow(l.Hwnd)) Native.DestroyWindow(l.Hwnd);
        l.Hwnd = IntPtr.Zero;
        l.Renderer = null;
    }

    void DestroyLamps()
    {
        foreach (var l in _lamps) DestroyLamp(l);
        _lamps.Clear();
    }

    void CheckHealth(double now)
    {
        if (_windowed)
        {
            if (_lamps.Count > 0 && !Native.IsWindow(_lamps[0].Hwnd)) { _running = false; WindowClosed?.Invoke(); }
            return;
        }
        bool broken = _lamps.Count == 0 && _retryAt < 0;
        if (_hostParent != IntPtr.Zero && !Native.IsWindow(_hostParent)) broken = true;
        foreach (var l in _lamps) if (!Native.IsWindow(l.Hwnd)) broken = true;
        if (broken)
        {
            Log.Write("Wallpaper host lost (Explorer restarted?) - reattaching");
            foreach (var l in _lamps) l.Hwnd = Native.IsWindow(l.Hwnd) ? l.Hwnd : IntPtr.Zero;
            _retryAt = now + 1.5;
            DestroyLamps();
        }
    }

    // ------------------------------------------------------------------ occlusion

    void UpdateOcclusion()
    {
        if (_windowed) return;
        bool secure = Native.SecureDesktopActive();
        foreach (var l in _lamps) l.Occluded = secure;
        if (secure || _lamps.Count == 0) return;

        var sb = new StringBuilder(64);
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            long ex = (long)Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_TRANSPARENT) != 0 && (ex & Native.WS_EX_LAYERED) != 0) return true;   // click-through overlays
            sb.Clear();
            Native.GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, 16) != 0)
                Native.GetWindowRect(h, out r);
            foreach (var l in _lamps)
            {
                var w = l.Work;
                if (r.Left <= w.Left + 2 && r.Top <= w.Top + 2 && r.Right >= w.Right - 2 && r.Bottom >= w.Bottom - 2)
                    l.Occluded = true;
            }
            return true;
        }, IntPtr.Zero);
    }

    public void Dispose()
    {
        _running = false;
        _thread?.Join(3000);
    }
}
