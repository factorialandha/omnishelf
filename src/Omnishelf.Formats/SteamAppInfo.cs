using System.Buffers.Binary;
using System.Text;

namespace Omnishelf.Formats;

/// <summary>How an app works with a VR headset, from its <c>common</c> section in Steam's app info cache.</summary>
public enum SteamVrSupport
{
    /// <summary>No VR, or none Steam knows of.</summary>
    None,

    /// <summary>Plays on screen or in SteamVR (<c>openvrsupport</c>).</summary>
    Optional,

    /// <summary>Needs a headset (<c>onlyvrsupport</c>, or the store's "VR Only" category 54).</summary>
    Only,
}

/// <summary>An app's name, type and VR support from Steam's app info cache.</summary>
public sealed record SteamAppInfoEntry(uint AppId, string? Name, string? Type, SteamVrSupport Vr = SteamVrSupport.None);

/// <summary>
/// Reader for Steam's <c>appcache\appinfo.vdf</c> (binary KeyValues, versions 28 and 29), written for
/// this project from the file layout. It returns only <c>common/name</c>, <c>common/type</c> and the VR flags for the
/// app IDs asked for and skips every other entry by its length. Bounded: total size, entry count,
/// string table size, nesting depth and string length are capped, and an unknown value type is an
/// error rather than a guess (threat T2).
/// </summary>
public static class SteamAppInfo
{
    public const int MaxBytes = 64 * 1024 * 1024;
    public const int MaxEntries = 500_000;
    public const int MaxStrings = 1_000_000;
    public const int MaxDepth = 16;
    public const int MaxString = 4 * 1024;

    private const uint Magic28 = 0x07564428;
    private const uint Magic29 = 0x07564429;

    // appid is followed by its size; the size counts everything after it: info state, last updated,
    // PICS token, text SHA-1, change number, binary SHA-1, then the KeyValues.
    private const int EntryHeader = 4 + 4 + 8 + 20 + 4 + 20;

    public static IReadOnlyDictionary<uint, SteamAppInfoEntry> Read(ReadOnlySpan<byte> data, IReadOnlySet<uint> wanted)
    {
        if (data.Length > MaxBytes)
        {
            throw new FormatException("appinfo.vdf is too large");
        }

        var r = new Cursor(data);
        var magic = r.U32();
        if (magic is not (Magic28 or Magic29))
        {
            throw new FormatException("appinfo.vdf has an unknown version");
        }

        r.U32(); // universe
        string[]? strings = null;
        if (magic == Magic29)
        {
            var tableOffset = r.I64();
            if (tableOffset < r.Position || tableOffset >= data.Length)
            {
                throw new FormatException("appinfo.vdf string table is out of range");
            }

            strings = ReadStringTable(data[(int)tableOffset..]);
        }

        var result = new Dictionary<uint, SteamAppInfoEntry>();
        for (var n = 0; ; n++)
        {
            if (n > MaxEntries)
            {
                throw new FormatException("appinfo.vdf has too many entries");
            }

            var appId = r.U32();
            if (appId == 0)
            {
                break;
            }

            var size = r.U32();
            if (size < EntryHeader || size > r.Remaining)
            {
                throw new FormatException("appinfo.vdf entry has a bad size");
            }

            var entry = r.Take((int)size);
            if (!wanted.Contains(appId))
            {
                continue;
            }

            var kv = new Cursor(entry[EntryHeader..]);
            var found = default(Found);
            ReadObject(ref kv, strings, depth: 0, path: Path.Root, ref found);
            var vr = found.OnlyVr ? SteamVrSupport.Only : found.OpenVr ? SteamVrSupport.Optional : SteamVrSupport.None;
            result[appId] = new SteamAppInfoEntry(appId, found.Name, found.Type, vr);
        }

        return result;
    }

    private enum Path
    {
        Root,
        AppInfo,
        Common,
        Category,
        Other,
    }

    /// <summary>What one entry's walk keeps.</summary>
    private struct Found
    {
        public string? Name;
        public string? Type;
        public bool OpenVr;
        public bool OnlyVr;
    }

    /// <summary>Steam writes these flags as the string "1" or as an int 1.</summary>
    private static void Flag(Path path, string key, bool on, ref Found found)
    {
        if (!on)
        {
            return;
        }

        if (path == Path.Common && key.Equals("openvrsupport", StringComparison.OrdinalIgnoreCase))
        {
            found.OpenVr = true;
        }
        else if ((path == Path.Common && key.Equals("onlyvrsupport", StringComparison.OrdinalIgnoreCase))
            || (path == Path.Category && key.Equals("category_54", StringComparison.OrdinalIgnoreCase)))
        {
            found.OnlyVr = true;
        }
    }

    private static void ReadObject(ref Cursor r, string[]? strings, int depth, Path path, ref Found found)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("appinfo.vdf is nested too deeply");
        }

        while (true)
        {
            var kind = r.U8();
            if (kind is 0x08 or 0x0B)
            {
                return;
            }

            var key = strings is null ? r.CString() : Key(strings, r.I32());
            switch (kind)
            {
                case 0x00:
                    var child = (path, key) switch
                    {
                        (Path.Root, "appinfo") => Path.AppInfo,
                        (Path.AppInfo, "common") => Path.Common,
                        (Path.Common, "category") => Path.Category,
                        _ => Path.Other,
                    };
                    ReadObject(ref r, strings, depth + 1, child, ref found);
                    break;
                case 0x01:
                    var value = r.CString();
                    if (path == Path.Common && key.Equals("name", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Name = value;
                    }
                    else if (path == Path.Common && key.Equals("type", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Type = value;
                    }
                    else
                    {
                        Flag(path, key, value == "1", ref found);
                    }

                    break;
                case 0x02:
                    Flag(path, key, BinaryPrimitives.ReadInt32LittleEndian(r.Take(4)) == 1, ref found);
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
                    throw new FormatException($"appinfo.vdf has an unknown value type {kind}");
            }
        }
    }

    private static string Key(string[] strings, int index) =>
        index >= 0 && index < strings.Length ? strings[index] : throw new FormatException("appinfo.vdf key index is out of range");

    private static string[] ReadStringTable(ReadOnlySpan<byte> data)
    {
        var r = new Cursor(data);
        var count = r.U32();
        if (count > MaxStrings)
        {
            throw new FormatException("appinfo.vdf string table is too large");
        }

        var strings = new string[count];
        for (var i = 0; i < count; i++)
        {
            strings[i] = r.CString();
        }

        return strings;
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
                throw new FormatException("appinfo.vdf ends early");
            }

            var s = data.Slice(Position, n);
            Position += n;
            return s;
        }

        public byte U8() => Take(1)[0];

        public uint U32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        public long I64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

        public string CString()
        {
            var rest = data[Position..];
            var end = rest[..Math.Min(rest.Length, MaxString + 1)].IndexOf((byte)0);
            if (end < 0)
            {
                throw new FormatException(rest.Length > MaxString ? "appinfo.vdf string is too long" : "appinfo.vdf ends early");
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
                    throw new FormatException("appinfo.vdf string is too long");
                }

                if (Take(2) is [0, 0])
                {
                    return;
                }
            }
        }
    }
}
