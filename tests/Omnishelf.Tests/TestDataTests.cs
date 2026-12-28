using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>
/// Test data uses made-up IDs only. Values that must never be in this repository are listed here by their
/// SHA-256, so the list itself gives nothing away: lower-case UUID text, hashed as UTF-8.
/// </summary>
public sealed partial class TestDataTests
{
    private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
    {
        "72aede853c3da1d1b0a82315fc732b8b90abdf91d04681bc0c175702f6adc5d9",
        "844b341b2cf85e01af1ddbf1abee866310cfbc9a1ba2b1ad509450a48715ee99",
    };

    [GeneratedRegex("[0-9a-f]{8}-?(?:[0-9a-f]{4}-?){3}[0-9a-f]{12}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 10_000)]
    private static partial Regex Uuid();

    private static bool IsRefused(string text) => Uuid().Matches(text)
        .Any(m => Guid.TryParseExact(m.Value.Replace("-", "", StringComparison.Ordinal), "N", out var id)
            && Refused.Contains(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString("D"))))));

    [Fact]
    public void No_file_in_the_repository_holds_a_refused_id()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Omnishelf.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var skipped = new[] { "bin", "obj", "node_modules", ".git" };
        var files = root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => f.Length < 1024 * 1024 && !Path.GetRelativePath(root.FullName, f.FullName).Split(Path.DirectorySeparatorChar).Any(skipped.Contains))
            .ToList();
        Assert.True(files.Count > 100);
        // A NUL byte means a binary file (an image, a font), which isn't searched.
        Assert.DoesNotContain(files, f => File.ReadAllText(f.FullName) is var text && !text.Contains('\0', StringComparison.Ordinal) && IsRefused(text));
    }

    [Fact]
    public void The_pattern_finds_ids_with_and_without_dashes()
    {
        Assert.Equal(2, Uuid().Count(@"\savegames\11111111-2222-3333-4444-555555555555\x 11111111222233334444555555555555"));
    }
}
