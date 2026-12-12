using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Omnishelf.Formats;

/// <summary>The identity an <c>appxmanifest.xml</c> declares.</summary>
public sealed record PackageIdentity(string Name, string Publisher)
{
    private const string Crockford = "0123456789abcdefghjkmnpqrstvwxyz";

    /// <summary>
    /// The package family name Windows derives from this identity: Name, underscore, and the
    /// publisher ID (first 8 bytes of SHA-256 over the UTF-16LE publisher, as 13 base-32 characters).
    /// </summary>
    public string FamilyName => $"{Name}_{PublisherId(Publisher)}";

    public static string PublisherId(string publisher)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        var hash = SHA256.HashData(Encoding.Unicode.GetBytes(publisher));
        ulong bits = 0;
        for (var i = 0; i < 8; i++)
        {
            bits = (bits << 8) | hash[i];
        }

        // 64 bits, padded with one zero bit to 65, read as 13 groups of 5 from the top.
        var sb = new StringBuilder(13);
        for (var group = 0; group < 13; group++)
        {
            var shift = 59 - (group * 5);
            var value = shift >= 0 ? (int)((bits >> shift) & 0x1F) : (int)((bits << 1) & 0x1F);
            sb.Append(Crockford[value]);
        }

        return sb.ToString();
    }
}

/// <summary>Reads the Identity element of an <c>appxmanifest.xml</c>, with DTDs prohibited.</summary>
public static class PackageManifest
{
    public const long MaxBytes = 1024 * 1024;

    public static PackageIdentity? ParseIdentity(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        try
        {
            using var sr = new StringReader(xml);
            using var r = XmlReader.Create(sr, settings);
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "Identity")
                {
                    var name = r.GetAttribute("Name")?.Trim();
                    var publisher = r.GetAttribute("Publisher")?.Trim();
                    return string.IsNullOrEmpty(name) || string.IsNullOrEmpty(publisher) || name.Length > 50 || publisher.Length > 8192
                        ? null
                        : new PackageIdentity(name, publisher);
                }
            }
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Bad package manifest at line {ex.LineNumber}");
        }

        return null;
    }
}
