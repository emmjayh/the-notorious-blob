using System.Drawing.Imaging;
using System.Numerics;

namespace LavaLamp;

internal static class Program
{
    const string InstanceName = @"Local\LavaLampWallpaper.Instance.v1";
    public const string ShowSettingsEventName = @"Local\LavaLampWallpaper.ShowSettings.v1";

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool diagnostic = args.Length > 0 && args[0] is "--snapshot" or "--snapshot-no-glass" or "--self-test" or "--desktop-status" or "--image-test" or "--perf-test" or "--alpha-test" or "--desktop-blend-proof" or "--desktop-layer-test" or "--smooth-alpha-proof";
        try
        {
            if (args.Length == 2 && args[0] is "--snapshot" or "--snapshot-no-glass")
            {
                RunSnapshot(Path.GetFullPath(args[1]), includeOuterGlass: args[0] == "--snapshot");
                return 0;
            }
            if (args.Length == 2 && args[0] == "--self-test")
            {
                RunSelfTest(Path.GetFullPath(args[1]));
                return 0;
            }
            if (args.Length == 2 && args[0] == "--desktop-status")
            {
                IntPtr progman = Native.FindWindow("Progman", null);
                var monitors = Native.GetMonitors();
                File.WriteAllText(Path.GetFullPath(args[1]), $"Explorer shell visible: {progman != IntPtr.Zero}; displays: {monitors.Count}.");
                return progman != IntPtr.Zero && monitors.Count > 0 ? 0 : 3;
            }
            if (args.Length == 2 && args[0] == "--image-test")
            {
                string report = Path.GetFullPath(args[1]);
                string folder = Path.Combine(Path.GetDirectoryName(report)!, "isolated-image-cache");
                Directory.CreateDirectory(folder);
                string art = Path.Combine(folder,"generated-test-only.png");
                using (var img = new Bitmap(320, 200, PixelFormat.Format32bppArgb))
                {
                    using var g = Graphics.FromImage(img);
                    g.Clear(Color.Transparent);
                    g.FillEllipse(Brushes.Gold,70,12,145,152);
                    g.FillRectangle(Brushes.DeepSkyBlue,138,65,172,86);
                    g.FillEllipse(Brushes.Pink,143,80,65,65);
                    img.Save(art, ImageFormat.Png);
                }
                string key = BlobImages.Import(art, folder);
                if (key != BlobImages.Import(art, folder)) throw new Exception("Image cache is not stable.");
                using var atlas = BlobImages.BuildAtlas(new[]{key, "..\bad"}, out var count, folder);
                if (count != 1 || atlas is null || atlas.GetPixel(4,4).A != 0)
                    throw new Exception("Atlas count, alpha, or path restriction failed.");
                string off = Path.ChangeExtension(report, ".off.png");
                string on = Path.ChangeExtension(report, ".on.png");
                RunSnapshot(off);
                RunSnapshot(on, imageIds: new[]{key}, imageDirectory: folder);
                File.WriteAllText(report, "PASS: imported and deduplicated PNG; preserved alpha; rejected invalid image ID; rendered before/after using the GPU.");
                return 0;
            }
            if (args.Length == 2 && args[0] == "--perf-test") { RunPerfTest(Path.GetFullPath(args[1])); return 0; }
            if (args.Length == 2 && args[0] == "--alpha-test") { RunAlphaTest(Path.GetFullPath(args[1])); return 0; }
            if (args.Length == 2 && args[0] == "--desktop-blend-proof") { RunDesktopBlendProof(Path.GetFullPath(args[1])); return 0; }
            if (args.Length == 2 && args[0] == "--desktop-layer-test") { TestDesktopLayerParameters(Path.GetFullPath(args[1])); return 0; }
            if (args.Length == 2 && args[0] == "--smooth-alpha-proof") { RunDesktopBlendProof(Path.GetFullPath(args[1]), true); return 0; }
            if (diagnostic) return 2;

            bool windowed = args.Contains("--preview", StringComparer.OrdinalIgnoreCase) ||
                args.Contains("--windowed", StringComparer.OrdinalIgnoreCase);
            using var instance = new Mutex(true, InstanceName, out bool first);
            if (!first)
            {
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    if (EventWaitHandle.TryOpenExisting(ShowSettingsEventName, out var show))
                    {
                        using (show) show.Set();
                        break;
                    }
                    Thread.Sleep(50);
                }
                return 0;
            }

