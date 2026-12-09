using System.Buffers.Binary;
using System.Text;

namespace Omnishelf.Formats;

/// <summary>
/// Reads a drive's <c>.GamingRoot</c> file, which the Xbox app writes to list the folders
/// (relative to the drive root) where it installs games. Observed layout: the ASCII magic
/// "RGBX", a 32-bit little-endian count, then that many NUL-terminated UTF-16LE folder names.
/// Phase 0 confirms the layout on real installs.
/// </summary>
public static class GamingRoot
{
    public const int MaxBytes = 64 * 1024;
    public const int MaxFolders = 64;

    public static IReadOnlyList<string> Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8 || data.Length > MaxBytes || data[0] != 'R' || data[1] != 'G' || data[2] != 'B' || data[3] != 'X')
        {
            throw new FormatException("Not a .GamingRoot file");
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        if (count > MaxFolders)
        {
            throw new FormatException(".GamingRoot lists too many folders");
        }

        var text = Encoding.Unicode.GetString(data[8..]);
        return [.. text.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .Take((int)count)];
    }
}
