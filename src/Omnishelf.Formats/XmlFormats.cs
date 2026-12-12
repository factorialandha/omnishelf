using System.Xml;

namespace Omnishelf.Formats;

/// <summary>What we need from an EA game's <c>__Installer\installerdata.xml</c>.</summary>
public sealed record EaInstallerData(IReadOnlyList<string> ContentIds, string? Title);

/// <summary>
/// XML readers with DTD processing prohibited, no resolver and a character cap (threats T2, XXE).
/// </summary>
public static class XmlFormats
{
    public const long MaxCharacters = 2 * 1024 * 1024;

    private static XmlReaderSettings Settings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters,
        MaxCharactersFromEntities = 0,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
    };

    /// <summary>
    /// Reads content IDs and an English title. Handles the newer <c>DiPManifest</c> layout
    /// (contentIDs/contentID, gameTitles/gameTitle) and the older one (metadata/localeInfo/title).
    /// </summary>
    public static EaInstallerData ParseEaInstallerData(string xml)
    {
        var ids = new List<string>();
        string? enTitle = null, anyTitle = null;
        try
        {
            using var sr = new StringReader(xml);
            using var r = XmlReader.Create(sr, Settings());
            string? locale = null;
            r.MoveToContent();
            while (!r.EOF)
            {
                if (r.NodeType != XmlNodeType.Element)
                {
                    r.Read();
                    continue;
                }

                switch (r.LocalName)
                {
                    case "contentID":
                        // ReadElementContentAsString moves to the next node itself.
                        var id = r.ReadElementContentAsString().Trim();
                        if (id.Length > 0 && ids.Count < 20 && !ids.Contains(id))
                        {
                            ids.Add(id);
                        }

                        break;
                    case "gameTitle":
                    case "title":
                        var loc = r.GetAttribute("locale") ?? locale;
                        var t = r.ReadElementContentAsString().Trim();
                        if (t.Length is > 0 and < 256)
                        {
                            anyTitle ??= t;
                            if (loc is not null && loc.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            {
                                enTitle ??= t;
                            }
                        }

                        break;
                    case "localeInfo":
                        locale = r.GetAttribute("locale");
                        r.Read();
                        break;
                    default:
                        r.Read();
                        break;
                }
            }
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Invalid XML at line {ex.LineNumber}");
        }

        return new EaInstallerData(ids, enTitle ?? anyTitle);
    }
}