            Application.ThreadException += (_, e) => Log.Write("Tray error: " + e.Exception);
            using var tray = new TrayApp(windowed);
            Application.Run(tray);
            return 0;
        }
        catch (Exception ex)
        {
            if (diagnostic && args.Length == 2)
            {
                try { File.WriteAllText(Path.GetFullPath(args[1]) + ".error.txt", ex.ToString()); } catch { }
            }
            else
            {
                Log.Write("Startup failed: " + ex);
                MessageBox.Show(ex.Message + "\n\nDetails: " + Path.Combine(SettingsStore.Folder, "lavalamp.log"),
                    "Lava Lamp couldn't start", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return 1;
        }
    }

    static void RunSnapshot(string path, bool includeOuterGlass = true, string[]? imageIds = null, string? imageDirectory = null)
    {
        const int w = 896, h = 504;
        GlSurface.EnsureClass();
        IntPtr hwnd = GlSurface.CreateHidden();
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("Could not create the OpenGL snapshot surface.");
        IntPtr dc = IntPtr.Zero, ctx = IntPtr.Zero;
        try
        {
            if (!GlSurface.CreateContext(hwnd, out dc, out ctx, out var error)) throw new InvalidOperationException(error);
            using var renderer = new LavaRenderer(imageDirectory);
            renderer.Init();
            var s = new LavaSettings { BlobImageIds = imageIds ?? Array.Empty<string>() };
            if (!includeOuterGlass) s.OuterGlassShine = 0f;
            var sim = new LavaSim(w, h, 56071);
            for (int i = 0; i < 540; i++) sim.Step(1f / 60, s, default);
            using var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var pix = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { renderer.ReadFrame(sim, s, default, w, h, 9f, pix.Scan0); }
            finally { bitmap.UnlockBits(pix); }
            bitmap.RotateFlip(RotateFlipType.RotateNoneFlipY);
            bitmap.Save(path, ImageFormat.Png);
        }
        finally
        {
            if (ctx != IntPtr.Zero) { GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); GL.wglDeleteContext(ctx); }
            if (dc != IntPtr.Zero) Native.ReleaseDC(hwnd, dc);
            Native.DestroyWindow(hwnd);
        }
    }

    static unsafe void RunPerfTest(string path)
    {
        GlSurface.EnsureClass();
        IntPtr hwnd=GlSurface.CreateHidden(), dc=IntPtr.Zero, ctx=IntPtr.Zero;
        if(hwnd==IntPtr.Zero)throw new Exception("No hidden GL surface");
        try
        {
            if(!GlSurface.CreateContext(hwnd,out dc,out ctx,out var error))throw new Exception(error);
            var folder=Path.Combine(Path.GetDirectoryName(path)!,"isolated-image-cache");
            Directory.CreateDirectory(folder);
            var demo=Path.Combine(folder,"perf-source.png");
            using(var b=new Bitmap(100,160)){using var g=Graphics.FromImage(b);g.Clear(Color.Transparent);g.FillEllipse(Brushes.Gold,5,20,90,120);b.Save(demo,ImageFormat.Png);}
            var key=BlobImages.Import(demo,folder);
            using var renderer=new LavaRenderer(folder);
            renderer.Init();
            using var report=new StreamWriter(path);
            report.WriteLine("Renderer: "+GL.GetString(GL.RENDERER));
            report.WriteLine("Fixed-frame render and readback. Existing backgrounds/settings not changed.");
            var cases=new (string Name,int W,int H,int Count,BlobShape Shape,BlobMaterial Material,bool Image)[]
            {
                ("High default",1440,810,14,BlobShape.Round,BlobMaterial.Wax,false),
                ("Native dense",1920,1080,40,BlobShape.Round,BlobMaterial.Wax,false),
                ("Portrait teardrops",810,1440,27,BlobShape.Teardrop,BlobMaterial.Pearl,false),
                ("Native with images",1920,1080,27,BlobShape.Stretchy,BlobMaterial.Marbled,true),
                ("Small battery view",672,378,5,BlobShape.Round,BlobMaterial.Wax,false)
            };
            foreach(var c in cases)
            {
                var before=new byte[c.W*c.H*4];var after=new byte[before.Length];
                var settings=new LavaSettings{BlobCount=c.Count,Shape=c.Shape,Material=c.Material,
                    BlobImageIds=c.Image?new[]{key}:Array.Empty<string>()};
                var sim=new LavaSim(c.W,c.H,19);
                for(int i=0;i<390;i++)sim.Step(1f/120,settings,default);
                var pos=new Vector2(sim.W*.48f,sim.H*.54f);
                var m=new MouseInput{Active=true,Pos=pos,Prev=pos-new Vector2(.15f,0),Vel=new Vector2(2f,0)};
                sim.Step(1f/60,settings,m);
                fixed(byte* p=before,q=after)
                {
                    renderer.TileCull=false;renderer.ReadFrame(sim,settings,m,c.W,c.H,7f,(IntPtr)p);
                    renderer.TileCull=true;renderer.ReadFrame(sim,settings,m,c.W,c.H,7f,(IntPtr)q);
                }
                long diff=0;for(int i=0;i<before.Length;i++)if(before[i]!=after[i])diff++;
                if(diff!=0)throw new Exception(c.Name+" changed "+diff+" framebuffer bytes");
                var baseTimes=new List<double>();var fastTimes=new List<double>();
                for(int run=0;run<8;run++)
                {
                    renderer.TileCull=run%2!=0;
                    var times=renderer.TileCull?fastTimes:baseTimes;
                    fixed(byte* buffer=after)
                    {
                        for(int i=-4;i<35;i++)
                        {
                            long t=System.Diagnostics.Stopwatch.GetTimestamp();
                            renderer.ReadFrame(sim,settings,m,c.W,c.H,7f,(IntPtr)buffer);
                            if(i>=0)times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                        }
                    }
                }
                baseTimes.Sort();fastTimes.Sort();
                double old=baseTimes[baseTimes.Count/2], next=fastTimes[fastTimes.Count/2];
                report.WriteLine($"{c.Name} {c.W}x{c.H}: {diff} changed bytes; median {old:F3} -> {next:F3} ms ({100*(1-next/old):F1}% less); p95 {baseTimes[(int)(baseTimes.Count*.95)]:F3} -> {fastTimes[(int)(fastTimes.Count*.95)]:F3} ms");
                report.Flush();
            }
            var fresh=new LavaSettings();
            if(fresh.RenderScale!=.75f || fresh.MaxFps!=60)throw new Exception("Unexpected default quality");
            report.WriteLine("New default verified: 75% render scale at 60 fps.");
        }
        finally
        {
            if(ctx!=IntPtr.Zero) { GL.wglMakeCurrent(IntPtr.Zero,IntPtr.Zero); GL.wglDeleteContext(ctx); }
            if(dc!=IntPtr.Zero)Native.ReleaseDC(hwnd,dc);
            Native.DestroyWindow(hwnd);
        }
    }

    static unsafe void RunAlphaTest(string report)
    {
        const int w=896,h=504;
        GlSurface.EnsureClass();
        IntPtr gl=GlSurface.CreateHidden(), dc=IntPtr.Zero,ctx=IntPtr.Zero, layer=IntPtr.Zero;
        try
        {
            if(!GlSurface.CreateContext(gl,out dc,out ctx,out var error))throw new Exception(error);
            using var renderer=new LavaRenderer();
            renderer.Init();
            layer=Native.CreateWindowEx(Native.WS_EX_LAYERED|Native.WS_EX_TRANSPARENT|Native.WS_EX_TOOLWINDOW|Native.WS_EX_NOACTIVATE,
                GlSurface.LayeredClass,"LavaLamp hidden alpha check",Native.WS_CHILD,7,11,w,h,
                gl,IntPtr.Zero,Native.GetModuleHandle(null),IntPtr.Zero);
            if(layer==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
            if (!Native.GetWindowRect(layer,out var initialLayer)) throw new Exception("No alpha child bounds");
            using var surface=new AlphaDesktopSurface(w,h);
            var s=new LavaSettings();
            var sim=new LavaSim(w,h,56071);
            for(int i=0;i<540;i++)sim.Step(1f/60,s,default);
            using var log=new StreamWriter(report);
            foreach(float opacity in new[]{0f,.35f,1f})
            {
                s.BackgroundOpacity=opacity;
                renderer.ReadTransparentFrame(sim,s,default,w,h,9f,surface.Bits);
                surface.Present(layer);
                if(!Native.GetWindowRect(layer,out var bounds) || bounds.Left!=initialLayer.Left || bounds.Top!=initialLayer.Top || bounds.Width!=w || bounds.Height!=h) throw new Exception("Layered child moved during alpha update.");
                var p=(byte*)surface.Bits; int empty=0,solid=0,min=255;
                for(int i=0;i<w*h;i++)
                {
                    byte a=p[i*4+3];min=Math.Min(min,a);
                    if(a==0)empty++;
                    if(a>=250)solid++;
                    for(int c=0;c<3;c++)
                        if(p[i*4+c]>a)throw new Exception("Not premultiplied");
                }
                if(opacity==0 && (empty<w*h/3 || solid<500))throw new Exception("Missing transparent background or solid wax");
                if(opacity==.35f && (min<86 || min>93 || solid<500))throw new Exception("Opacity not applied independently of wax");
                if(opacity==1 && min!=255)throw new Exception("Opaque color mode regressed");
                log.WriteLine($"{opacity:P0} background: {empty} clear px, {solid} solid wax/opaque px, minimum alpha {min}, Windows composition accepted.");
                log.Flush();
                using var bitmap=new Bitmap(w,h,PixelFormat.Format32bppArgb);
                var data=bitmap.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try
                {
                    var outp=(byte*)data.Scan0;
                    for(int y=0;y<h;y++)
                    {
                        byte* row=outp+y*data.Stride;
                        for(int x=0;x<w;x++)
                        {
                            int i=((h-1-y)*w+x)*4,o=x*4;
                            int a=p[i+3];row[o+3]=(byte)a;
                            for(int c=0;c<3;c++)row[o+c]=a==0?(byte)0:(byte)Math.Min(255,(p[i+c]*255+a/2)/a);
                        }
                    }
                }
                finally { bitmap.UnlockBits(data); }
                bitmap.Save(Path.ChangeExtension(report,$"{(int)(opacity*100)}.png"),ImageFormat.Png);
            }
        }
        finally
        {
            if(layer!=IntPtr.Zero)Native.DestroyWindow(layer);
            if(ctx!=IntPtr.Zero){GL.wglMakeCurrent(IntPtr.Zero,IntPtr.Zero);GL.wglDeleteContext(ctx);}
            if(dc!=IntPtr.Zero)Native.ReleaseDC(gl,dc);
            if(gl!=IntPtr.Zero)Native.DestroyWindow(gl);
        }
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc,int x,int y);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d,int x,int y,int w,int h,IntPtr s,int sx,int sy,uint op);
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();

    static unsafe void RunDesktopBlendProof(string path,bool testSmooth=false)
    {
        GlSurface.EnsureClass();
        var host=DesktopHost.Find() ?? throw new Exception("No Explorer wallpaper layer.");
        var root=host.Parent;
        const int size=32;
        Native.POINT pos=default;
        bool found=false;
        foreach(var monitor in Native.GetMonitors())
        {
            var r=monitor.Work;
            for(int y=r.Bottom-80;y>r.Top+45 && !found;y-=38)
                for(int x=r.Right-75;x>r.Left+45 && !found;x-=38)
                {
                    if(!DesktopHost.IsDesktopAt(new(){X=x,Y=y}) ||
                       !DesktopHost.IsDesktopAt(new(){X=x+size,Y=y+size}))continue;
                    pos=new(){X=x,Y=y};found=true;
                }
            if(found)break;
        }
        if(!found)throw new Exception("No uncovered desktop pixels for a live blend check.");
        var local=pos;Native.ScreenToClient(root,ref local);
        var windows=new List<IntPtr>();
        IntPtr Make(string name,byte opacity,uint key=0,bool keyed=false,bool smooth=false)
        {
            var wnd=Native.CreateWindowEx(Native.WS_EX_NOACTIVATE|Native.WS_EX_LAYERED|Native.WS_EX_TRANSPARENT|(smooth?Native.WS_EX_NOREDIRECTIONBITMAP:0u),
                GlSurface.LayeredClass,name,Native.WS_CHILD|Native.WS_CLIPSIBLINGS,local.X,local.Y,size,size,root,IntPtr.Zero,Native.GetModuleHandle(null),IntPtr.Zero);
            if(wnd==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
            windows.Add(wnd);
            if(!Native.SetLayeredWindowAttributes(wnd,key,opacity,keyed?Native.LWA_COLORKEY:Native.LWA_ALPHA))
                throw new System.ComponentModel.Win32Exception();
            if(host.InsertAfter!=IntPtr.Zero && !Native.SetWindowPos(wnd,host.InsertAfter,0,0,0,0,
                Native.SWP_NOMOVE|Native.SWP_NOSIZE|Native.SWP_NOACTIVATE))throw new System.ComponentModel.Win32Exception();
            Native.ShowWindow(wnd,4);
            return wnd;
        }
        void Paint(IntPtr wnd,uint background,uint? center=null)
        {
            var pixels=new uint[size*size];
            Array.Fill(pixels,background);
            if(center.HasValue)for(int y=10;y<22;y++)for(int x=10;x<22;x++)pixels[y*size+x]=center.Value;
            fixed(uint* bits=pixels)WallpaperEngine.DrawDib(wnd,size,size,size,size,(IntPtr)bits);
        }
        Native.BITMAPINFO sampleInfo=new(){Size=40,Width=1,Height=1,Planes=1,BitCount=32};
        uint Read(int x,int y)
        {
            var src=Native.GetDC(IntPtr.Zero);var dest=Native.CreateCompatibleDC(src);
            var bmp=Native.CreateDIBSection(dest,ref sampleInfo,0,out var bits,IntPtr.Zero,0);
            var prior=Native.SelectObject(dest,bmp);
            try
            {
                if(!BitBlt(dest,0,0,1,1,src,x,y,0x40CC0020u))throw new System.ComponentModel.Win32Exception();
                return GetPixel(dest,0,0);
            }
            finally{Native.SelectObject(dest,prior);Native.DeleteObject(bmp);Native.DeleteDC(dest);Native.ReleaseDC(IntPtr.Zero,src);}
        }
        bool Near(uint color,int r,int g,int b,int fudge=11)=>Math.Abs((int)(color&255)-r)<=fudge &&
            Math.Abs((int)((color>>8)&255)-g)<=fudge && Math.Abs((int)((color>>16)&255)-b)<=fudge;
        try
        {
            IntPtr back=Make("LavaLamp proof base",255);
            Paint(back,0x00DC232Du);
            if(testSmooth)
            {
                var smoothWindow=Make("LavaLamp smooth proof",255,smooth:true);
                using var layer=new SmoothDesktopSurface(smoothWindow,16,16,size,size);
                // known test only: red underlay, blue 50% premultiplied overlay, green opaque center
                uint[] demo=new uint[16*16];
                Array.Fill(demo,0x800d2577u);
                for(int y=5;y<11;y++)for(int x=5;x<11;x++)demo[y*16+x]=0xff36c963u;
                fixed(uint* pix=demo)
                {
                    for(int i=0;i<3;i++){layer.Present((IntPtr)pix);DwmFlush();Thread.Sleep(70);}
                }
                if(!Near(Read(pos.X+3,pos.Y+3),123,55,141,21)||!Near(Read(pos.X+15,pos.Y+15),54,201,99))
                    throw new Exception("Explorer did not visibly compose the smooth alpha sample.");
                File.WriteAllText(path,"PASS: live Explorer desktop rendered half-alpha color and opaque wax in the same composition surface.");
                return;
            }
            IntPtr tint=Make("LavaLamp proof tint",128);
            Paint(tint,0x00194AEDu);
            IntPtr wax=Make("LavaLamp proof wax",255,Native.LampKey,true);
            Paint(wax,0x0003FB07u,0x0036C963u);
            DwmFlush();
            Thread.Sleep(125);
            if(!Near(Read(pos.X+3,pos.Y+3),122,55,141,19) || !Near(Read(pos.X+15,pos.Y+15),54,201,99))
                throw new Exception("Live Explorer composite did not show the 50% tint and opaque wax.");
            if(!Native.SetLayeredWindowAttributes(tint,0,0,Native.LWA_ALPHA))throw new System.ComponentModel.Win32Exception();
            DwmFlush();Thread.Sleep(90);
            if(!Near(Read(pos.X+3,pos.Y+3),220,35,45) || !Near(Read(pos.X+15,pos.Y+15),54,201,99))
                throw new Exception("Live Explorer composite did not show the unchanged wax over zero tint.");
            File.WriteAllText(path,"PASS: actual Explorer desktop pixels showed a 50% background blend, then zero tint, with opaque foreground wax unchanged.");
        }
        finally{for(int i=windows.Count-1;i>=0;i--)Native.DestroyWindow(windows[i]);}
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError=true)]
    static extern bool GetLayeredWindowAttributes(IntPtr hwnd,out uint key,out byte alpha,out uint flags);

    static unsafe void TestDesktopLayerParameters(string report)
    {
        const int w=640,h=360;
        GlSurface.EnsureClass();
        IntPtr root=GlSurface.CreateHidden(), dc=IntPtr.Zero,gl=IntPtr.Zero;
        var windows=new List<IntPtr>();
        try
        {
            if(!GlSurface.CreateContext(root,out dc,out gl,out var error))throw new Exception(error);
            using var renderer=new LavaRenderer();
            renderer.Init();
            var s=new LavaSettings();
            var sim=new LavaSim(w,h,56071);
            for(int i=0;i<540;i++)sim.Step(1f/60,s,default);
            byte[] pix=new byte[w*h*4];int keyed=0,solid=0;
            IntPtr Child(string name)
            {
                var handle=Native.CreateWindowEx(Native.WS_EX_LAYERED|Native.WS_EX_TRANSPARENT|Native.WS_EX_NOACTIVATE|
                    Native.WS_EX_TOOLWINDOW,GlSurface.LayeredClass,name,Native.WS_CHILD|Native.WS_CLIPSIBLINGS,
                    0,0,w,h,root,IntPtr.Zero,Native.GetModuleHandle(null),IntPtr.Zero);
                if(handle==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
                windows.Add(handle);
                return handle;
            }
            var back=Child("Hidden tint test");var wax=Child("Hidden wax test");
            if(!Native.SetLayeredWindowAttributes(wax,Native.LampKey,255,Native.LWA_COLORKEY))
                throw new Exception("Windows didn't accept the keyed wax layer");
            fixed(byte* bits=pix)
            {
                renderer.ReadDesktopPass(sim,s,default,w,h,9f,(IntPtr)bits,1);
                WallpaperEngine.DrawDib(wax,w,h,w,h,(IntPtr)bits);
                for(int i=0;i<w*h;i++)
                {
                    int j=i*4;
                    if(bits[j]==7&&bits[j+1]==251&&bits[j+2]==3)keyed++;
                    else solid++;
                }
                renderer.ReadDesktopPass(sim,s,default,w,h,9f,(IntPtr)bits,2);
                WallpaperEngine.DrawDib(back,w,h,w,h,(IntPtr)bits);
            }
            if(keyed<w*h/2||solid<200)throw new Exception("Wax pass did not preserve backdrop cutouts and shapes.");
            foreach(byte opacity in new byte[]{0,64,128,192,255})
            {
                if(!Native.SetLayeredWindowAttributes(back,0,opacity,Native.LWA_ALPHA) ||
                    !GetLayeredWindowAttributes(back,out _,out byte got,out uint style) ||
                    got!=opacity || (style&Native.LWA_ALPHA)==0)throw new Exception("Tint layer doesn't preserve alpha "+opacity);
                if(!GetLayeredWindowAttributes(wax,out uint key,out _,out style) ||
                    key!=Native.LampKey || (style&Native.LWA_COLORKEY)==0)throw new Exception("Tint changed wax key.");
            }
            File.WriteAllText(report,$"PASS: Windows retained 0%, 25%, 50%, 75%, 100% tint separately from the keyed wax; {keyed} transparent and {solid} colored wax/halo pixels.");
        }
        finally
        {
            foreach(var wnd in windows)Native.DestroyWindow(wnd);
            if(gl!=IntPtr.Zero){GL.wglMakeCurrent(IntPtr.Zero,IntPtr.Zero);GL.wglDeleteContext(gl);}
            if(dc!=IntPtr.Zero)Native.ReleaseDC(root,dc);
            if(root!=IntPtr.Zero)Native.DestroyWindow(root);
        }
    }

    static void RunSelfTest(string path)
    {
        var s = new LavaSettings { SliceBlobs = true, MouseEnabled = true };
        var sim = new LavaSim(1280, 720, 7);
        sim.Step(0f, s, default);
        var before = sim.Blobs[0].P;
        var relative = before - new Vector2(sim.W, sim.H) * .5f;
        sim.Reconfigure(720, 1280, 1);
        var expected = new Vector2(sim.W, sim.H) * .5f + new Vector2(relative.Y, -relative.X);
        if (Vector2.Distance(expected, sim.Blobs[0].P) > .0001f) throw new Exception("Rotation mapping failed.");
        var a = new LavaSim(1280, 720, 19);
        var b = new LavaSim(1280, 720, 19);
        a.Step(0f, s, default);
        b.Step(0f, s, default);
        int initialCount = b.Blobs.Count;
        bool split = false;
        for (int i = 0; i < 60; i++)
        {
            var pos = b.Blobs[0].P;
            a.Step(1f/120f, s, default);
            var mouse = new MouseInput { Active = true, Pos = pos + new Vector2(.08f,0),
                Prev = pos - new Vector2(.08f,0), Vel = new Vector2(6,0) };
            b.Step(1f/120f, s, mouse);
            split |= b.Blobs.Count > initialCount;
        }
        if (!split) throw new Exception("A fast swipe did not slice a blob.");
        if (Vector2.Distance(a.Blobs[0].P, b.Blobs[0].P) < .01f) throw new Exception("Mouse did not affect the wax.");
        if (b.Blobs.Any(x => !float.IsFinite(x.P.X) || !float.IsFinite(x.P.Y))) throw new Exception("Invalid blob position.");
        var pixels = Path.ChangeExtension(path, ".png");
        RunSnapshot(pixels);
        using var sample = new Bitmap(pixels);
        var colors = new HashSet<int>();
        for (int y = 0; y < sample.Height; y += 15)
            for (int x = 0; x < sample.Width; x += 15) colors.Add(sample.GetPixel(x,y).ToArgb());
        if (colors.Count < 32) throw new Exception("The rendered frame is flat or blank.");
        File.WriteAllText(path, $"PASS: orientation; mouse push and slice; finite positions; OpenGL output ({colors.Count} sampled colors).");
    }
}
