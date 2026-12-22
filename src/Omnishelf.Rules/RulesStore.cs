using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;

namespace Omnishelf.Rules;

public enum RulesAcceptResult
{
    Accepted,

    /// <summary>No key is pinned in this build, so no downloaded bundle can be trusted.</summary>
    NoTrustedKey,

    /// <summary>Wrong length, tampered bytes, or signed by a key that is not pinned.</summary>
    BadSignature,

    /// <summary>Signed, but not a valid bundle (should never happen for a bundle we published).</summary>
    BadFormat,

    /// <summary>Not newer than the bundle in use or the last one accepted (a rollback or a replay).</summary>
    NotNewer,

    TooLarge,

    /// <summary>Verified and newer, but it couldn't be saved; the bundle in use is unchanged.</summary>
    WriteFailed,
}

/// <summary>
/// Picks the rules bundle in use and accepts newer downloaded ones.
/// <list type="bullet">
/// <item>The bundle built into the app is trusted as part of the signed app.</item>
/// <item>A downloaded bundle is used only if its signature verifies against a pinned key (before any
/// parsing), it parses strictly, and its version is higher than the built-in one and the last one accepted.</item>
/// <item>The last accepted version is saved only after a bundle verifies and parses.</item>
/// </list>
/// A generation (version floor, signature and bundle) is saved as one file, <c>rules.bin</c>: written to a temporary
/// file, flushed, then moved over the old one. That move is the commit: an interruption before it leaves the old
/// generation whole, after it the new one. <c>accepted-version</c> is also written after each commit as a second floor,
/// so rollback protection survives losing <c>rules.bin</c>. Builds before this one saved <c>rules.json</c> and
/// <c>rules.json.sig</c>: those are still read (and their floor kept) until the first generation is saved.
/// </summary>
public sealed class RulesStore : IDisposable
{
    private const string GenerationFile = "rules.bin";
    private const string LegacyBundleFile = "rules.json";
    private const string LegacySignatureFile = "rules.json.sig";
    private const string VersionFile = "accepted-version";

    /// <summary>"OSRULES1": the start of a saved generation, then the version (8 bytes), the signature and the bundle (each length-prefixed).</summary>
    private static ReadOnlySpan<byte> Magic => "OSRULES1"u8;

    private readonly string folder;
    private readonly List<ECDsa> keys = [];
    private long lastAccepted;

