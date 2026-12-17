using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace LavaLamp;

internal static class BlobImages
{
    public const int MaxImages = 4, Tile = 384, AtlasSide = Tile * 2;
    public static string Folder => Path.Combine(SettingsStore.Folder, "blob-images");
    public static bool IsKey(string? key) => key is { Length: 64 } && key.All(char.IsAsciiHexDigit);

    public static string Import(string source, string? directory = null)
    {
        var info = new FileInfo(source);
        if (!info.Exists || info.Length <= 0 || info.Length > 25 * 1024 * 1024)
            throw new InvalidDataException("Choose an image smaller than 25 MB.");
        using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var input = Image.FromStream(stream, useEmbeddedColorManagement: true, validateImageData: false);
        if (!new[] { ImageFormat.Png.Guid, ImageFormat.Jpeg.Guid, ImageFormat.Bmp.Guid, ImageFormat.Gif.Guid }.Contains(input.RawFormat.Guid))
            throw new InvalidDataException("Supported formats: PNG, JPG, BMP and GIF.");
        if (input.Width > 8192 || input.Height > 8192 || (long)input.Width * input.Height > 32000000)
            throw new InvalidDataException("Choose an image no larger than 32 megapixels.");
        // Respect the camera's orientation before fitting a portrait into a tile.
        if (input.PropertyIdList.Contains(0x0112))
        {
            var orientation = input.GetPropertyItem(0x0112)?.Value;
            if (orientation is { Length: >= 2 })
            {
                var transform = BitConverter.ToUInt16(orientation) switch
                {
                    2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.Rotate180FlipX, 5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone
                };
                if (transform != RotateFlipType.RotateNoneFlipNone) input.RotateFlip(transform);
            }
        }
        using var normalized = new Bitmap(Tile, Tile, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(normalized))
        {
            g.Clear(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            const int usable = Tile - 8;
            double scale = (double)usable / Math.Max(input.Width,input.Height);
            int w = Math.Max(1,(int)Math.Round(input.Width*scale)), h = Math.Max(1,(int)Math.Round(input.Height*scale));
            g.DrawImage(input,new Rectangle((Tile-w)/2,(Tile-h)/2,w,h));
        }
        using var mem = new MemoryStream();
        normalized.Save(mem, ImageFormat.Png);
        byte[] bytes = mem.ToArray();
        string key = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        directory ??= Folder;
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, key + ".png");
        if (!File.Exists(target))
        {
            // A renderer may be active while the picker supplies a new file.
            // Publish only a complete, normalized image.
            string staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(staging, bytes);
                try { File.Move(staging, target); }
                catch (IOException) when (File.Exists(target)) { }
            }
            finally { if (File.Exists(staging)) File.Delete(staging); }
        }
        return key;
    }

    public static Bitmap? BuildAtlas(IEnumerable<string> keys, out int count, string? directory = null)
    {
        directory ??= Folder;
        var atlas = new Bitmap(AtlasSide, AtlasSide, PixelFormat.Format32bppArgb);
        count = 0;
        try
        {
            using var g = Graphics.FromImage(atlas);
            g.Clear(Color.Transparent);
            g.CompositingMode = CompositingMode.SourceCopy;
            foreach (var key in keys.Where(IsKey).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxImages))
            {
                try
                {
                    string path = Path.Combine(directory, key + ".png");
                    if (!File.Exists(path)) continue;
                    using var image = new Bitmap(path);
                    if (image.Width != Tile || image.Height != Tile) continue;
                    g.DrawImageUnscaled(image, (count % 2)*Tile, (count / 2)*Tile);
                    count++;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or System.Runtime.InteropServices.ExternalException)
                { Log.Write("Blob image unavailable: " + ex.Message); }
            }
        }
        catch { atlas.Dispose(); throw; }
        if (count != 0) return atlas;
        atlas.Dispose();
        return null;
    }
}
