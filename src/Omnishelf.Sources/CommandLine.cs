using System.Text;

namespace Omnishelf.Sources;

/// <summary>
/// Splits a launcher-supplied argument string into a list, so it is passed with
/// ArgumentList and never re-parsed by a shell. Quotes group words and are removed.
/// </summary>
public static class CommandLine
{
    public static IReadOnlyList<string> Split(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            return [];
        }

        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        foreach (var c in args)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
