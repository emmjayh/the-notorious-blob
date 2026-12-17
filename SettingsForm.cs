namespace LavaLamp;

/// <summary>Settings window. Every change is applied live to the wallpaper and saved automatically.</summary>
internal sealed class SettingsForm : Form
{
    readonly SettingsStore _store;
    LavaSettings _s;
    LavaSettings? _lastPublished;
    bool _loading;
    readonly List<Action> _refreshers = new();
    readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    ComboBox _presetBox = null!;

    static readonly (string Name, float Scale, int Fps)[] Quality =
    {
        ("Battery saver (35%, 30 fps)", 0.35f, 30),
        ("Balanced (50%, 60 fps)", 0.5f, 60),
        ("High (default, 75%, 60 fps)", 0.75f, 60),
        ("Full detail (100%, 60 fps)", 1.0f, 60),
        ("Ultra (100%, 144 fps)", 1.0f, 144),
    };

    public SettingsForm(SettingsStore store, Icon icon)
    {
        _store = store;
        _s = store.Current.Clone();

        Text = "Lava Lamp — Settings";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(520, 600);

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };

        // ---------------- Look
        var look = AddPage(tabs, "Look");
        _presetBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        _presetBox.Items.Add("Custom");
        foreach (var p in Presets.All) _presetBox.Items.Add(p.Name);
        _presetBox.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            var p = Presets.All.FirstOrDefault(x => x.Name == (string?)_presetBox.SelectedItem);
            if (p == null) return;
            Presets.Apply(_s, p);
            Commit();
            RefreshAll();
        };
        AddRow(look, "Preset", _presetBox, null, "Quick color + texture combinations. Tweaking anything below switches to Custom.");
        _refreshers.Add(() =>
        {
            int idx = _presetBox.Items.IndexOf(_s.Preset);
            _presetBox.SelectedIndex = idx < 0 ? 0 : idx;
        });

        AddHeader(look, "Colors");
        AddColor(look, "Hot wax", s => s.HotColor, (s, v) => s.HotColor = v, "Color of wax that has just been heated at the bottom.");
        AddColor(look, "Cool wax", s => s.CoolColor, (s, v) => s.CoolColor = v, "Color of wax that has cooled down near the top.");
        AddColor(look, "Glow", s => s.GlowColor, (s, v) => s.GlowColor = v, "Halo around the blobs and the heat lamp glow at the bottom.");
        AddColor(look, "Background top", s => s.BackgroundTop, (s, v) => s.BackgroundTop = v);
        AddColor(look, "Background bottom", s => s.BackgroundBottom, (s, v) => s.BackgroundBottom = v);

        AddSlider(look, "Background opacity", 0f, 1f, s => s.BackgroundOpacity, (s, v) => s.BackgroundOpacity = v, "0%", 100,
            tip: "0% shows your Windows wallpaper behind the wax. 100% keeps the lamp's gradient.");

        AddHeader(look, "Shape & texture");
        AddEnum(look, "Bubble shape", Enum.GetValues<BlobShape>(), Names.Of, s => s.Shape, (s, v) => s.Shape = v, look: true);
        AddEnum(look, "Texture", Enum.GetValues<BlobMaterial>(), Names.Of, s => s.Material, (s, v) => s.Material = v, look: true);
        AddSlider(look, "Gloss", 0f, 1f, s => s.Gloss, (s, v) => s.Gloss = v, "0%", 100, look: true);
        AddSlider(look, "Glow amount", 0f, 1.5f, s => s.Glow, (s, v) => s.Glow = v, "0%", 100, look: true);
        AddSlider(look, "Gooeyness", 0f, 1f, s => s.Gooeyness, (s, v) => s.Gooeyness = v, "0%", 100,
            tip: "How eagerly neighbouring blobs fuse together into one gooey mass.");

        AddHeader(look, "Images on blobs");
        var choose = new Button { Text = "Choose images...", AutoSize = true, Height = 28 };
        var clear = new Button { Text = "Clear images", AutoSize = true, Height = 28 };
        var imageCount = new Label { AutoSize = true, TextAlign = ContentAlignment.MiddleLeft };
        choose.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog
            {
                Title = "Choose up to four photos or logos for your lava",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                Multiselect = true,
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            if (picker.FileNames.Length > BlobImages.MaxImages)
            {
                MessageBox.Show(this, "Choose between one and four images.", "Lava Lamp");
                return;
            }
            try
            {
                _s.BlobImageIds = picker.FileNames.Select(f => BlobImages.Import(f)).Distinct(StringComparer.Ordinal).ToArray();
                if (_s.BlobImageAmount <= 0f) _s.BlobImageAmount = .86f;
                Commit();
                RefreshAll();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Couldn't load the images. Your previous selection wasn't changed.\n\n" + ex.Message,
                    "Lava Lamp", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        clear.Click += (_, _) =>
        {
            _s.BlobImageIds = Array.Empty<string>();
            Commit();
            RefreshAll();
        };
        AddRow(look, "Local images", choose, null, "Choose one to four photos or logos. Nothing is uploaded.");
        AddRow(look, "", clear, imageCount);
        _refreshers.Add(() =>
        {
            int n = _s.BlobImageIds?.Length ?? 0;
            imageCount.Text = n == 0 ? "None" : $"{n} loaded";
            clear.Enabled = n > 0;
        });
        AddSlider(look, "Image strength", 0f, 1f, s => s.BlobImageAmount, (s, v) => s.BlobImageAmount = v, "0%", 100,
            tip: "Blend the picture with the wax. Transparent pixels leave the wax underneath visible.");

        AddHeader(look, "Lamp glass");
        AddSlider(look, "Glass shine", 0f, 1f, s => s.OuterGlassShine, (s, v) => s.OuterGlassShine = v, "0%", 100,
            tip: "Reflections on the stationary outer glass. Set to zero to remove them; Gloss controls the moving wax.");

        // ---------------- Motion
        var motion = AddPage(tabs, "Motion");
        AddHeader(motion, "Wax");
        AddSlider(motion, "Number of blobs", 3, 40, s => s.BlobCount, (s, v) => s.BlobCount = (int)MathF.Round(v), "0", 1, integer: true);
        AddSlider(motion, "Blob size", 0.4f, 2.0f, s => s.BlobSize, (s, v) => s.BlobSize = v, "0.00×", 1);
        AddCheck(motion, "Let blobs merge into bigger ones", s => s.NaturalMerging, (s, v) => s.NaturalMerging = v);
        AddHeader(motion, "Flow");
        AddSlider(motion, "Speed", 0.1f, 3.0f, s => s.Speed, (s, v) => s.Speed = v, "0.00×", 1, tip: "Overall simulation speed.");
        AddSlider(motion, "Heat", 0.2f, 2.5f, s => s.Heat, (s, v) => s.Heat = v, "0.00×", 1,
            tip: "How strongly the lamp heats the wax. More heat = blobs rise more eagerly and more often.");
        AddSlider(motion, "Thickness (viscosity)", 0.3f, 3.0f, s => s.Viscosity, (s, v) => s.Viscosity = v, "0.00×", 1,
            tip: "Thicker liquid slows blobs down and damps sloshing.");
        AddSlider(motion, "Top pooling", 0f, 1f, s => s.TopPooling, (s, v) => s.TopPooling = v, "0%", 100,
            tip: "How long hot wax hangs together at the ceiling before it cools and drops.");
        AddHeader(motion, "Rotation");
        AddCheck(motion, "React to display rotation (lava sloshes when a screen is rotated)", s => s.ReactToRotation, (s, v) => s.ReactToRotation = v);

        // ---------------- Mouse
        var mouse = AddPage(tabs, "Mouse");
        AddCheck(mouse, "Mouse interacts with the lava", s => s.MouseEnabled, (s, v) => s.MouseEnabled = v);
        AddSlider(mouse, "Reactivity", 0f, 3f, s => s.Reactivity, (s, v) => s.Reactivity = v, "0.00×", 1,
            tip: "How hard the cursor pushes and drags the wax.");
        AddSlider(mouse, "Cursor size", 0.3f, 3f, s => s.MouseRadius, (s, v) => s.MouseRadius = v, "0.00×", 1);
        AddCheck(mouse, "Cursor cuts through the wax (leaves a parting trail)", s => s.CursorCutsThrough, (s, v) => s.CursorCutsThrough = v);
        AddCheck(mouse, "Fast swipes slice blobs in two", s => s.SliceBlobs, (s, v) => s.SliceBlobs = v);
        AddCheck(mouse, "Only react when the cursor is over the bare desktop", s => s.MouseOnlyOverDesktop, (s, v) => s.MouseOnlyOverDesktop = v);

        // ---------------- Performance
        var perf = AddPage(tabs, "Performance");
        var quality = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        quality.Items.Add("Custom");
        foreach (var q in Quality) quality.Items.Add(q.Name);
        quality.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || quality.SelectedIndex <= 0) return;
            var q = Quality[quality.SelectedIndex - 1];
            _s.RenderScale = q.Scale; _s.MaxFps = q.Fps;
            Commit();
            RefreshAll();
        };
        AddRow(perf, "Quality preset", quality, null);
        _refreshers.Add(() =>
        {
            int i = Array.FindIndex(Quality, q => MathF.Abs(q.Scale - _s.RenderScale) < 0.01f && q.Fps == _s.MaxFps);
            quality.SelectedIndex = i + 1;
        });
        AddSlider(perf, "Render resolution", 0.25f, 1f, s => s.RenderScale, (s, v) => s.RenderScale = v, "0%", 100,
            tip: "The lava is rendered at this fraction of the screen resolution and smoothly upscaled. Lower = much lighter on the GPU.");
        var fps = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        int[] fpsValues = { 15, 24, 30, 45, 60, 75, 90, 120, 144, 165, 240 };
        foreach (var f in fpsValues) fps.Items.Add($"{f} fps");
        fps.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || fps.SelectedIndex < 0) return;
            _s.MaxFps = fpsValues[fps.SelectedIndex];
            Commit();
            RefreshAll();
        };
        AddRow(perf, "Frame rate limit", fps, null, "Each screen is capped at its own refresh rate.");
        _refreshers.Add(() =>
        {
            int i = Array.IndexOf(fpsValues, _s.MaxFps);
            if (i < 0) i = Array.FindLastIndex(fpsValues, v => v <= _s.MaxFps);
            fps.SelectedIndex = Math.Max(0, i);
        });
        AddCheck(perf, "Pause when an app is maximized or fullscreen on that screen", s => s.PauseWhenCovered, (s, v) => s.PauseWhenCovered = v);
        AddCheck(perf, "Limit to 30 fps on battery power", s => s.BatterySaver, (s, v) => s.BatterySaver = v);
        AddHeader(perf, "System");
        var startup = new CheckBox { Text = "Start Lava Lamp when I sign in to Windows", AutoSize = true, Dock = DockStyle.Fill };
        try { startup.Checked = Startup.IsEnabled(); } catch { }
        startup.CheckedChanged += (_, _) =>
        {
            try { Startup.Set(startup.Checked); }
            catch (Exception ex) { MessageBox.Show(this, "Could not change startup setting: " + ex.Message, "Lava Lamp"); }
        };
        AddRow(perf, "", startup, null);

        // ---------------- bottom bar
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
        var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(90, 30) };
        close.Click += (_, _) => Close();
        var reset = new Button { Text = "Reset to defaults", AutoSize = true, MinimumSize = new Size(130, 30) };
        reset.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Reset all settings to their defaults?", "Lava Lamp", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            _s = new LavaSettings();
            Commit();
            RefreshAll();
        };
        var note = new Label { Text = "Changes apply instantly.", AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 40, 0) };
        bar.Controls.Add(close);
        bar.Controls.Add(reset);
        bar.Controls.Add(note);
        AcceptButton = close;
        CancelButton = close;

        Controls.Add(tabs);
        Controls.Add(bar);

        RefreshAll();
        _store.Changed += OnStoreChanged;
        FormClosed += (_, _) => _store.Changed -= OnStoreChanged;
    }

    // Changes made elsewhere (e.g. the tray menu) are reflected here.
    void OnStoreChanged(LavaSettings s)
    {
        if (ReferenceEquals(s, _lastPublished) || IsDisposed) return;
        void apply() { _s = s.Clone(); RefreshAll(); }
        if (InvokeRequired) BeginInvoke(apply); else apply();
    }

    void Commit()
    {
        _lastPublished = _s.Clone();
        _store.Update(_lastPublished);
    }

    void RefreshAll()
    {
        _loading = true;
        try { foreach (var r in _refreshers) r(); }
        finally { _loading = false; }
    }

    void MarkCustom()
    {
        _s.Preset = "Custom";
        _loading = true;
        _presetBox.SelectedIndex = 0;
        _loading = false;
    }

    // ------------------------------------------------------------------ layout helpers

    static TableLayoutPanel AddPage(TabControl tabs, string title)
    {
        var page = new TabPage(title) { Padding = new Padding(10), UseVisualStyleBackColor = true };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Padding = new Padding(4),
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 60));
        page.AutoScroll = true;
        page.Controls.Add(table);
        tabs.TabPages.Add(page);
        return table;
    }

    static void AddHeader(TableLayoutPanel t, string text)
    {
        var l = new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10f),
            Margin = new Padding(0, 14, 0, 4),
        };
        t.Controls.Add(l, 0, t.RowCount);
        t.SetColumnSpan(l, 3);
        t.RowCount++;
    }

    void AddRow(TableLayoutPanel t, string label, Control c, Control? value, string? tip = null)
    {
        var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 6, 8) };
        c.Margin = new Padding(0, 4, 0, 4);
        c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        t.Controls.Add(l, 0, t.RowCount);
        t.Controls.Add(c, 1, t.RowCount);
        if (value != null) { value.Anchor = AnchorStyles.Left; t.Controls.Add(value, 2, t.RowCount); }
        else t.SetColumnSpan(c, 2);
        if (tip != null) { _tips.SetToolTip(l, tip); _tips.SetToolTip(c, tip); }
        t.RowCount++;
    }

    void AddSlider(TableLayoutPanel t, string label, float min, float max, Func<LavaSettings, float> get, Action<LavaSettings, float> set,
        string fmt, float displayMul, string? tip = null, bool integer = false, bool look = false)
    {
        int steps = integer ? (int)(max - min) : 200;
        var bar = new TrackBar { Minimum = 0, Maximum = steps, TickStyle = TickStyle.None, AutoSize = false, Height = 30 };
        var val = new Label { AutoSize = true, Margin = new Padding(4, 8, 0, 0) };
        float ToValue(int v) => min + (max - min) * v / steps;
        int ToBar(float v) => Math.Clamp((int)MathF.Round((v - min) / (max - min) * steps), 0, steps);
        void show(float v) => val.Text = (v * displayMul).ToString(fmt);
        bar.ValueChanged += (_, _) =>
        {
            float v = ToValue(bar.Value);
            show(v);
            if (_loading) return;
            set(_s, v);
            if (look) MarkCustom();
            Commit();
        };
        AddRow(t, label, bar, val, tip);
        _refreshers.Add(() => { float v = get(_s); bar.Value = ToBar(v); show(v); });
    }

    void AddColor(TableLayoutPanel t, string label, Func<LavaSettings, string> get, Action<LavaSettings, string> set, string? tip = null)
    {
        var btn = new Button { Height = 28, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
        var hex = new Label { AutoSize = true, Margin = new Padding(4, 8, 0, 0), Font = new Font("Consolas", 8.5f) };
        btn.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { FullOpen = true, AnyColor = true, Color = ColorUtil.Parse(get(_s)) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            set(_s, ColorUtil.ToHex(dlg.Color));
            MarkCustom();
            Commit();
            RefreshAll();
        };
        AddRow(t, label, btn, hex, tip);
        _refreshers.Add(() =>
        {
            var c = ColorUtil.Parse(get(_s));
            btn.BackColor = c;
            btn.FlatAppearance.BorderColor = Color.FromArgb(90, 90, 90);
            hex.Text = ColorUtil.ToHex(c);
        });
    }

    void AddEnum<T>(TableLayoutPanel t, string label, T[] values, Func<T, string> name, Func<LavaSettings, T> get, Action<LavaSettings, T> set,
        bool look = false) where T : struct, Enum
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (var v in values) box.Items.Add(name(v));
        box.SelectedIndexChanged += (_, _) =>
        {
            if (_loading || box.SelectedIndex < 0) return;
            set(_s, values[box.SelectedIndex]);
            if (look) MarkCustom();
            Commit();
        };
        AddRow(t, label, box, null);
        _refreshers.Add(() => box.SelectedIndex = Array.IndexOf(values, get(_s)));
    }

    void AddCheck(TableLayoutPanel t, string text, Func<LavaSettings, bool> get, Action<LavaSettings, bool> set)
    {
        var cb = new CheckBox { Text = text, AutoSize = true };
        cb.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            set(_s, cb.Checked);
            Commit();
        };
        AddRow(t, "", cb, null);
        _refreshers.Add(() => cb.Checked = get(_s));
    }
}
