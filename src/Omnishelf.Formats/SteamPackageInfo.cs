using System.Buffers.Binary;
using System.Text;

namespace Omnishelf.Formats;

/// <summary>
/// Reader for Steam's <c>appcache\packageinfo.vdf</c> (binary KeyValues, versions 27 and 28), written
/// for this project from the file layout. Steam keeps here the details of the packages (licences) its
/// signed-in accounts hold, so the app IDs listed under each package are the apps those accounts own,
/// played or not. Only <c>appids</c> is kept. Bounded like <see cref="SteamAppInfo"/>: total size,
/// entry count, app IDs per package, nesting depth and string length are capped, and an unknown value
/// type is an error rather than a guess (threat T2).
/// </summary>
public static class SteamPackageInfo
{
    public const int MaxBytes = 64 * 1024 * 1024;
    public const int MaxPackages = 200_000;
    public const int MaxAppsPerPackage = 20_000;
    public const int MaxDepth = 16;
    public const int MaxString = 4 * 1024;

    private const uint Magic27 = 0x06565527;
    private const uint Magic28 = 0x06565528;

    /// <summary>App IDs per package ID. Package 0 is Steam's own and is returned like any other.</summary>
    public static IReadOnlyDictionary<uint, IReadOnlyList<uint>> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes)
        {
            throw new FormatException("packageinfo.vdf is too large");
        }

        var r = new Cursor(data);
        var magic = r.U32();
        if (magic is not (Magic27 or Magic28))
        {
            throw new FormatException("packageinfo.vdf has an unknown version");
        }

        r.U32(); // universe
        var result = new Dictionary<uint, IReadOnlyList<uint>>();
        for (var n = 0; ; n++)
        {
            if (n > MaxPackages)
            {
                throw new FormatException("packageinfo.vdf has too many entries");
            }

            var packageId = r.U32();
            if (packageId == uint.MaxValue)
            {
                break;
            }

            r.Take(20 + 4); // SHA-1, change number
            if (magic == Magic28)
            {
                r.Take(8); // PICS token
            }

            var apps = new List<uint>();
            ReadObject(ref r, depth: 0, Path.Root, apps);
            result[packageId] = apps;
        }

        return result;
    }

    private enum Path
    {
        Root,
        Package,
        AppIds,
        Other,
    }

    private static void ReadObject(ref Cursor r, int depth, Path path, List<uint> apps)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("packageinfo.vdf is nested too deeply");
        }

        while (true)
        {
            var kind = r.U8();
            if (kind is 0x08 or 0x0B)
            {
                return;
            }

            var key = r.CString();
            switch (kind)
            {
                case 0x00:
                    var child = (path, key) switch
                    {
                        (Path.Root, _) => Path.Package,
                        (Path.Package, "appids") => Path.AppIds,
                        _ => Path.Other,
                    };
                    ReadObject(ref r, depth + 1, child, apps);
                    break;
                case 0x01:
                    r.CString();
                    break;
                case 0x02:
                    var value = r.I32();
                    if (path == Path.AppIds && value > 0)
                    {
                        if (apps.Count >= MaxAppsPerPackage)
                        {
                            throw new FormatException("packageinfo.vdf package lists too many apps");
                        }

                        apps.Add((uint)value);
                    }

                    break;
                case 0x03 or 0x04 or 0x06:
                    r.Take(4);
                    break;
                case 0x07 or 0x0A:
                    r.Take(8);
                    break;
                case 0x05:
                    r.WideString();
                    break;
                default:
                    throw new FormatException($"packageinfo.vdf has an unknown value type {kind}");
            }
        }
    }

    private ref struct Cursor(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;

        public int Position { get; private set; }

        public readonly int Remaining => data.Length - Position;

        public ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > Remaining)
            {
                throw new FormatException("packageinfo.vdf ends early");
            }

            var s = data.Slice(Position, n);
            Position += n;
            return s;
        }

        public byte U8() => Take(1)[0];

        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        public string CString()
        {
            var rest = data[Position..];
            var end = rest[..Math.Min(rest.Length, MaxString + 1)].IndexOf((byte)0);
            if (end < 0)
            {
                throw new FormatException(rest.Length > MaxString ? "packageinfo.vdf string is too long" : "packageinfo.vdf ends early");
            }

            var s = Encoding.UTF8.GetString(rest[..end]);
            Position += end + 1;
            return s;
        }

        public void WideString()
        {
            for (var i = 0; ; i++)
            {
                if (i > MaxString)
                {
                    throw new FormatException("packageinfo.vdf string is too long");
                }

                if (Take(2) is [0, 0])
                {
                    return;
                }
            }
        }
    }
}
