using System.Text;
using System.Text.Json;
using Omnishelf.App.ViewModels;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;
using Omnishelf.Library;
using Omnishelf.Sources;

namespace Omnishelf.App.Services;

/// <summary>What a settings file holds. A null setting was missing or not valid, and is left as it is.</summary>
public sealed record SettingsBackupData(
    bool? ShowOwnedGames,
    bool? MergeDuplicates,
    bool? TvModePreview,
    LibrarySort? Sort,
    IReadOnlyList<string>? DisabledSources,
    IReadOnlyList<GameChoice> Games,
    int Skipped);

/// <summary>
/// Settings export and import, as a small JSON file the user can move to another PC. It holds the
/// settings, and each game's favourite, hidden and own-title choices; never playtime, images, paths or
/// added games, so importing a file can't add anything that runs. Every value is checked on the way in:
/// unknown keys are ignored, and a game whose launcher or ID doesn't look right is skipped.
/// </summary>
public static class SettingsBackup
{
    public const string Format = "omnishelf-settings";

    public const int Version = 1;

    /// <summary>Far above any real library; a bigger file is refused unread.</summary>
    public const long MaxBytes = 2 * 1024 * 1024;

    public const int MaxGames = 20_000;

    public static string Write(bool showOwnedGames, bool mergeDuplicates, bool tvModePreview, LibrarySort sort,
        IReadOnlyList<string> disabledSources, IReadOnlyDictionary<GameKey, GameStats> stats)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("format", Format);
            w.WriteNumber("version", Version);
            w.WriteStartObject("settings");
            w.WriteBoolean("showOwnedGames", showOwnedGames);
            w.WriteBoolean("mergeDuplicates", mergeDuplicates);
            w.WriteBoolean("tvModePreview", tvModePreview);
            w.WriteString("sort", sort.ToString());
            w.WriteStartArray("disabledSources");
            foreach (var id in disabledSources)
            {
                w.WriteStringValue(id);
            }

            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteStartArray("games");
            foreach (var (key, s) in stats.OrderBy(p => p.Key.Source.Value, StringComparer.Ordinal).ThenBy(p => p.Key.ExternalId, StringComparer.Ordinal))
            {
                if (!s.Favourite && !s.Hidden && s.CustomTitle is null)
                {
                    continue;
                }

                w.WriteStartObject();
                w.WriteString("source", key.Source.Value);
                w.WriteString("id", key.ExternalId);
                w.WriteBoolean("favourite", s.Favourite);
                w.WriteBoolean("hidden", s.Hidden);
                if (s.CustomTitle is { } title)
                {
                    w.WriteString("title", title);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Reads a settings file of at most <see cref="MaxBytes"/>; null when it isn't one.</summary>
    public static SettingsBackupData? Read(Stream file)
    {
        var bytes = new byte[MaxBytes + 1];
        var total = 0;
        int n;
        while (total < bytes.Length && (n = file.Read(bytes, total, bytes.Length - total)) > 0)
        {
            total += n;
        }

        return total > MaxBytes ? null : Parse(bytes.AsSpan(0, total).ToArray());
    }

    internal static SettingsBackupData? Parse(byte[] json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String || format.GetString() != Format
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var v) || v < 1 || v > Version)
            {
                return null;
            }

            bool? showOwned = null, merge = null, tv = null;
            LibrarySort? sort = null;
            List<string>? disabled = null;
            if (root.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
            {
                showOwned = Bool(settings, "showOwnedGames");
                merge = Bool(settings, "mergeDuplicates");
                tv = Bool(settings, "tvModePreview");
                if (settings.TryGetProperty("sort", out var s) && s.ValueKind == JsonValueKind.String)
                {
                    var name = s.GetString();
                    sort = Enum.GetValues<LibrarySort>().Where(x => x.ToString() == name).Cast<LibrarySort?>().FirstOrDefault();
                }

                if (settings.TryGetProperty("disabledSources", out var d) && d.ValueKind == JsonValueKind.Array)
                {
                    var known = AllSources.Create().Select(x => x.Id.Value).ToHashSet(StringComparer.Ordinal);
                    disabled = [.. d.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => e.GetString()!)
                        .Where(known.Contains)
                        .Distinct(StringComparer.Ordinal)];
                }
            }

            var games = new Dictionary<GameKey, GameChoice>();
            var skipped = 0;
            if (root.TryGetProperty("games", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in list.EnumerateArray())
                {
                    if (games.Count >= MaxGames || ReadGame(g) is not { } choice)
                    {
                        skipped++;
                        continue;
                    }

                    games[choice.Key] = choice;
                }
            }

            return new SettingsBackupData(showOwned, merge, tv, sort, disabled, [.. games.Values], skipped);
        }
    }

    private static GameChoice? ReadGame(JsonElement g)
    {
        if (g.ValueKind != JsonValueKind.Object
            || !g.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.String
            || !g.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var sourceId = new SourceId(source.GetString()!);
        var externalId = id.GetString()!;
        if (!IdPatterns.IsValid(sourceId, externalId))
        {
            return null;
        }

        string? title = null;
        if (g.TryGetProperty("title", out var t))
        {
            if (t.ValueKind != JsonValueKind.String || TitleSanitizer.Clean(t.GetString()) is not { } clean)
            {
                return null;
            }

            title = clean;
        }

        return new GameChoice(new GameKey(sourceId, externalId), Bool(g, "favourite") == true, Bool(g, "hidden") == true, title);
    }

    private static bool? Bool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null;
}
