using System.Text.Json;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;

namespace Omnishelf.Sources.Heroic;

/// <summary>
/// Heroic Games Launcher (Linux): the games it installed for Epic (through Legendary), GOG, Amazon (through
/// Nile) and the ones added to it by hand, from the installed-games files in its config folder (native or
/// Flatpak). Heroic starts each one with its own Wine or Proton setup, through its <c>heroic://</c> link.
/// Account files (Legendary's and Nile's user.json, GOG's auth.json) are on the deny list and never read.
/// The readers are written for this project from the files' JSON; no code from Heroic or its tools is used.
/// </summary>
public sealed class HeroicSource : SourceBase
{
    private const long MaxFile = 16 * 1024 * 1024;
    private const int MaxGames = 5000;

    /// <summary>Heroic's config folders under the home folder: the native app's, then the Flatpak's.</summary>
    internal static readonly string[] ConfigRoots =
    [
        ".config/heroic",
        ".var/app/com.heroicgameslauncher.hgl/config/heroic",
    ];

    public override SourceId Id => SourceId.Heroic;

    public override string DisplayName => "Heroic";

    public override ReadPolicy ReadPolicy { get; } = ReadPolicy.Create(
        files:
        [
            @"Z:\**\heroic\config.json",
            @"Z:\**\heroic\legendaryConfig\legendary\installed.json",
            @"Z:\**\heroic\gog_store\installed.json",
            @"Z:\**\heroic\gog_store\library.json",
            @"Z:\**\heroic\nile_config\nile\installed.json",
            @"Z:\**\heroic\store_cache\gog_library.json",
            @"Z:\**\heroic\store_cache\nile_library.json",
            @"Z:\**\heroic\sideload_apps\library.json",
        ],
        directories:
        [
            @"Z:\**\heroic",
        ]);

    public override SourceProbe Probe(IReadOnlyHost host)
    {
        if (WinPath.Canonicalize(host.GetKnownFolder(KnownFolder.UserProfile)) is not { } home || char.ToUpperInvariant(home[0]) != WinPath.LinuxDrive)
        {
            return SourceProbe.NotInstalled;
        }

        foreach (var relative in ConfigRoots)
        {
            if (WinPath.Canonicalize(WinPath.Combine(home, relative.Split('/'))) is { } root && host.DirectoryExists(root)
                && Files(root).Any(f => host.FileExists(f.Path)))
            {
                return new SourceProbe(true, root);
            }
        }

        return SourceProbe.NotInstalled;
    }

    private static IEnumerable<(string Runner, string Path)> Files(string root) =>
    [
        ("legendary", WinPath.Combine(root, "legendaryConfig", "legendary", "installed.json")),
        ("gog", WinPath.Combine(root, "gog_store", "installed.json")),
        ("nile", WinPath.Combine(root, "nile_config", "nile", "installed.json")),
        ("sideload", WinPath.Combine(root, "sideload_apps", "library.json")),
    ];

    protected override IEnumerable<DetectedGame> Detect(IReadOnlyHost host, SourceProbe probe, CancellationToken ct)
    {
        var root = probe.InstallRoot!;
        var games = new List<DetectedGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (runner, path) in Files(root))
        {
            ct.ThrowIfCancellationRequested();
            if (!host.FileExists(path))
            {
                continue;
            }

            var entries = TryRead(() => runner switch
            {
                "legendary" => ReadLegendary(host.ReadAllText(path, MaxFile)),
                "gog" => ReadGog(host.ReadAllText(path, MaxFile), Titles(host, root, "gog")),
                "nile" => ReadNile(host.ReadAllText(path, MaxFile), Titles(host, root, "nile")),
                _ => ReadSideload(host.ReadAllText(path, MaxFile)),
            });
            foreach (var game in entries ?? [])
            {
                if (games.Count < MaxGames && seen.Add(game.ExternalId))
                {
                    games.Add(game);
                }
            }
        }

