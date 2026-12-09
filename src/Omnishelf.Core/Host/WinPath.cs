namespace Omnishelf.Core.Host;

/// <summary>
/// Windows path rules, implemented by hand so they behave the same when tests run on Linux.
/// Threat T3: canonicalise paths and reject UNC and device paths.
/// </summary>
public static class WinPath
{
    /// <summary>
    /// Returns a canonical absolute path like <c>C:\Games\Foo</c>, or null when the input is
    /// relative, a UNC share, a device path, contains control characters or climbs above its root.
    /// </summary>
    public static string? Canonicalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 1024)
        {
            return null;
        }

        foreach (var c in path)
        {
            if (c < 0x20 || c == '"' || c == '<' || c == '>' || c == '|' || c == '*' || c == '?')
            {
                return null;
            }
        }

        var p = path.Trim().Replace('/', '\\');

        // UNC (\\server\share), device (\\.\, \\?\) and rooted-without-drive (\foo) paths are refused.
        if (p.StartsWith('\\'))
        {
            return null;
        }

        if (p.Length < 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\')
        {
            return null;
        }

        var drive = char.ToUpperInvariant(p[0]);
        var parts = new List<string>();
        foreach (var segment in p[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            // Alternate data streams (file.txt:stream) are refused; ':' only belongs after the drive letter.
            if (segment.Contains(':', StringComparison.Ordinal))
            {
                return null;
            }

            // Windows ignores trailing dots and spaces, which lets "config.vdf." dodge a deny pattern.
            var trimmed = segment.TrimEnd('.', ' ');
            if (trimmed.Length == 0)
            {
                return null;
            }

            parts.Add(trimmed);
        }

        return parts.Count == 0 ? $"{drive}:\\" : $"{drive}:\\{string.Join('\\', parts)}";
    }

    public static string Combine(string root, params string[] parts)
    {
        var all = new List<string> { root.TrimEnd('\\', '/') };
        all.AddRange(parts.Select(x => x.Trim('\\', '/')));
        return string.Join('\\', all);
    }

    public static string GetFileName(string path)
    {
        var p = path.TrimEnd('\\', '/');
        var i = p.LastIndexOfAny(['\\', '/']);
        return i < 0 ? p : p[(i + 1)..];
    }

    public static string? GetDirectoryName(string path)
    {
        var p = path.TrimEnd('\\', '/');
        var i = p.LastIndexOfAny(['\\', '/']);
        if (i < 0)
        {
            return null;
        }

        return i == 2 && p[1] == ':' ? p[..3] : p[..i];
    }

    /// <summary>True when <paramref name="child"/> is <paramref name="parent"/> or sits inside it (both canonical).</summary>
    public static bool IsUnder(string child, string parent)
    {
        var parentWithSep = parent.EndsWith('\\') ? parent : parent + "\\";
        return string.Equals(child, parent, StringComparison.OrdinalIgnoreCase)
            || child.StartsWith(parentWithSep, StringComparison.OrdinalIgnoreCase);
    }
}
