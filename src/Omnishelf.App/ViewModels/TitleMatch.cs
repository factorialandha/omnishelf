namespace Omnishelf.App.ViewModels;

/// <summary>
/// The key two launchers' copies of one game share, for <see cref="DuplicateMerge"/>. Stores spell titles
/// differently ("Tom Clancy's Rainbow Six® Siege" and "Tom Clancy’s Rainbow Six Siege") and sell editions
/// under their own names ("Grand Theft Auto V Legacy" on Steam, "Grand Theft Auto V" in Rockstar), so
/// the key drops punctuation and a closing edition name. Only names that never make a different game
/// are dropped: "Java Edition", "Special Edition", "Remastered" and the like stay part of the title.
/// </summary>
internal static class TitleMatch
{
    /// <summary>Trailing words that only name an edition of the same game, with or without "edition".</summary>
    private static readonly string[][] BareSuffixes =
    [
        ["legacy"],
        ["enhanced"],
        ["goty"],
        ["game", "of", "the", "year"],
    ];

    /// <summary>Trailing words that name an edition only when "edition" follows them.</summary>
    private static readonly string[][] EditionWords =
    [
        ["standard"],
        ["deluxe"],
        ["digital", "deluxe"],
        ["gold"],
        ["ultimate"],
        ["complete"],
        ["definitive"],
        ["premium"],
        ["pc"],
        ["windows"],
        ["legacy"],
        ["enhanced"],
        ["goty"],
        ["game", "of", "the", "year"],
    ];

    /// <summary>Trailing platform names: "for Windows 10", "Windows 10", "for PC", "PC".</summary>
    private static readonly string[][] PlatformSuffixes =
    [
        ["for", "windows", "10"],
        ["for", "windows"],
        ["windows", "10"],
        ["for", "pc"],
        ["pc"],
    ];

    public static string Key(string title)
    {
        var words = Words(GameTileViewModel.TitleKey(title));

        // Strip one edition name and one platform name, in either order, but never the whole title.
        for (var pass = 0; pass < 2; pass++)
        {
            if (!(StripPlatform(words) | StripEdition(words)))
            {
                break;
            }
        }

        return string.Join(' ', words);
    }

    private static bool StripEdition(List<string> words)
    {
        if (words.Count >= 2 && words[^1] == "edition")
        {
            foreach (var e in EditionWords)
            {
                if (EndsWith(words, e, offset: 1) && words.Count > e.Length + 1)
                {
                    words.RemoveRange(words.Count - e.Length - 1, e.Length + 1);
                    return true;
                }
            }

            return false;
        }

        foreach (var s in BareSuffixes)
        {
            if (EndsWith(words, s, offset: 0) && words.Count > s.Length)
            {
                words.RemoveRange(words.Count - s.Length, s.Length);
                return true;
            }
        }

        return false;
    }

    private static bool StripPlatform(List<string> words)
    {
        foreach (var s in PlatformSuffixes)
        {
            if (EndsWith(words, s, offset: 0) && words.Count > s.Length)
            {
                words.RemoveRange(words.Count - s.Length, s.Length);
                return true;
            }
        }

        return false;
    }

    private static bool EndsWith(List<string> words, string[] suffix, int offset)
    {
        var start = words.Count - offset - suffix.Length;
        if (start < 0)
        {
            return false;
        }

        for (var i = 0; i < suffix.Length; i++)
        {
            if (words[start + i] != suffix[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Letters and digits only: apostrophes join ("clancy's" is "clancys"), "&amp;" reads as "and", and every
    /// other mark (":", "-", "—", ".", brackets) separates words.
    /// </summary>
    private static List<string> Words(string sortKey)
    {
        var words = new List<string>();
        var sb = new System.Text.StringBuilder();
        void Flush()
        {
            if (sb.Length > 0)
            {
                words.Add(sb.ToString());
                sb.Clear();
            }
        }

        foreach (var c in sortKey)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (c is '\'' or '’' or '‘' or 'ʼ')
            {
                // Joins: nothing to add.
            }
            else if (c == '&')
            {
                Flush();
                words.Add("and");
            }
            else
            {
                Flush();
            }
        }

        Flush();
        return words;
    }
}
