using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LavaLamp;

internal static class IconFactory
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    /// <summary>Draws a small lava lamp icon at runtime so the project needs no binary assets.</summary>
    public static Icon Create(int size = 32, bool paused = false)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 32f, size / 32f);
            using var body = new GraphicsPath();
            body.AddPolygon(new PointF[] { new(12, 5), new(20, 5), new(25.5f, 24), new(6.5f, 24) });
            using (var glass = new LinearGradientBrush(new RectangleF(6, 5, 20, 19), Color.FromArgb(255, 45, 14, 80), Color.FromArgb(255, 120, 22, 70), 90f))
                g.FillPath(glass, body);
            g.SetClip(body);
            Color wax1 = paused ? Color.FromArgb(150, 150, 150) : Color.FromArgb(255, 122, 31);
            Color wax2 = paused ? Color.FromArgb(110, 110, 110) : Color.FromArgb(224, 32, 79);
            using (var w = new LinearGradientBrush(new RectangleF(6, 6, 20, 20), wax1, wax2, 90f))
            {
                g.FillEllipse(w, 9, 18, 14, 9);
                g.FillEllipse(w, 13.5f, 7.5f, 5, 6);
                g.FillEllipse(w, 16.5f, 12.5f, 4.5f, 4.5f);
                g.FillEllipse(w, 10.5f, 14f, 3.2f, 3.2f);
            }
            using (var hl = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                g.FillEllipse(hl, 14.5f, 8.5f, 1.8f, 2.4f);
            g.ResetClip();
            using var metal = new LinearGradientBrush(new RectangleF(6, 0, 20, 32), Color.FromArgb(235, 235, 245), Color.FromArgb(110, 112, 125), 0f);
            g.FillPolygon(metal, new PointF[] { new(11, 1.5f), new(21, 1.5f), new(20.2f, 5), new(11.8f, 5) });
            g.FillPolygon(metal, new PointF[] { new(6.5f, 24), new(25.5f, 24), new(23, 30.5f), new(9, 30.5f) });
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }
}

internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "LavaLampWallpaper";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
        else k.DeleteValue(ValueName, false);
    }
}

/// <summary>Hidden top-level window that hears Explorer's "TaskbarCreated" broadcast (sent after Explorer restarts).</summary>
internal sealed class ShellWatcher : NativeWindow, IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string msg);
    readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    public event Action? ExplorerRestarted;

    public ShellWatcher() => CreateHandle(new CreateParams { Caption = "LavaLampShellWatcher" });

    protected override void WndProc(ref Message m)
    {
        if ((uint)m.Msg == _taskbarCreated) ExplorerRestarted?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose() => DestroyHandle();
}

/// <summary>The tray application: owns the settings, the wallpaper engine and the notification-area icon.</summary>
internal sealed class TrayApp : ApplicationContext
{
    readonly SettingsStore _store;
    readonly WallpaperEngine _engine;
    readonly NotifyIcon _tray;
    readonly Icon _icon, _iconPaused;
    readonly WindowsFormsSynchronizationContext _ui;
    readonly ShellWatcher _shell;
    readonly EventWaitHandle _showEvent;
    readonly RegisteredWaitHandle _showWait;
    readonly bool _windowed;
    SettingsForm? _form;

    readonly ToolStripMenuItem _presetMenu = new("Presets");
    readonly ToolStripMenuItem _shapeMenu = new("Shape");
    readonly ToolStripMenuItem _materialMenu = new("Texture");
    readonly ToolStripMenuItem _pauseItem = new("Pause");
    readonly ToolStripMenuItem _mouseItem = new("Mouse interaction");
    readonly ToolStripMenuItem _startupItem = new("Start with Windows");

    public TrayApp(bool windowed)
    {
        _windowed = windowed;
        _ui = new WindowsFormsSynchronizationContext();
        _store = SettingsStore.Load();
        _icon = IconFactory.Create(32);
        _iconPaused = IconFactory.Create(32, paused: true);

        _engine = new WallpaperEngine(_store, windowed);
        _engine.Error += msg => _ui.Post(_ => _tray?.ShowBalloonTip(6000, "Lava Lamp", msg, ToolTipIcon.Error), null);
        _engine.WindowClosed += () => _ui.Post(_ => ExitApp(), null);

        _tray = new NotifyIcon
        {
            Icon = _icon,
            Text = "Lava Lamp wallpaper",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _shell = new ShellWatcher();
        _shell.ExplorerRestarted += () => _engine.RequestRebuild();

        // A second launch of the exe opens the settings window of this instance.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowSettingsEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => _ui.Post(_ => ShowSettings(), null), null, -1, false);

        _engine.Start();
        Log.Write($"Lava Lamp started (windowed={windowed})");
    }

    void OnDisplayChanged(object? sender, EventArgs e)
    {
        Log.Write("Display settings changed");
        _engine.RequestRebuild();
    }

    ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip { ShowCheckMargin = true, ShowImageMargin = false };
        var title = new ToolStripMenuItem("Lava Lamp") { Enabled = false, Font = new Font(menu.Font, FontStyle.Bold) };
        menu.Items.Add(title);
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(new ToolStripSeparator());

        foreach (var p in Presets.All)
        {
            var preset = p;
            _presetMenu.DropDownItems.Add(new ToolStripMenuItem(p.Name, null, (_, _) => Mutate(s => Presets.Apply(s, preset))) { Tag = p.Name });
        }
        foreach (BlobShape v in Enum.GetValues<BlobShape>())
        {
            var val = v;
            _shapeMenu.DropDownItems.Add(new ToolStripMenuItem(Names.Of(v), null, (_, _) => Mutate(s => s.Shape = val)) { Tag = v });
        }
        foreach (BlobMaterial v in Enum.GetValues<BlobMaterial>())
        {
            var val = v;
            _materialMenu.DropDownItems.Add(new ToolStripMenuItem(Names.Of(v), null, (_, _) => Mutate(s => s.Material = val)) { Tag = v });
        }
        menu.Items.Add(_presetMenu);
        menu.Items.Add(_shapeMenu);
        menu.Items.Add(_materialMenu);
        menu.Items.Add(new ToolStripSeparator());

        _pauseItem.Click += (_, _) => SetPaused(!_engine.Paused);
        _mouseItem.Click += (_, _) => Mutate(s => s.MouseEnabled = !s.MouseEnabled);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_mouseItem);
        menu.Items.Add(new ToolStripMenuItem("Shake the lamp", null, (_, _) => _engine.Shake()));
        var turn = new ToolStripMenuItem("Turn the lamp");
        turn.DropDownItems.Add(new ToolStripMenuItem("Tip 90° clockwise", null, (_, _) => _engine.Turn(1)));
        turn.DropDownItems.Add(new ToolStripMenuItem("Tip 90° counter-clockwise", null, (_, _) => _engine.Turn(3)));
        turn.DropDownItems.Add(new ToolStripMenuItem("Flip upside down", null, (_, _) => _engine.Turn(2)));
        menu.Items.Add(turn);
        menu.Items.Add(new ToolStripSeparator());

