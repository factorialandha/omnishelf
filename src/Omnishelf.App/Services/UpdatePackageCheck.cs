using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Omnishelf.App.Services;

/// <summary>What the updater needs to know about a validly signed file's signer.</summary>
/// <param name="SubjectNames">The subject's CN and O values, read by OID.</param>
/// <param name="IssuerCommonName">The issuing CA's CN.</param>
/// <param name="Ekus">The leaf certificate's enhanced key usage OIDs.</param>
/// <param name="RootThumbprint">The thumbprint of the chain's root, upper case.</param>
public sealed record SignerFacts(IReadOnlyList<string> SubjectNames, string? IssuerCommonName, IReadOnlyList<string> Ekus, string? RootThumbprint)
{
    private const string CnOid = "2.5.4.3";
    private const string OOid = "2.5.4.10";

    public static SignerFacts From(X509Certificate2 cert)
    {
        ArgumentNullException.ThrowIfNull(cert);
        var ekus = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>()
            .SelectMany(e => e.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>())
            .Select(o => o.Value).OfType<string>().ToList();

        string? root = null;
        using (var chain = new X509Chain())
        {
            // Revocation isn't checked online (see Authenticode); the chain is only for its root.
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            // WinVerifyTrust has already accepted the signature, timestamp included. Microsoft's leaf certificates on
            // files we ship (WinRT.Runtime, Microsoft.Windows.SDK.NET, HarfBuzzSharp) have expired since they were
            // timestamped, and a chain built for "now" would then find no root and refuse them.
            chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
            if (chain.Build(cert) && chain.ChainElements.Count > 0)
            {
                root = chain.ChainElements[^1].Certificate.Thumbprint?.ToUpperInvariant();
            }

            foreach (var element in chain.ChainElements)
            {
                element.Certificate.Dispose();
            }
        }

        return new SignerFacts(
            [.. Values(cert.SubjectName, CnOid), .. Values(cert.SubjectName, OOid)],
            Values(cert.IssuerName, CnOid).FirstOrDefault(),
            ekus,
            root);
    }

    /// <summary>The values of one attribute, read per RDN by OID, so a comma inside a quoted value can't fake one.</summary>
    public static IEnumerable<string> Values(X500DistinguishedName name, string oid)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (!rdn.HasMultipleElements && rdn.GetSingleElementType().Value == oid && rdn.GetSingleElementValue() is { } value)
            {
                yield return value;
            }
        }
    }
}

/// <summary>
/// The checks Velopack doesn't do (tech design, "Update integrity"), run before a downloaded update is
/// applied. Every file in the package is looked at by content: anything that starts like a Windows
/// program ("MZ") must be signed by a pinned publisher, whatever its name; runtime config files may
/// not add startup hooks or probing paths (a .runtimeconfig.dev.json is refused outright); deps files may not point outside the package; and any other
/// file type not on a short list is refused. Velopack itself checks the SHA-256 against the feed and
/// refuses downgrades.
/// </summary>
public static partial class UpdatePackageCheck
{
    /// <summary>Our certificate's subject (CN or O, matched by OID).</summary>
    public const string OurPublisher = "IT Strategy LLC";

    /// <summary>
    /// Azure Artifact Signing's issuing CAs under "Microsoft ID Verified Code Signing PCA 2021": "Microsoft ID
    /// Verified CS EOC CA 01" to "04" and "… AOC CA 01" to "04". Microsoft rotates our short-lived certificate
    /// between them (the 2026-12-06 main build got AOC CA 04 after EOC before), so the CA family is matched, not
    /// one CA. The pinned identity EKU below is what makes a certificate ours.
    /// </summary>
    public static bool IsArtifactSigningIssuer(string? issuer) => issuer is not null && IssuerPattern().IsMatch(issuer);

