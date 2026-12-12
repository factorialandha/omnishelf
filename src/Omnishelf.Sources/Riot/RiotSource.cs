using System.Text.Json;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Sources.Riot;

/// <summary>
/// Riot Client: each installed game has <c>C:\ProgramData\Riot Games\Metadata\&lt;product&gt;.&lt;patchline&gt;\&lt;product&gt;.&lt;patchline&gt;.product_settings.yaml</c>
/// with <c>product_install_full_path</c>, and <c>C:\ProgramData\Riot Games\RiotClientInstalls.json</c> names the
/// client (<c>rc_default</c>). Games start through <c>RiotClientServices.exe --launch-product=&lt;product&gt;
/// --launch-patchline=&lt;patchline&gt;</c>, never from their own exe (Vanguard and the client's sign-in need it).
/// Only those two kinds of file are read; the client's other data stays denied. Written from public
/// descriptions of these files; no code copied.
/// </summary>
public sealed class RiotSource : SourceBase
{
    private const int MaxProducts = 200;

    /// <summary>Display names for the product IDs Riot uses in folder names. Unknown products fall back to the install folder's name.</summary>
    public static readonly IReadOnlyDictionary<string, string> Titles = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["league_of_legends"] = "League of Legends",
        ["valorant"] = "VALORANT",
        ["bacon"] = "Legends of Runeterra",
        ["lion"] = "2XKO",
    };

    public override SourceId Id => SourceId.Riot;

    public override string DisplayName => "Riot Games";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"*:\ProgramData\Riot Games\RiotClientInstalls.json",
            @"*:\ProgramData\Riot Games\Metadata\*\*.product_settings.yaml",
            @"**\RiotClientServices.exe",
        ],
        directories:
        [
            @"*:\ProgramData\Riot Games\Metadata",
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        if (Root(host) is not { } root)
        {
            return SourceProbe.NotInstalled;
        }

        var installs = WinPath.Combine(root, "RiotClientInstalls.json");
        var client = host.FileExists(installs) ? TryRead(() => ClientPath(host.ReadAllText(installs, SmallFile))) : null;
        var exe = client is not null && string.Equals(WinPath.GetFileName(client), "RiotClientServices.exe", StringComparison.OrdinalIgnoreCase)
            ? FileIfExists(host, client)
            : null;
        var hasMetadata = host.DirectoryExists(WinPath.Combine(root, "Metadata"));
        return exe is not null || hasMetadata ? new SourceProbe(true, exe is null ? null : WinPath.GetDirectoryName(exe), exe) : SourceProbe.NotInstalled;
    }

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        if (Root(host) is not { } root)
        {
            yield break;
        }

        var metadata = WinPath.Combine(root, "Metadata");
        if (!host.DirectoryExists(metadata))
        {
            yield break;
        }

        foreach (var folder in host.ListDirectories(metadata).Take(MaxProducts))
        {
            ct.ThrowIfCancellationRequested();
            var id = WinPath.GetFileName(folder);
            if (!IdPatterns.IsValid(Id, id) || id.StartsWith("riot_client.", StringComparison.Ordinal))
            {
                continue;
            }

            var settings = WinPath.Combine(folder, id + ".product_settings.yaml");
            if (!host.FileExists(settings))
            {
                continue;
            }

            var install = TryRead(() => InstallPath(host.ReadAllText(settings, SmallFile)));
            if (install is null)
            {
                continue;
            }

            var product = id[..id.IndexOf('.', StringComparison.Ordinal)];
            yield return new DetectedGame(Id, id, Titles.GetValueOrDefault(product) ?? WinPath.GetFileName(install), install);
        }
    }

    /// <summary>
    /// <c>product_install_full_path</c> from a product_settings.yaml: one top-level <c>key: "value"</c> line
    /// (quoted or plain). Only that key is read; the rest of the file is ignored.
    /// </summary>
    public static string? InstallPath(string yaml)
    {
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            const string key = "product_install_full_path:";
            if (!line.StartsWith(key, StringComparison.Ordinal))
            {
                continue;
            }

            var value = line[key.Length..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
            {
                value = value[1..^1];
            }

            return value.Any(char.IsControl) ? null : WinPath.Canonicalize(value.Replace('/', '\\'));
        }

        return null;
    }

    /// <summary>The Riot Client from RiotClientInstalls.json: <c>rc_default</c>, else <c>rc_live</c>.</summary>
    public static string? ClientPath(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "rc_default", "rc_live" })
            {
                if (doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 and <= 400 } path)
                {
                    return WinPath.Canonicalize(path.Replace('/', '\\'));
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.LauncherExe(probe.LauncherExe ?? "", LaunchPlanValidator.RiotArgs(game) ?? []);

    public override IReadOnlyList<WatchTarget> WatchTargets(SourceProbe probe) => [];

    private static string? Root(IReadOnlyHost host) =>
        WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.ProgramData)) is { } pd ? WinPath.Combine(pd, "Riot Games") : null;
}
