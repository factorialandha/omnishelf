using System.Text;
using System.Text.RegularExpressions;

namespace Omnishelf.Core.Host;

/// <summary>
/// A Windows path glob, matched against a whole canonical path, case-insensitively.
/// <c>**</c> matches across folders, <c>*</c> within one folder.
/// </summary>
public sealed class Glob
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private readonly Regex regex;

    public Glob(string pattern)
    {
        Pattern = pattern;
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                sb.Append(".*");
                i++;
            }
            else if (c == '*')
            {
                sb.Append(@"[^\\]*");
            }
            else if (c == '/' || c == '\\')
            {
                sb.Append(@"\\");
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        sb.Append(@"\z");
        regex = new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    }

    public string Pattern { get; }

    public bool IsMatch(string canonicalPath) => regex.IsMatch(canonicalPath);

    public override string ToString() => Pattern;
}
