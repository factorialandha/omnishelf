using System.Text;

namespace Omnishelf.Formats;

/// <summary>
/// Reads game names from Ubisoft Connect's product cache, <c>cache\configuration\configurations</c>.
/// The file is a protobuf message: repeated field 1 holds one record per product, with the product ID
/// in field 1 (varint) and the product's configuration in field 3, as YAML text. The cache lists every
/// product the client has seen (free games, store items, add-ons), so it says nothing about ownership:
/// it is used only to name products found elsewhere. Only <c>root.name</c> and the default
/// <c>localizations</c> block are read (and, for the optional sign-in only, <c>root.space_id</c>), by matching lines; nothing else in the YAML is looked at, so no
/// path, executable or URL from this file can reach a launch plan. Layout checked on a real PC (2026-12-07).
/// </summary>
public static class UbisoftConfigurations
{
    /// <summary>The file was 650 KB on a real PC with 2,443 products.</summary>
    public const long MaxBytes = 16 * 1024 * 1024;

    public const int MaxRecords = 50_000;

    /// <summary>One product's YAML; the largest seen was 26 KB. Bigger ones are skipped, not parsed.</summary>
    public const int MaxYamlBytes = 64 * 1024;

    /// <summary>Product ID to name, for the products whose ID is in <paramref name="wanted"/>.</summary>
    public static Dictionary<string, string> ReadNames(ReadOnlySpan<byte> data, IReadOnlySet<string> wanted) =>
        Read(data, wanted, NameFromYaml);

    /// <summary>
    /// Product ID to the game's Ubisoft space ID (<c>root.space_id</c>, a lower-case UUID), which names the game
    /// in Ubisoft's statistics. The same ID for every player; products without one are left out.
    /// </summary>
    public static Dictionary<string, string> ReadSpaceIds(ReadOnlySpan<byte> data, IReadOnlySet<string> wanted) =>
        Read(data, wanted, SpaceIdFromYaml);

    private static Dictionary<string, string> Read(ReadOnlySpan<byte> data, IReadOnlySet<string> wanted, Func<string, string?> pick)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        if (data.Length > MaxBytes)
        {
            throw new FormatException("Ubisoft configurations file is too large");
        }

        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var records = 0;
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            if (field != 1 || wire != 2)
            {
                r.Skip(wire);
                continue;
            }

            if (++records > MaxRecords)
            {
                throw new FormatException("Ubisoft configurations file lists too many products");
            }

            var id = ReadRecord(r.ReadBytes(), out var yaml);
            if (id is { } productId && wanted.Contains(productId) && !found.ContainsKey(productId) && yaml.Length is > 0 and <= MaxYamlBytes
                && pick(Encoding.UTF8.GetString(yaml)) is { } value)
            {
                found[productId] = value;
            }
        }

        return found;
    }

    private static string? ReadRecord(ReadOnlySpan<byte> data, out ReadOnlySpan<byte> yaml)
    {
        string? id = null;
        yaml = default;
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            if (field == 1 && wire == 0)
            {
                var v = r.ReadVarint();
                id = v is > 0 and <= uint.MaxValue ? v.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            }
            else if (field == 3 && wire == 2)
            {
                yaml = r.ReadBytes();
            }
            else
            {
                r.Skip(wire);
            }
        }

        return id;
    }

    /// <summary>
    /// <c>root.name</c>; when it is a key of the default localizations (Ubisoft uses keys like <c>l1</c>,
    /// <c>NAME</c> or <c>GAMENAME</c>), that key's text instead. Null when there is no usable name.
    /// </summary>
    internal static string? NameFromYaml(string yaml)
    {
        string? name = null;
        var section = "";
        var inDefault = false;
        var localized = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var indent = line.Length - line.TrimStart(' ').Length;
            if (indent == 0)
            {
                section = line.TrimEnd();
                inDefault = false;
                continue;
            }

            if (section == "root:" && indent == 2 && name is null && KeyValue(line) is ("name", var n))
            {
                name = n;
            }
            else if (section == "localizations:" && indent == 2)
            {
                inDefault = line.Trim() == "default:";
            }
            else if (inDefault && indent == 4 && KeyValue(line) is ({ } key, { } text))
            {
                localized.TryAdd(key, text);
            }
        }

        if (name is not null && localized.TryGetValue(name, out var l))
        {
            name = l;
        }

        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary><c>root.space_id</c> when it is a UUID and not all zeroes; null otherwise.</summary>
    private static string? SpaceIdFromYaml(string yaml)
    {
        var section = "";
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var indent = line.Length - line.TrimStart(' ').Length;
            if (indent == 0)
            {
                section = line.TrimEnd();
            }
            else if (section == "root:" && indent == 2 && KeyValue(line) is ("space_id", { } value))
            {
                return Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty ? id.ToString("D") : null;
            }
        }

        return null;
    }

    private static (string? Key, string? Value) KeyValue(string line)
    {
        var t = line.Trim();
        var colon = t.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return (null, null);
        }

        var key = t[..colon];
        var value = t[(colon + 1)..].Trim();
        return key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? (key, Unquote(value)) : (null, null);
    }

    /// <summary>YAML's two quote styles, as single-line scalars only.</summary>
    private static string Unquote(string v)
    {
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'')
        {
            return v[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        if (v.Length >= 2 && v[0] == '"' && v[^1] == '"')
        {
            return v[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        }

        return v;
    }
}