        _startupItem.Click += (_, _) =>
        {
            try { Startup.Set(!Startup.IsEnabled()); }
            catch (Exception ex) { MessageBox.Show("Could not change startup setting: " + ex.Message, "Lava Lamp"); }
        };
        if (!_windowed) menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripMenuItem("Open settings folder", null, (_, _) =>
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            System.Diagnostics.Process.Start("explorer.exe", SettingsStore.Folder);
        }));
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitApp()));

        menu.Opening += (_, _) => RefreshMenu();
        return menu;
    }

    void RefreshMenu()
    {
        var s = _store.Current;
        foreach (ToolStripMenuItem i in _presetMenu.DropDownItems) i.Checked = (string?)i.Tag == s.Preset;
        foreach (ToolStripMenuItem i in _shapeMenu.DropDownItems) i.Checked = (BlobShape)i.Tag! == s.Shape;
        foreach (ToolStripMenuItem i in _materialMenu.DropDownItems) i.Checked = (BlobMaterial)i.Tag! == s.Material;
        _pauseItem.Checked = _engine.Paused;
        _mouseItem.Checked = s.MouseEnabled;
        try { _startupItem.Checked = Startup.IsEnabled(); } catch { }
    }

    void Mutate(Action<LavaSettings> change)
    {
        var s = _store.Current.Clone();
        change(s);
        _store.Update(s);
    }

    void SetPaused(bool paused)
    {
        _engine.Paused = paused;
        _tray.Icon = paused ? _iconPaused : _icon;
        _tray.Text = paused ? "Lava Lamp (paused)" : "Lava Lamp wallpaper";
    }

    void ShowSettings()
    {
        if (_form == null || _form.IsDisposed)
        {
            _form = new SettingsForm(_store, _icon);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            _form.StartPosition = FormStartPosition.Manual;
            _form.Location = new Point(area.Left + Math.Max(0, (area.Width - _form.Width) / 2),
                area.Top + Math.Max(0, (area.Height - _form.Height) / 2));
            _form.FormClosed += (_, _) => _form = null;
        }
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        if (!_form.Visible) _form.Show();
        // A tray process launched hidden can create the first WinForms window
        // without actually showing its HWND. Explicitly reveal just this form.
        IntPtr hwnd = _form.Handle;
        if (!Native.IsWindowVisible(hwnd))
            Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_SHOWWINDOW);
        if (!Native.IsWindowVisible(hwnd)) Native.ShowWindow(hwnd, Native.SW_SHOW);
        _form.Activate();
        Log.Write($"Settings requested; visible={Native.IsWindowVisible(hwnd)} at {_form.Bounds}");
    }

    void ExitApp()
    {
        _showWait.Unregister(null);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        _form?.Close();
        _store.SaveNow();
        _engine.Dispose();
        if (!_windowed) Native.RefreshWallpaper();
        _tray.Visible = false;
        _tray.Dispose();
        _shell.Dispose();
        Log.Write("Lava Lamp exited");
        ExitThread();
    }
}

internal static class Names
{
    public static string Of(BlobShape s) => s switch
    {
        BlobShape.Round => "Round blobs",
        BlobShape.SoftCube => "Soft cubes",
        BlobShape.Stretchy => "Stretchy (velocity)",
        BlobShape.Teardrop => "Teardrops",
        BlobShape.Star => "Stars / flowers",
        _ => s.ToString(),
    };

    public static string Of(BlobMaterial m) => m switch
    {
        BlobMaterial.Wax => "Glossy wax",
        BlobMaterial.Matte => "Matte clay",
        BlobMaterial.Glass => "Glass",
        BlobMaterial.Chrome => "Liquid chrome",
        BlobMaterial.Pearl => "Pearl (iridescent)",
        BlobMaterial.Marbled => "Marbled wax",
        BlobMaterial.Neon => "Neon glow",
        _ => m.ToString(),
    };
}
