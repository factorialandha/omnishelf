using System.Text.Json;

namespace Omnishelf.Rules;

/// <summary>
/// Reads the update feeds vpk writes (releases.{channel}.json) and describes each full package in them as the
/// release manifest the release job signs: the channel from the feed's file name, size and SHA-256 from the file.
/// </summary>
public static class ReleaseFeeds
{
    /// <param name="version">When given, the version this run built: a package of any other version is an error, never signed.</param>
    public static IEnumerable<ReleaseManifest> FullPackages(string releasesDir, string? version = null)
    {
        foreach (var feed in Directory.GetFiles(releasesDir, "releases.*.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(feed);
            var channel = name["releases.".Length..^".json".Length];
            var architecture = ReleaseManifest.ArchitectureOf(channel)
                ?? throw new RulesFormatException($"Unexpected update channel {channel}.");
            using var doc = JsonDocument.Parse(File.ReadAllBytes(feed));
            var found = 0;
            foreach (var asset in doc.RootElement.GetProperty("Assets").EnumerateArray())
            {
                var type = asset.GetProperty("Type");
                var full = type.ValueKind == JsonValueKind.String ? type.GetString() == "Full" : type.GetInt32() == 1;
                if (!full)
                {
                    continue;
                }

                var fileName = asset.GetProperty("FileName").GetString() ?? throw new RulesFormatException("Feed asset without a file name.");
                var path = Path.Combine(releasesDir, Path.GetFileName(fileName));
                if (Path.GetFileName(fileName) != fileName || !File.Exists(path))
                {
                    // Feeds list earlier releases too; only packages built in this run are here to sign.
                    continue;
                }

                var assetVersion = asset.GetProperty("Version").GetString() ?? "";
                if (version is not null && assetVersion != version)
                {
                    throw new RulesFormatException($"{fileName} is version {assetVersion}, not this run's {version}.");
                }

                found++;
                yield return new ReleaseManifest(
                    asset.GetProperty("PackageId").GetString() ?? "",
                    assetVersion,
                    channel, architecture, fileName, new FileInfo(path).Length, ReleaseManifest.HashOf(path));
            }

            if (found == 0)
            {
                throw new RulesFormatException($"No full package of this build in {name}.");
            }
        }
    }
}
