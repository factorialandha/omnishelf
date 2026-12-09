using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Omnishelf.App.Services;

/// <summary>
/// Covers the user picks for a game. The picked file is decoded and written again as our own PNG
/// (at most 600 px wide), so the art folder only ever holds images Omnishelf made. The library stores
/// only the file's name (32 hex digits and .png), resolved against <see cref="Folder"/>.
/// </summary>
public static partial class CustomCovers
{
    public const long MaxSourceBytes = 20 * 1024 * 1024;
    public const int Width = 600;

    /// <summary>Refused before decoding, from the header alone: a small file can claim a huge image.</summary>
    public const int MaxSide = 8192;
    public const long MaxPixels = 40_000_000;

    /// <summary>%LOCALAPPDATA%\Omnishelf\art\custom.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf", "art", "custom");

    [GeneratedRegex(@"^[0-9a-f]{32}\.png\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex OurName();

    /// <summary>Copies the image as a new PNG in <see cref="Folder"/> and returns its name; null when it isn't an image we can use.</summary>
    public static string? Import(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > MaxSourceBytes)
            {
                return null;
            }

            // Read at most one byte past the cap, so a file that grows after the size check is still refused.
            byte[] bytes;
            using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[81920];
                int n;
                while ((n = source.Read(chunk, 0, chunk.Length)) > 0)
                {
                    buffer.Write(chunk, 0, n);
                    if (buffer.Length > MaxSourceBytes)
                    {
                        return null;
                    }
                }

                bytes = buffer.ToArray();
            }

            using (var data = SKData.CreateCopy(bytes))
            using (var codec = SKCodec.Create(data))
            {
                if (codec is null)
                {
                    return null;
                }

                var (w, h) = (codec.Info.Width, codec.Info.Height);
                if (w < 16 || h < 16 || w > MaxSide || h > MaxSide || (long)w * h > MaxPixels)
                {
                    return null;
                }
            }

            using var stream = new MemoryStream(bytes, writable: false);
            using var bitmap = Bitmap.DecodeToWidth(stream, Width);
            Directory.CreateDirectory(Folder);
            var name = Guid.NewGuid().ToString("N") + ".png";
            bitmap.Save(Path.Combine(Folder, name), PngBitmapEncoderOptions.Default);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Only a name Omnishelf made (32 hex digits and .png): no folders, streams or device names.</summary>
    public static bool IsOurs(string? name) => name is not null && OurName().IsMatch(name);

    /// <summary>The full path of one of our images, or null for any other value.</summary>
    public static string? PathOf(string? name) => IsOurs(name) ? Path.Combine(Folder, name!) : null;

    public static void Delete(string? name)
    {
        if (PathOf(name) is not { } path)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A stray file in our own folder; the next sweep takes it.
        }
    }

    /// <summary>
    /// Deletes our images no game uses (an image picked but never saved, when the app closed mid-edit).
    /// Files written since <paramref name="startedUtc"/> are left alone: one may be an edit in progress.
    /// </summary>
    public static void Sweep(IEnumerable<string?> used, DateTime startedUtc)
    {
        ArgumentNullException.ThrowIfNull(used);
        var keep = used.Where(IsOurs).ToHashSet(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(Folder))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(Folder, "*.png"))
            {
                var name = Path.GetFileName(file);
                if (IsOurs(name) && !keep.Contains(name) && File.GetLastWriteTimeUtc(file) < startedUtc)
                {
                    Delete(name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
