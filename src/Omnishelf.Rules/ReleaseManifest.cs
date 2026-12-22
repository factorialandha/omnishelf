using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Omnishelf.Rules;

/// <summary>
/// A signed statement, made by the release job after final packaging, of exactly which full update package a
/// release is: its file name, byte length, SHA-256, version, architecture and channel. The update feed's own hash
/// comes from the same place as the package, so whoever could change one could change both; this manifest is
/// signed with a key that only the protected release job holds, and the app pins the matching public key
/// (<see cref="ReleaseKeys"/>). Same signature scheme as the rules bundle (ECDSA P-256, SHA-256, 64-byte r||s),
/// with its own domain prefix so neither key can ever vouch for the other's data.
/// </summary>
public sealed partial record ReleaseManifest(string PackageId, string Version, string Channel, string Architecture, string FileName, long Size, string Sha256)
{
    public const int Format = 1;

    /// <summary>The most a manifest file may hold; it is a few hundred bytes.</summary>
    public const int MaxBytes = 4096;

    private static readonly byte[] Domain = Encoding.ASCII.GetBytes("omnishelf-release-v1\n");

    private static readonly string[] Fields = ["format", "packageId", "version", "channel", "architecture", "fileName", "size", "sha256"];

    /// <summary>The release asset that holds the manifest for one package (its signature is this name plus ".sig").</summary>
    public static string AssetName(string packageId, string version, string channel) => $"{packageId}-{version}-{channel}.release.json";

    /// <summary>The architecture a channel is for ("win-x64-beta" is "x64").</summary>
    public static string? ArchitectureOf(string channel) => ChannelPattern().Match(channel) is { Success: true } m ? m.Groups["arch"].Value : null;

    /// <summary>The manifest's bytes, exactly as they are signed and published.</summary>
    public byte[] ToBytes()
    {
        Validate(this);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("format", Format);
            json.WriteString("packageId", PackageId);
            json.WriteString("version", Version);
            json.WriteString("channel", Channel);
            json.WriteString("architecture", Architecture);
            json.WriteString("fileName", FileName);
            json.WriteNumber("size", Size);
            json.WriteString("sha256", Sha256);
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Parses a manifest strictly (exact fields, checked values). Call only on bytes whose signature verified.</summary>
    public static ReleaseManifest Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new RulesFormatException("Release manifest is too large.");
        }

        try
        {
            using var doc = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 2 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new RulesFormatException("Release manifest is not an object.");
            }

            var names = root.EnumerateObject().Select(p => p.Name).ToList();
            if (names.Count != Fields.Length || names.Distinct(StringComparer.Ordinal).Count() != Fields.Length || !Fields.All(names.Contains))
            {
                throw new RulesFormatException("Release manifest fields are not the expected ones.");
            }

            if (root.GetProperty("format").GetInt32() != Format)
            {
                throw new RulesFormatException("Unknown release manifest format.");
            }

            var manifest = new ReleaseManifest(
                Text(root, "packageId"), Text(root, "version"), Text(root, "channel"), Text(root, "architecture"),
                Text(root, "fileName"), root.GetProperty("size").GetInt64(), Text(root, "sha256"));
            Validate(manifest);
            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            throw new RulesFormatException("Release manifest is malformed.", ex);
        }
    }

    public static byte[] Sign(ReadOnlySpan<byte> manifest, ECDsa privateKey) =>
        privateKey.SignData(Message(manifest), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <summary>True only if <paramref name="signature"/> is exactly 64 bytes and verifies under one of the keys.</summary>
    public static bool Verify(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature, IReadOnlyList<ECDsa> keys)
    {
        if (signature.Length != RulesSignature.SignatureLength || keys.Count == 0 || manifest.Length > MaxBytes)
        {
            return false;
        }

        var message = Message(manifest);
        foreach (var key in keys)
        {
            if (key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The file's SHA-256, lower-case hex.</summary>
    public static string HashOf(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    private static byte[] Message(ReadOnlySpan<byte> manifest)
    {
        var message = new byte[Domain.Length + manifest.Length];
        Domain.CopyTo(message, 0);
        manifest.CopyTo(message.AsSpan(Domain.Length));
        return message;
    }

    private static string Text(JsonElement root, string name) => root.GetProperty(name).GetString() ?? throw new FormatException(name);

    private static void Validate(ReleaseManifest m)
    {
        if (!IdPattern().IsMatch(m.PackageId)
            || !VersionPattern().IsMatch(m.Version)
            || ArchitectureOf(m.Channel) is not { } arch
            || arch != m.Architecture
            || !FilePattern().IsMatch(m.FileName)
            || m.Size <= 0
            || !HashPattern().IsMatch(m.Sha256))
        {
            throw new RulesFormatException("Release manifest has a field out of range.");
        }
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{0,63}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[0-9]{1,9}\.[0-9]{1,9}\.[0-9]{1,9}(-[0-9A-Za-z.]{1,32})?$")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^win-(?<arch>x64|arm64)(-beta)?$")]
    private static partial Regex ChannelPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,159}\.nupkg$")]
    private static partial Regex FilePattern();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex HashPattern();
}

/// <summary>Public keys pinned in this build for release manifests, and whether a release without one is still accepted.</summary>
public static class ReleaseKeys
{
    /// <summary>
    /// SubjectPublicKeyInfo (DER, base64) of the current release key and, during a rotation, the next one. Its private
    /// key is the OMNISHELF_RELEASE_KEY secret of the protected release jobs. Empty until that key exists: then no
    /// manifest can be trusted, and updates rely on the feed hash and the package check as before.
    /// </summary>
    private static readonly string[] PinnedBase64 = [];

    public static IReadOnlyList<byte[]> Pinned { get; } = [.. PinnedBase64.Select(Convert.FromBase64String)];

    /// <summary>
    /// Whether an update without a manifest is refused. Off while releases that predate manifests are still the newest
    /// on either channel; turned on in the first build released after signed manifests are published, so a client
    /// never requires something the feed doesn't have yet.
    /// </summary>
    public const bool RequireManifest = false;
}
