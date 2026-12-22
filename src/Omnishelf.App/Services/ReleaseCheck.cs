using Omnishelf.Rules;
using Velopack;

namespace Omnishelf.App.Services;

/// <summary>
/// Checks a downloaded update against its signed release manifest (<see cref="ReleaseManifest"/>): the signature
/// against the keys this build pins, then every field against the update chosen and the package on disk. Runs on the
/// final full package, the one Velopack rebuilt from deltas included. The answer is the package's SHA-256 when it may
/// be installed (kept, so the bytes handed over at exit can be checked again), or null when it must be refused.
/// </summary>
internal sealed class ReleaseCheck(IReadOnlyList<byte[]> pinnedKeys, bool requireManifest, Func<Uri, int, CancellationToken, Task<byte[]?>> fetch)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>This build's keys and rule, reading manifests from the public repository's releases.</summary>
    public static ReleaseCheck Default { get; } = new(ReleaseKeys.Pinned, ReleaseKeys.RequireManifest, FetchAsync);

    public async Task<string?> CheckAsync(VelopackAsset target, string channel, bool beta, string package, CancellationToken ct)
    {
        if (!File.Exists(package))
        {
            return null;
        }

        var actual = ReleaseManifest.HashOf(package);
        if (pinnedKeys.Count == 0)
        {
            // No key in this build: nothing can be checked, so a build that requires manifests refuses everything.
            return requireManifest ? null : actual;
        }

        var version = target.Version.ToString();
        var asset = ReleaseManifest.AssetName(target.PackageId, version, channel);
        var release = new Uri($"{Omnishelf.Core.PublicRepo.Url}/releases/download/v{version}{(beta ? "-beta" : "")}/");
        var json = await fetch(new Uri(release, asset), ReleaseManifest.MaxBytes, ct).ConfigureAwait(false);
        var signature = await fetch(new Uri(release, asset + ".sig"), Rules.RulesSignature.SignatureLength, ct).ConfigureAwait(false);
        if (json is null || signature is null)
        {
            // A release from before manifests: accepted only until this build requires them.
            return requireManifest ? null : actual;
        }

        var keys = new List<System.Security.Cryptography.ECDsa>();
        try
        {
            keys.AddRange(pinnedKeys.Select(k => RulesSignature.ImportPinnedKey(k)));
            if (!ReleaseManifest.Verify(json, signature, keys))
            {
                return null;
            }
        }
        finally
        {
            keys.ForEach(k => k.Dispose());
        }

        ReleaseManifest manifest;
        try
        {
            manifest = ReleaseManifest.Parse(json);
        }
        catch (RulesFormatException)
        {
            return null;
        }

        var matches = manifest.PackageId == target.PackageId
            && manifest.Version == version
            && manifest.Channel == channel
            && manifest.Architecture == ReleaseManifest.ArchitectureOf(channel)
            && manifest.FileName == target.FileName
            && manifest.FileName == Path.GetFileName(package)
            && manifest.Size == new FileInfo(package).Length
            && manifest.Sha256 == actual;
        return matches ? actual : null;
    }

    /// <summary>A release file, read up to <paramref name="max"/> bytes plus one (so anything bigger fails the check); null when the release has no such file.</summary>
    private static async Task<byte[]?> FetchAsync(Uri url, int max, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[max + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await body.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        return buffer[..total];
    }
}
