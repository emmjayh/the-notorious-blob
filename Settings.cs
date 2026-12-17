using System.Text.Json;
using System.Text.Json.Serialization;

namespace LavaLamp;

public enum BlobShape { Round, SoftCube, Stretchy, Teardrop, Star }
public enum BlobMaterial { Wax, Matte, Glass, Chrome, Pearl, Marbled, Neon }

/// <summary>All user-configurable options. Instances are treated as immutable once published.</summary>
public sealed class LavaSettings
{
    // Look
    public string Preset { get; set; } = "Classic Lava";
    public string HotColor { get; set; } = "#FF7A1F";
    public string CoolColor { get; set; } = "#E0204F";
    public string GlowColor { get; set; } = "#FF8A3D";
    public string BackgroundTop { get; set; } = "#12061F";
    public string BackgroundBottom { get; set; } = "#3D0B2A";
    public float BackgroundOpacity { get; set; } = 1f;
    public BlobShape Shape { get; set; } = BlobShape.Round;
    public BlobMaterial Material { get; set; } = BlobMaterial.Wax;
    public string[] BlobImageIds { get; set; } = Array.Empty<string>();
    public float BlobImageAmount { get; set; } = .86f;
    public float OuterGlassShine { get; set; } = 0.55f; // reflection on the front of the lamp, not on the wax
    public float Gloss { get; set; } = 0.7f;          // 0..1
    public float Glow { get; set; } = 0.6f;           // 0..1.5
    public bool NaturalMerging { get; set; } = true;
    public float Gooeyness { get; set; } = 0.5f;      // 0..1  (how eagerly blobs fuse)

    // Motion
    public int BlobCount { get; set; } = 14;          // 3..40
    public float BlobSize { get; set; } = 1.0f;       // 0.4..2
    public float Speed { get; set; } = 1.0f;          // 0.1..3
    public float TopPooling { get; set; } = 0.72f;  // 0..1, ceiling dwell and coalescence
    public float Heat { get; set; } = 1.0f;           // 0.2..2.5
    public float Viscosity { get; set; } = 1.0f;      // 0.3..3
    public bool ReactToRotation { get; set; } = true;

    // Mouse
    public bool MouseEnabled { get; set; } = true;
    public float Reactivity { get; set; } = 1.0f;     // 0..3
    public float MouseRadius { get; set; } = 1.0f;    // 0.3..3
    public bool SliceBlobs { get; set; } = true;
    public bool CursorCutsThrough { get; set; } = true;
    public bool MouseOnlyOverDesktop { get; set; } = true;

    // Performance
    public float RenderScale { get; set; } = 0.75f;    // 0.25..1
    public int MaxFps { get; set; } = 60;
    public bool PauseWhenCovered { get; set; } = true;
    public bool BatterySaver { get; set; } = true;

    public LavaSettings Clone() => (LavaSettings)MemberwiseClone();
}

public sealed record Preset(string Name, string Hot, string Cool, string Glow, string BgTop, string BgBottom,
    BlobMaterial Material, BlobShape Shape, float Gloss, float GlowAmt);

public static class Presets
{
    public static readonly Preset[] All =
    {
        new("Classic Lava",   "#FF7A1F", "#E0204F", "#FF8A3D", "#12061F", "#3D0B2A", BlobMaterial.Wax,     BlobShape.Round,    0.70f, 0.60f),
        new("Ocean Glass",    "#5CE8FF", "#1E5BFF", "#3AB8FF", "#020B1A", "#0A2A4A", BlobMaterial.Glass,   BlobShape.Round,    0.90f, 0.55f),
        new("Toxic Slime",    "#C6FF3B", "#1FD15A", "#8CFF4A", "#040904", "#10240F", BlobMaterial.Wax,     BlobShape.Teardrop, 0.80f, 0.75f),
        new("Synthwave",      "#FF3EC8", "#7A2CFF", "#FF5BE1", "#0B0221", "#2A0645", BlobMaterial.Neon,    BlobShape.Round,    0.60f, 1.00f),
        new("Liquid Chrome",  "#E8ECF2", "#8E99A8", "#9FC7FF", "#0A0C10", "#23272F", BlobMaterial.Chrome,  BlobShape.Round,    1.00f, 0.30f),
        new("Pearl",          "#FFE3F1", "#C8D8FF", "#FFFFFF", "#15151F", "#353048", BlobMaterial.Pearl,   BlobShape.Round,    0.85f, 0.40f),
        new("Marble Sunset",  "#FFC05A", "#E2471F", "#FF9A3C", "#1C0A0A", "#4A1A12", BlobMaterial.Marbled, BlobShape.Round,    0.60f, 0.55f),
        new("Pastel Clay",    "#FFB4A2", "#B5838D", "#FFCDB2", "#2B2D42", "#4A4E69", BlobMaterial.Matte,   BlobShape.SoftCube, 0.20f, 0.25f),
        new("Starfield",      "#FFF27A", "#FF7AD9", "#FFE9A8", "#03031A", "#1B0E3D", BlobMaterial.Pearl,   BlobShape.Star,     0.80f, 0.80f),
    };

    public static void Apply(LavaSettings s, Preset p)
    {
        s.Preset = p.Name;
        s.HotColor = p.Hot; s.CoolColor = p.Cool; s.GlowColor = p.Glow;
        s.BackgroundTop = p.BgTop; s.BackgroundBottom = p.BgBottom;
        s.Material = p.Material; s.Shape = p.Shape; s.Gloss = p.Gloss; s.Glow = p.GlowAmt;
    }
}

/// <summary>Holds the live settings snapshot shared between the UI and render threads, and persists it.</summary>
public sealed class SettingsStore
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LavaLamp");
    public static string FilePath => Path.Combine(Folder, "settings.json");

    volatile LavaSettings _current;
    readonly System.Threading.Timer _saveTimer;

    public event Action<LavaSettings>? Changed;

    public LavaSettings Current => _current;

    SettingsStore(LavaSettings s)
    {
        _current = s;
        _saveTimer = new System.Threading.Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public static SettingsStore Load()
    {
        LavaSettings s;
        try
        {
            s = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<LavaSettings>(File.ReadAllText(FilePath), Json) ?? new LavaSettings()
                : new LavaSettings();
        }
        catch (Exception ex)
        {
            Log.Write("Settings load failed, using defaults: " + ex.Message);
            s = new LavaSettings();
        }
        return new SettingsStore(s);
    }

    /// <summary>Publishes a new snapshot (caller must not mutate it afterwards).</summary>
    public void Update(LavaSettings s)
    {
        _current = s;
        Changed?.Invoke(s);
        _saveTimer.Change(600, Timeout.Infinite);
    }

    public void SaveNow()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_current, Json));
        }
        catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
    }
}

internal static class Log
{
    static readonly object Gate = new();

    public static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(SettingsStore.Folder);
                string path = Path.Combine(SettingsStore.Folder, "lavalamp.log");
                var fi = new FileInfo(path);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