    [System.Text.RegularExpressions.GeneratedRegex(@"\AMicrosoft ID Verified CS [AE]OC CA 0[1-9]\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex IssuerPattern();

    /// <summary>
    /// Artifact Signing's identity-validation EKU for our account (pinned from the first main build,
    /// run 1710; ci/check-signatures.ps1 logs it). Another Artifact Signing customer's certificate, even
    /// with our name, carries a different one.
    /// </summary>
    public const string OurEku = "1.3.6.1.4.1.311.97.919550266.945114904.867508427.563734790";

    /// <summary>Microsoft Root Certificate Authority 2010 and 2011: the roots Microsoft's own files chain to.</summary>
    public static readonly IReadOnlySet<string> MicrosoftRoots = new HashSet<string>(StringComparer.Ordinal)
    {
        "3B1EFD3A66EA28B16697394703A72CA340A05BD5",
        "8F43288AD272F3103B6FB1428485EA3014C0BCFE",
    };

    /// <summary>Non-program files a package may hold (ours, plus what Velopack adds to a nupkg).</summary>
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".ico", ".png", ".ttf", ".otf", ".txt", ".md", ".pdb", ".xml", ".nuspec", ".rels", ".psmdcp",
    };

    /// <summary>
    /// The metadata file vpk writes into every package (id, version, channel, main exe). Allowed at exactly this
    /// path only: without it every real update was refused and shown as "Couldn't check for updates".
    /// </summary>
    public const string VelopackVersionFile = "lib/app/sq.version";

    /// <summary>The vpk packId (ci/pipeline.yml); never the data folder's name (InstallerTests).</summary>
    public const string PackageId = "OmnishelfApp";

    /// <summary>The program Velopack starts after an update.</summary>
    public const string MainExe = "Omnishelf.exe";

    private const int MaxMetadataBytes = 16 * 1024;

    private sealed record PackageMetadata(string? Id, string? Version, string? MainExe);

    /// <summary>id, version and mainExe from nuspec-shaped XML; null if it is too big, has a DTD or isn't XML.</summary>
    private static PackageMetadata? ReadMetadata(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxMetadataBytes)
        {
            return null;
        }

        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxMetadataBytes,
            });
            var metadata = XDocument.Load(reader).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            string? Value(string local) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == local)?.Value.Trim();
            return metadata is null ? null : new PackageMetadata(Value("id"), Value("version"), Value("mainExe"));
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public const long MaxPackageBytes = 512L * 1024 * 1024;
    public const long MaxUnpackedBytes = 1024L * 1024 * 1024;
    public const int MaxEntries = 5000;
    private const int MaxConfigBytes = 4 * 1024 * 1024;

    /// <summary>Ours (subject, Artifact Signing CA and identity EKU) or Microsoft's (chains to a pinned root).</summary>
    public static bool IsTrustedSigner(SignerFacts? signer)
    {
        if (signer is null)
        {
            return false;
        }

        var ours = signer.SubjectNames.Contains(OurPublisher, StringComparer.Ordinal)
            && IsArtifactSigningIssuer(signer.IssuerCommonName)
            && signer.Ekus.Contains(OurEku, StringComparer.Ordinal);
        var microsoft = signer.RootThumbprint is { } root && MicrosoftRoots.Contains(root)
            && signer.SubjectNames.Contains("Microsoft Corporation", StringComparer.Ordinal);
        return ours || microsoft;
    }

    /// <summary>
    /// Checks every entry of the package, unpacking programs to numbered names in <paramref name="staging"/>
    /// for <paramref name="signerOf"/> (the facts of a validly signed file, or null). Returns the entries
    /// that failed and why; empty means the package passed. Throws <see cref="InvalidDataException"/> for
    /// a package that isn't a sane zip (too big, too many entries, or with no programs at all).
    /// <paramref name="expectedVersion"/> is the version the feed offered; null (the CI check) takes the package's
    /// own nuspec version.
    /// </summary>
    public static IReadOnlyList<string> Check(string package, string staging, Func<string, SignerFacts?> signerOf, string? expectedVersion = null)
    {
        ArgumentNullException.ThrowIfNull(signerOf);
        if (new FileInfo(package).Length > MaxPackageBytes)
        {
            throw new InvalidDataException("Update package is too large");
        }

        Directory.CreateDirectory(staging);
        var stagingRoot = Path.GetFullPath(staging);
        var failed = new List<string>();
        var programs = 0;
        long unpacked = 0;
        using var zip = ZipFile.OpenRead(package);
        if (zip.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException("Update package has too many entries");
        }

        var index = 0;
        PackageMetadata? versionFile = null;
        PackageMetadata? nuspec = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (!seen.Add(name))
            {
                // Two entries Windows sees as one file (case, or / against \): the check and the installer could read different ones.
                failed.Add($"{name}: duplicate entry");
                continue;
            }

            if (name.EndsWith('/'))
            {
                continue; // A folder.
            }

            unpacked += entry.Length;
            if (unpacked > MaxUnpackedBytes)
            {
                throw new InvalidDataException("Update package unpacks too large");
            }

            if (StartsWithMz(entry))
            {
                // Each program gets a numbered name of our own, so no entry name can climb out of staging.
                var target = Path.Combine(stagingRoot, $"{index++}{(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? ".dll" : ".exe")}");
                entry.ExtractToFile(target, overwrite: true);
                programs++;
                if (!IsTrustedSigner(signerOf(target)))
                {
                    failed.Add($"{name}: not signed by a pinned publisher");
                }

                continue;
            }

            var file = name[(name.LastIndexOf('/') + 1)..];
            if (file == "[Content_Types].xml")
            {
                continue; // Every nupkg has one.
            }

            if (name == VelopackVersionFile)
            {
                // Velopack's own copy of the package metadata, read by Update.exe: it names the exe that gets started.
                versionFile = ReadMetadata(entry);
                continue;
            }

            if (!name.Contains('/', StringComparison.Ordinal) && file.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase))
            {
                nuspec ??= ReadMetadata(entry);
            }

            if (!AllowedExtensions.Contains(Path.GetExtension(file)))
            {
                failed.Add($"{name}: file type not allowed");
            }
            else if (file.EndsWith(".runtimeconfig.dev.json", StringComparison.OrdinalIgnoreCase))
            {
                // A build-time file the host still reads (its probing paths); never part of a release.
                failed.Add($"{name}: dev runtime config not allowed");
            }
            else if (file.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) && !IsSafeRuntimeConfig(ReadText(entry)))
            {
                failed.Add($"{name}: runtime config adds a startup hook or probing path");
            }
            else if (file.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) && !IsSafeDeps(ReadText(entry)))
            {
                failed.Add($"{name}: deps file points outside the package");
            }
        }

        if (programs == 0)
        {
            throw new InvalidDataException("Update package has no programs");
        }

        var version = expectedVersion ?? nuspec?.Version;
        if (versionFile is null)
        {
            failed.Add($"{VelopackVersionFile}: missing or unreadable");
        }
        else if (versionFile.Id != PackageId || versionFile.MainExe != MainExe || version is null || versionFile.Version != version)
        {
            failed.Add($"{VelopackVersionFile}: not our package (id, main exe or version)");
        }

        return failed;
    }

    /// <summary>
    /// configProperties keys must be the runtime's own switches (System.*, Microsoft.*, Avalonia.*) and
    /// none of the startup hook switches may be on; host keys such as STARTUP_HOOKS or probing paths are refused.
    /// </summary>
    public static bool IsSafeRuntimeConfig(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            if (!doc.RootElement.TryGetProperty("runtimeOptions", out var options) || options.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (options.TryGetProperty("additionalProbingPaths", out _))
            {
                return false;
            }

            if (!options.TryGetProperty("configProperties", out var props))
            {
                return true;
            }

            if (props.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var p in props.EnumerateObject())
            {
                if (!RuntimeSwitch().IsMatch(p.Name) && !LibrarySwitches.Contains(p.Name))
                {
                    return false;
                }

                if (p.Name.Contains("StartupHook", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind != JsonValueKind.False)
                {
                    return false;
                }
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>No property name or string value may be rooted or climb up ("..").</summary>
    public static bool IsSafeDeps(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            return Walk(doc.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }

        static bool Walk(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Object => e.EnumerateObject().All(p => IsLocal(p.Name) && Walk(p.Value)),
            JsonValueKind.Array => e.EnumerateArray().All(Walk),
            JsonValueKind.String => IsLocal(e.GetString()!),
            _ => true,
        };

        static bool IsLocal(string s)
        {
            var p = s.Replace('\\', '/');
            return !(p.StartsWith('/') || p.Contains("../", StringComparison.Ordinal) || p == ".." || p.EndsWith("/..", StringComparison.Ordinal)
                || (p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0])));
        }
    }

    /// <summary>
    /// Feature switches our libraries write into the real runtimeconfig (MVVM Toolkit, C#/WinRT), allowed by exact
    /// name. Without them every real update was refused.
    /// </summary>
    private static readonly HashSet<string> LibrarySwitches = new(StringComparer.Ordinal)
    {
        "MVVMTOOLKIT_ENABLE_INOTIFYPROPERTYCHANGING_SUPPORT",
        "CSWINRT_USE_WINDOWS_UI_XAML_PROJECTIONS",
    };

    [GeneratedRegex(@"^(System|Microsoft|Avalonia)(\.[A-Za-z0-9_]+)+\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex RuntimeSwitch();

    private static bool StartsWithMz(ZipArchiveEntry entry)
    {
        if (entry.Length < 2)
        {
            return false;
        }

        using var s = entry.Open();
        Span<byte> head = stackalloc byte[2];
        return s.ReadAtLeast(head, 2, throwOnEndOfStream: false) == 2 && head[0] == (byte)'M' && head[1] == (byte)'Z';
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxConfigBytes)
        {
            return "";
        }

        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }
}
