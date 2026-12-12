using System.Globalization;
using System.Reflection;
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
/// Files: <c>rules.json</c>, <c>rules.json.sig</c> and <c>accepted-version</c> in the given folder.
/// </summary>
public sealed class RulesStore : IDisposable
{
    private const string BundleFile = "rules.json";
    private const string SignatureFile = "rules.json.sig";
    private const string VersionFile = "accepted-version";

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
        lastAccepted = ReadAcceptedVersion();
        LoadSaved();
    }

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

            // Bundle and signature first, the accepted version last: a write cut short leaves a pair that
            // doesn't verify (ignored at start) and the old version floor, never a downgrade.
            WriteAtomically(SignatureFile, signature);
            WriteAtomically(BundleFile, bundle);
            WriteAtomically(VersionFile, System.Text.Encoding.ASCII.GetBytes(parsed.Version.ToString(CultureInfo.InvariantCulture)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RulesAcceptResult.WriteFailed;
        }

        lastAccepted = parsed.Version;
        Current = parsed;
        return RulesAcceptResult.Accepted;
    }

    public void Dispose()
    {
        foreach (var key in keys)
        {
            key.Dispose();
        }

        keys.Clear();
    }

    /// <summary>A saved bundle is checked again on every start, exactly like a download.</summary>
    private void LoadSaved()
    {
        if (keys.Count == 0)
        {
            return;
        }

        try
        {
            var bundlePath = Path.Combine(folder, BundleFile);
            var sigPath = Path.Combine(folder, SignatureFile);
            if (!File.Exists(bundlePath) || !File.Exists(sigPath) || new FileInfo(bundlePath).Length > RulesBundle.MaxBytes)
            {
                return;
            }

            var bundle = File.ReadAllBytes(bundlePath);
            var signature = File.ReadAllBytes(sigPath);
            if (!RulesSignature.Verify(bundle, signature, keys))
            {
                return;
            }

            var saved = RulesBundle.Parse(bundle);
            // Also no older than the last one accepted: a validly signed but older file dropped into
            // the folder must not win where a download of it would have been refused.
            if (saved.Version > BuiltIn.Version && saved.Version >= lastAccepted)
            {
                Current = saved;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or RulesFormatException)
        {
            // Unreadable or damaged: keep the built-in bundle.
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