    /// <param name="folder">Where downloaded bundles are kept (for the app, %LOCALAPPDATA%\Omnishelf\rules).</param>
    /// <param name="pinnedKeys">Zero to two P-256 public keys (SubjectPublicKeyInfo DER): current and next, for rotation.
    /// A key that is not P-256 throws, so a wrong pin fails closed.</param>
    /// <param name="builtIn">The bundle built into the app (trusted).</param>
    public RulesStore(string folder, IReadOnlyList<byte[]> pinnedKeys, ReadOnlySpan<byte> builtIn)
    {
        ArgumentNullException.ThrowIfNull(pinnedKeys);
        if (pinnedKeys.Count > 2)
        {
            throw new ArgumentException("At most two pinned keys (current and next).", nameof(pinnedKeys));
        }

        this.folder = folder;
        try
        {
            foreach (var spki in pinnedKeys)
            {
                keys.Add(RulesSignature.ImportPinnedKey(spki));
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        BuiltIn = RulesBundle.Parse(builtIn);
        Current = BuiltIn;
        RemoveUnfinishedWrites();
        lastAccepted = ReadAcceptedVersion();
        LoadSaved();
    }

    /// <summary>Tests only: called at each step of saving a generation ("written", "committed"), to simulate a crash there.</summary>
    internal Action<string>? FaultAt { get; set; }

    public RulesBundle BuiltIn { get; }

    /// <summary>False when no key is pinned in this build: then nothing downloaded can ever be used.</summary>
    public bool CanAcceptDownloads => keys.Count > 0;

    /// <summary>The bundle in use: the newest of the built-in one and a verified downloaded one.</summary>
    public RulesBundle Current { get; private set; }

    /// <summary>The bundle bytes built into this assembly (rules/omnishelf-rules.json at build time).</summary>
    public static byte[] BuiltInBytes()
    {
        using var stream = typeof(RulesStore).Assembly.GetManifestResourceStream("Omnishelf.Rules.omnishelf-rules.json")
            ?? throw new InvalidOperationException("The built-in rules bundle is missing from the build.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The built-in bundle, parsed (for code that has no store, such as tests and the probe).</summary>
    public static RulesBundle BuiltInBundle { get; } = RulesBundle.Parse(BuiltInBytes());

    /// <summary>Check a downloaded bundle and, if it passes, save it and start using it.</summary>
    public RulesAcceptResult TryAccept(byte[] bundle, byte[] signature)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(signature);
        if (keys.Count == 0)
        {
            return RulesAcceptResult.NoTrustedKey;
        }

        if (bundle.Length > RulesBundle.MaxBytes)
        {
            return RulesAcceptResult.TooLarge;
        }

        // Verify first: the JSON parser never sees unsigned bytes.
        if (!RulesSignature.Verify(bundle, signature, keys))
        {
            return RulesAcceptResult.BadSignature;
        }

        RulesBundle parsed;
        try
        {
            parsed = RulesBundle.Parse(bundle);
        }
        catch (RulesFormatException)
        {
            return RulesAcceptResult.BadFormat;
        }

        if (parsed.Version <= Math.Max(Current.Version, lastAccepted))
        {
            return RulesAcceptResult.NotNewer;
        }

        try
        {
            Directory.CreateDirectory(folder);
            CommitGeneration(parsed.Version, signature, bundle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RulesAcceptResult.WriteFailed;
        }

        lastAccepted = parsed.Version;
        Current = parsed;

        // The second floor, after the commit: if this write is cut short, rules.bin already holds the new floor.
        try
        {
            FaultAt?.Invoke("committed");
            WriteAtomically(VersionFile, System.Text.Encoding.ASCII.GetBytes(parsed.Version.ToString(CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Committed: the generation is saved and in use.
        }

        return RulesAcceptResult.Accepted;
    }

    /// <summary>Writes the whole generation to a temporary file, flushes it to disk, then moves it over the old one in one step.</summary>
    private void CommitGeneration(long version, byte[] signature, byte[] bundle)
    {
        var target = Path.Combine(folder, GenerationFile);
        var temp = Path.Combine(folder, $"{GenerationFile}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Span<byte> number = stackalloc byte[8];
                file.Write(Magic);
                BinaryPrimitives.WriteInt64LittleEndian(number, version);
                file.Write(number);
                foreach (var part in new[] { signature, bundle })
                {
                    BinaryPrimitives.WriteInt32LittleEndian(number, part.Length);
                    file.Write(number[..4]);
                    file.Write(part);
                }

                file.Flush(flushToDisk: true);
            }

            FaultAt?.Invoke("written");
            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>A saved generation: its version (as saved next to it), signature and bundle; null when the file is damaged.</summary>
    private static (long Version, byte[] Signature, byte[] Bundle)? ReadGeneration(byte[] data)
    {
        var span = data.AsSpan();
        if (span.Length < Magic.Length + 8 + 4 || !span.StartsWith(Magic))
        {
            return null;
        }

        span = span[Magic.Length..];
        var version = BinaryPrimitives.ReadInt64LittleEndian(span);
        span = span[8..];
        var parts = new byte[2][];
        for (var i = 0; i < 2; i++)
        {
            if (span.Length < 4)
            {
                return null;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(span);
            span = span[4..];
            if (length < 0 || length > span.Length)
            {
                return null;
            }

            parts[i] = span[..length].ToArray();
            span = span[length..];
        }

        return span.IsEmpty ? (version, parts[0], parts[1]) : null;
    }

    public void Dispose()
    {
        foreach (var key in keys)
        {
            key.Dispose();
        }

        keys.Clear();
    }

    /// <summary>
    /// A saved bundle is checked again on every start, exactly like a download. The saved generation is read
    /// first; an older build's pair (rules.json and its signature) only if there is no usable generation.
    /// </summary>
    private void LoadSaved()
    {
        if (keys.Count == 0)
        {
            return;
        }

        // The older build's pair only while no generation was ever saved: a damaged rules.bin falls back to the
        // built-in rules, never to an older pair left beside it.
        var saved = File.Exists(Path.Combine(folder, GenerationFile)) ? LoadGeneration() : LoadLegacyPair();

        // No older than the last one accepted: a validly signed but older file dropped into the folder must not
        // win where a download of it would have been refused.
        if (saved is not null && saved.Version > BuiltIn.Version && saved.Version >= lastAccepted)
        {
            Current = saved;
        }
    }

    private RulesBundle? LoadGeneration()
    {
        try
        {
            var path = Path.Combine(folder, GenerationFile);
            if (!File.Exists(path) || new FileInfo(path).Length > RulesBundle.MaxBytes + 1024)
            {
                return null;
            }

            if (ReadGeneration(File.ReadAllBytes(path)) is not { } generation
                || generation.Bundle.Length > RulesBundle.MaxBytes
                || !RulesSignature.Verify(generation.Bundle, generation.Signature, keys))
            {
                return null;
            }

            var bundle = RulesBundle.Parse(generation.Bundle);

            // The floor saved with it must be the signed version inside it; anything else is a damaged file.
            if (bundle.Version != generation.Version)
            {
                return null;
            }

            lastAccepted = Math.Max(lastAccepted, bundle.Version);
            return bundle;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RulesFormatException)
        {
            return null;
        }
    }

    private RulesBundle? LoadLegacyPair()
    {
        try
        {
            var bundlePath = Path.Combine(folder, LegacyBundleFile);
            var sigPath = Path.Combine(folder, LegacySignatureFile);
            if (!File.Exists(bundlePath) || !File.Exists(sigPath) || new FileInfo(bundlePath).Length > RulesBundle.MaxBytes)
            {
                return null;
            }

            var bundle = File.ReadAllBytes(bundlePath);
            var signature = File.ReadAllBytes(sigPath);
            return RulesSignature.Verify(bundle, signature, keys) ? RulesBundle.Parse(bundle) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RulesFormatException)
        {
            return null;
        }
    }

    /// <summary>A temporary file left by a save cut short was never committed: it is ignored and removed.</summary>
    private void RemoveUnfinishedWrites()
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (var temp in Directory.EnumerateFiles(folder, "*.tmp"))
            {
                TryDelete(temp);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private long ReadAcceptedVersion()
    {
        try
        {
            var path = Path.Combine(folder, VersionFile);
            return File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private void WriteAtomically(string name, byte[] content)
    {
        var target = Path.Combine(folder, name);
        var temp = target + ".tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, target, overwrite: true);
    }
}

/// <summary>Public keys pinned in this build for downloaded rules bundles.</summary>
public static class RulesKeys
{
    /// <summary>
    /// SubjectPublicKeyInfo (DER, base64) of the current key and, during a rotation, the next one.
    /// Current: generated by the maintainer 2026-12-02; its private key is the OMNISHELF_RULES_KEY secret.
    /// </summary>
    private static readonly string[] PinnedBase64 =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE6shdaQFbFT2NlTfec1fDeSkNVgd6wgJ/se8VtVZ0WQFxCamLhHfuE01Lcx6Ygh1Xo1byq8BJ707Ms26Z/FAOaA==",
    ];

    public static IReadOnlyList<byte[]> Pinned { get; } = [.. PinnedBase64.Select(Convert.FromBase64String)];
}
