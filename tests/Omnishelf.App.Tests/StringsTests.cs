using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Omnishelf.App.Resources;
using Xunit;

namespace Omnishelf.App.Tests;

/// <summary>All user-facing text lives in Strings.resx, and Strings.cs exposes exactly its names.</summary>
public sealed partial class StringsTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Omnishelf.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine([dir!.FullName, .. parts]);
    }

    private static Dictionary<string, string> Resx() =>
        XDocument.Load(RepoFile("src", "Omnishelf.App", "Resources", "Strings.resx")).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);

    private static List<PropertyInfo> Properties() =>
        [.. typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(string))];

    [Fact]
    public void Every_string_in_the_file_has_a_property_and_every_property_a_string()
    {
        var resx = Resx();
        var props = Properties();
        Assert.Equal(resx.Keys.Order(StringComparer.Ordinal), props.Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var p in props)
        {
            Assert.Equal(resx[p.Name], (string)p.GetValue(null)!);
        }
    }

    [Fact]
    public void Every_format_string_formats()
    {
        object[] args = ["a", "b", "c", "d", "e"];
        foreach (var (name, text) in Resx())
        {
            var ex = Record.Exception(() => string.Format(CultureInfo.InvariantCulture, text, args));
            Assert.True(ex is null, $"{name}: {ex?.Message}");
        }
    }

    [Fact]
    public void Every_translation_uses_only_the_placeholders_the_code_fills()
    {
        // A translated {2} where the code passes two values would throw when shown. Each translation
        // (Strings.xx.resx) may use at most the placeholders of the neutral text.
        var neutral = Resx();
        var folder = Path.GetDirectoryName(RepoFile("src", "Omnishelf.App", "Resources", "Strings.resx"))!;
        foreach (var file in Directory.EnumerateFiles(folder, "Strings.*.resx"))
        {
            foreach (var d in XDocument.Load(file).Root!.Elements("data"))
            {
                var name = (string)d.Attribute("name")!;
                Assert.True(neutral.TryGetValue(name, out var text), $"{Path.GetFileName(file)}: {name} isn't in Strings.resx");
                Assert.True(MaxPlaceholder((string)d.Element("value")!) <= MaxPlaceholder(text), $"{Path.GetFileName(file)}: {name} uses a placeholder the code doesn't fill");
            }
        }
    }

    private static int MaxPlaceholder(string text) =>
        Placeholder().Matches(text).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(-1).Max();

    [GeneratedRegex(@"(?<!\{)\{(\d+)[^}]*\}")]
    private static partial Regex Placeholder();

    [Fact]
    public void Every_string_is_used()
    {
        var source = string.Concat(Directory.EnumerateFiles(RepoFile("src", "Omnishelf.App"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".axaml", StringComparison.Ordinal))
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.EndsWith("Strings.cs", StringComparison.Ordinal))
            .Select(File.ReadAllText));
        var unused = Resx().Keys.Where(k => !Regex.IsMatch(source, $@"Strings\.{k}\b")).ToList();
        Assert.Empty(unused);
    }

    [Fact]
    public void The_window_has_no_text_typed_into_it()
    {
        // Text, labels, tooltips and accessible names come from Strings; a literal here would skip translation.
        var xaml = File.ReadAllText(RepoFile("src", "Omnishelf.App", "Views", "MainWindow.axaml"));
        var literals = Literal().Matches(xaml).Where(m => m.Groups[2].Value.Any(char.IsLetter)).Select(m => m.Value).ToList();
        Assert.Empty(literals);
        Assert.DoesNotMatch("StringFormat='", xaml);
    }

    [GeneratedRegex(@"\s(Text|Content|Header|ToolTip\.Tip|PlaceholderText|AutomationProperties\.Name|Title|Watermark)=""([^""{][^""]*)""")]
    private static partial Regex Literal();
}
