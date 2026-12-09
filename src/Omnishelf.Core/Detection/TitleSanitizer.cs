using System.Globalization;
using System.Text;

namespace Omnishelf.Core.Detection;

/// <summary>
/// One cleanup for every source's titles, applied in <see cref="DetectionRunner"/> so no source can skip it.
/// Lone surrogates become U+FFFD; control and invisible format characters (bidi overrides and the like) are
/// dropped, except the zero-width joiner that emoji sequences need; HTML entities are decoded; the result is trimmed and capped.
/// </summary>
public static class TitleSanitizer
{
    public const int MaxLength = 200;

    private const char ZeroWidthJoiner = '\u200D';

    /// <summary>The cleaned title, or null when nothing displayable is left.</summary>
    public static string? Clean(string? title)
    {
        if (string.IsNullOrEmpty(title))
        {
            return null;
        }

        // Steam stores some names HTML-escaped ("Blade &amp; Sorcery"). Decoded once, before the
        // filter below, so an escaped control character is still dropped.
        if (title.Contains('&', StringComparison.Ordinal) && title.Contains(';', StringComparison.Ordinal))
        {
            title = System.Net.WebUtility.HtmlDecode(title);
        }

        var sb = new StringBuilder(Math.Min(title.Length, MaxLength * 2));
        for (var i = 0; i < title.Length; i++)
        {
            var c = title[i];
            if (char.IsHighSurrogate(c) && i + 1 < title.Length && char.IsLowSurrogate(title[i + 1]))
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(title, i);
                if (category is not (UnicodeCategory.Format or UnicodeCategory.Control))
                {
                    sb.Append(c).Append(title[i + 1]);
                }

                i++;
                continue;
            }

            if (char.IsSurrogate(c))
            {
                sb.Append('\uFFFD');
                continue;
            }

            if (char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format && c != ZeroWidthJoiner)
            {
                continue;
            }

            sb.Append(c);
        }

        var cleaned = sb.ToString().Trim();
        if (cleaned.Length > MaxLength)
        {
            // Don't cut a surrogate pair in half.
            var end = char.IsHighSurrogate(cleaned[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
            cleaned = cleaned[..end].TrimEnd();
        }

        return cleaned.Length == 0 ? null : cleaned;
    }
}
