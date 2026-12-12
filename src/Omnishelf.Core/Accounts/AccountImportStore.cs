using System.Globalization;
using System.Text.Json;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Launch;
using Omnishelf.Core.Sources;

namespace Omnishelf.Core.Accounts;

/// <summary>
/// Saves each store's last import as <c>&lt;folder&gt;\&lt;source&gt;.json</c>: the game list only (see
/// <see cref="AccountImport"/>). Read back strictly (size cap, ID shapes, cleaned titles), since the file
/// sits in the user's profile where other programs can write. Not part of the settings export or the
/// library backup. <see cref="Forget"/> deletes the file.
/// </summary>
public sealed class AccountImportStore(string folder)
{
    /// <summary>Largest import file read back.</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false };

    public string Folder { get; } = folder;

    public string PathFor(SourceId source) => System.IO.Path.Combine(Folder, source.Value + ".json");

    public void Save(AccountImport import)
    {
        ArgumentNullException.ThrowIfNull(import);
        Directory.CreateDirectory(Folder);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("format", 1);
            w.WriteString("source", import.Source.Value);
            w.WriteString("importedAt", import.ImportedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
            w.WriteStartArray("games");
            foreach (var g in import.Games)
            {
                w.WriteStartObject();
                w.WriteString("id", g.ExternalId);
                w.WriteString("title", g.Title);
                if (g.PlaytimeMinutes is { } minutes)
                {
                    w.WriteNumber("minutes", minutes);
                }

                if (g.LastPlayed is { } last)
                {
                    w.WriteString("lastPlayed", last.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                }

                if (AccountGameExtras.Clean(g.Extra) is { } extra)
                {
                    w.WriteStartObject("extra");
                    foreach (var (key, value) in extra)
                    {
                        w.WriteString(key, value);
                    }

                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("onPc");
            foreach (var id in import.KnownAtImport)
            {
                w.WriteStringValue(id);
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        // Write then replace, so a crash never leaves half a file.
        var path = PathFor(import.Source);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, buffer.ToArray());
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>The saved import, or null when there is none or the file is not valid.</summary>
    public AccountImport? Load(SourceId source)
    {
        var path = PathFor(source);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > MaxFileBytes)
            {
                return null;
            }

            return Parse(source, File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Deletes the saved import for <paramref name="source"/>, if any.</summary>
    public void Forget(SourceId source)
    {
        File.Delete(PathFor(source));
        File.Delete(PathFor(source) + ".tmp");
    }

    internal static AccountImport Parse(SourceId source, byte[] utf8)
    {
        using var doc = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = 4 });
        var root = doc.RootElement;
        if (root.GetProperty("format").GetInt32() != 1 || root.GetProperty("source").GetString() != source.Value)
        {
            throw new InvalidDataException("Not an import for this source.");
        }

        var importedAt = DateTimeOffset.Parse(root.GetProperty("importedAt").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var games = new List<AccountGame>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in root.GetProperty("games").EnumerateArray())
        {
            var id = e.GetProperty("id").GetString();
            var title = TitleSanitizer.Clean(e.GetProperty("title").GetString());
            if (id is null || title is null || !IdPatterns.IsValid(source, id) || !seen.Add(id))
            {
                continue;
            }

            int? minutes = e.TryGetProperty("minutes", out var m) && m.TryGetInt32(out var mv) && mv >= 0 ? mv : null;
            DateTimeOffset? last = e.TryGetProperty("lastPlayed", out var l) && l.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(l.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var lv) ? lv : null;
            Dictionary<string, string>? extra = null;
            if (e.TryGetProperty("extra", out var x) && x.ValueKind == JsonValueKind.Object)
            {
                extra = [];
                foreach (var p in x.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String && extra.Count < AccountGameExtras.Allowed.Count)
                    {
                        extra[p.Name] = p.Value.GetString()!;
                    }
                }
            }

            games.Add(new AccountGame(id, title, minutes, last, AccountGameExtras.Clean(extra)));
            if (games.Count > AccountImport.MaxGames)
            {
                throw new InvalidDataException("Too many games.");
            }
        }

        // Optional (older files lack it): the PC's own games the account didn't list when the import ran.
        var onPc = new List<string>();
        if (root.TryGetProperty("onPc", out var pc))
        {
            foreach (var e in pc.EnumerateArray())
            {
                if (e.GetString() is { } id && IdPatterns.IsValid(source, id))
                {
                    onPc.Add(id);
                }

                if (onPc.Count > AccountImport.MaxGames)
                {
                    throw new InvalidDataException("Too many games.");
                }
            }
        }

        return new AccountImport(source, importedAt, games, onPc);
    }
}