        return games;
    }

    public override LaunchPlan PlanLaunch(DetectedGame game, SourceProbe probe) =>
        new LaunchPlan.Uri("heroic", LaunchPlanValidator.HeroicRest(game.ExternalId) ?? "");

    /// <summary>Titles by app name from Heroic's cached GOG or Amazon library, for installed entries that carry none.</summary>
    private static Dictionary<string, string> Titles(IReadOnlyHost host, string root, string runner)
    {
        var candidates = runner == "gog"
            ? new[] { WinPath.Combine(root, "store_cache", "gog_library.json"), WinPath.Combine(root, "gog_store", "library.json") }
            : [WinPath.Combine(root, "store_cache", "nile_library.json")];
        foreach (var file in candidates)
        {
            if (host.FileExists(file) && TryRead(() => ReadTitles(host.ReadAllText(file, MaxFile))) is { Count: > 0 } titles)
            {
                return titles;
            }
        }

        return new(StringComparer.Ordinal);
    }

    /// <summary>Legendary's installed.json: an object keyed by app name, each with title and install_path. DLC is skipped.</summary>
    internal static List<DetectedGame> ReadLegendary(string json)
    {
        using var doc = Parse(json);
        var games = new List<DetectedGame>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return games;
        }

        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            var e = entry.Value;
            if (e.ValueKind != JsonValueKind.Object || Bool(e, "is_dlc"))
            {
                continue;
            }

            Add(games, "legendary", Str(e, "app_name") ?? entry.Name, Str(e, "title"), Str(e, "install_path"));
        }

        return games;
    }

    /// <summary>Heroic's GOG installed.json: <c>{"installed": [{appName, install_path, is_dlc}]}</c>; titles come from the library cache.</summary>
    internal static List<DetectedGame> ReadGog(string json, IReadOnlyDictionary<string, string> titles)
    {
        using var doc = Parse(json);
        var games = new List<DetectedGame>();
        var list = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("installed", out var i) ? i : doc.RootElement;
        if (list.ValueKind != JsonValueKind.Array)
        {
            return games;
        }

        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || Bool(e, "is_dlc") || Str(e, "appName") is not { } id)
            {
                continue;
            }

            Add(games, "gog", id, titles.GetValueOrDefault(id) ?? Str(e, "title"), Str(e, "install_path"));
        }

        return games;
    }

    /// <summary>Nile's installed.json: an array of <c>{id, path}</c>; titles come from Heroic's Amazon library cache.</summary>
    internal static List<DetectedGame> ReadNile(string json, IReadOnlyDictionary<string, string> titles)
    {
        using var doc = Parse(json);
        var games = new List<DetectedGame>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return games;
        }

        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.Object && Str(e, "id") is { } id)
            {
                Add(games, "nile", id, titles.GetValueOrDefault(id), Str(e, "path"));
            }
        }

        return games;
    }

    /// <summary>Games added to Heroic by hand: <c>{"games": [{app_name, title, is_installed, folder_name}]}</c>.</summary>
    internal static List<DetectedGame> ReadSideload(string json)
    {
        using var doc = Parse(json);
        var games = new List<DetectedGame>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("games", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return games;
        }

        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || (e.TryGetProperty("is_installed", out var inst) && inst.ValueKind == JsonValueKind.False))
            {
                continue;
            }

            if (Str(e, "app_name") is { } id)
            {
                Add(games, "sideload", id, Str(e, "title"), Str(e, "folder_name"));
            }
        }

        return games;
    }

    /// <summary>App name to title from a library cache: any array of objects with app_name and title, at the top or under one key.</summary>
    internal static Dictionary<string, string> ReadTitles(string json)
    {
        using var doc = Parse(json);
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        var arrays = new List<JsonElement>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            arrays.Add(doc.RootElement);
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            arrays.AddRange(doc.RootElement.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Array));
        }

        foreach (var e in arrays.SelectMany(a => a.EnumerateArray()))
        {
            if (e.ValueKind == JsonValueKind.Object && Str(e, "app_name") is { } id && TitleSanitizer.Clean(Str(e, "title")) is { } title && titles.Count < 50_000)
            {
                titles.TryAdd(id, title);
            }
        }

        return titles;
    }

    private static void Add(List<DetectedGame> games, string runner, string? appName, string? title, string? installPath)
    {
        var id = $"{runner}.{appName}";
        if (appName is null || !IdPatterns.IsValid(SourceId.Heroic, id))
        {
            return;
        }

        // Heroic writes Linux paths; they're kept in Z:\ form like every path on Linux.
        var install = installPath is ['/', ..] ? WinPath.FromPosix(installPath) : null;
        var name = TitleSanitizer.Clean(title) ?? (install is null ? null : TitleSanitizer.Clean(WinPath.GetFileName(install)));
        if (name is null)
        {
            return;
        }

        var extra = new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = runner };
        games.Add(new DetectedGame(SourceId.Heroic, id, name, install, extra));
    }

    private static JsonDocument Parse(string json)
    {
        try
        {
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = FormatLimits.MaxDepth, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new Omnishelf.Formats.FormatException("Heroic file is not valid JSON: " + ex.GetType().Name);
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
