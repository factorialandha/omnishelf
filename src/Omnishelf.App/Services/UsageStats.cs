using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Omnishelf.App.Services;

/// <summary>
/// Opt-in anonymous usage stats (off by default). With the setting on, at most one
/// summary a week goes to the metadata proxy's /v1/stats: the app version, the Windows build, x64 or
/// Arm64, which launchers are installed with a rough game count for each, and which settings are on.
/// No ID of any kind, no titles, paths or names. The summary shown in Settings is the exact text sent
/// (indented, so it reads well there; under the proxy's 8 KB cap even with every failure and crash listed).
/// The proxy refuses any other shape (services/metadata-proxy/src/stats.ts).
/// </summary>
public static class UsageStats
{
    public static readonly TimeSpan Interval = TimeSpan.FromDays(7);

    /// <summary>The features the proxy accepts, in the order they're listed.</summary>
    public static readonly IReadOnlyList<string> Features = ["owned", "merge", "tv", "tray", "manual"];

    /// <summary>A count as a range, so a summary never carries an exact library size.</summary>
    public static string Bucket(int n) => n switch
    {
        <= 0 => "0",
        < 10 => "1-9",
        < 50 => "10-49",
        < 200 => "50-199",
        _ => "200+",
    };

    /// <summary>"10.0.22631" (major.minor.build only).</summary>
    public static string WindowsBuild(Version os) => $"{os.Major}.{os.Minor}.{os.Build:D5}";

    /// <summary>A crash: the exception's type and the Omnishelf method it came out of. Never its message.</summary>
    public sealed record Crash(string Type, string At, int Count);

    public const int MaxCount = 99;
    public const int MaxCrashes = 5;
    public const int MaxFailureKinds = 40;

    /// <summary>What a failure can be: where it happened, for which launcher, and how it failed.</summary>
    public static readonly IReadOnlyList<string> FailureKinds = ["scan:failed", "scan:timeout", "launch:error", "launch:blocked", "launch:notstarted", "install:error"];

    /// <summary>"scan:steam:timeout": the kind with the launcher in the middle.</summary>
    public static string FailureKey(string kind, string source)
    {
        var at = kind.IndexOf(':', StringComparison.Ordinal);
        return $"{kind[..at]}:{source}:{kind[(at + 1)..]}";
    }

    public static string Build(Version app, Version os, Architecture arch, IEnumerable<(string Source, int Installed)> launchers, IEnumerable<string> on)
        => Build(app, os, arch, launchers, on, new Dictionary<string, int>(), []);

    public static string Build(Version app, Version os, Architecture arch, IEnumerable<(string Source, int Installed)> launchers, IEnumerable<string> on,
        IReadOnlyDictionary<string, int> failures, IReadOnlyList<Crash> crashes)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("app", $"{app.Major}.{app.Minor}.{Math.Max(app.Build, 0)}");
            w.WriteString("os", WindowsBuild(os));
            w.WriteString("arch", arch == Architecture.Arm64 ? "arm64" : "x64");
            w.WriteStartObject("launchers");
            foreach (var (source, installed) in launchers.OrderBy(l => l.Source, StringComparer.Ordinal))
            {
                w.WriteString(source, Bucket(installed));
            }

            w.WriteEndObject();
            w.WriteStartArray("on");
            foreach (var f in Features.Where(on.Contains))
            {
                w.WriteStringValue(f);
            }

            w.WriteEndArray();

            w.WriteStartObject("failures");
            foreach (var (key, n) in failures.Where(f => f.Value > 0).OrderBy(f => f.Key, StringComparer.Ordinal).Take(MaxFailureKinds))
            {
                w.WriteNumber(key, Math.Min(n, MaxCount));
            }

            w.WriteEndObject();
            w.WriteStartArray("crashes");
            foreach (var c in crashes.OrderByDescending(c => c.Count).Take(MaxCrashes))
            {
                w.WriteStartObject();
                w.WriteString("type", c.Type);
                w.WriteString("at", c.At);
                w.WriteNumber("n", Math.Clamp(c.Count, 1, MaxCount));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // ---- Failure counts, kept in a setting between runs ------------------------------------------

    public static Dictionary<string, int> ParseFailures(string? saved)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var part in (saved ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && int.TryParse(part[(eq + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
                && IsFailureKey(part[..eq]) && result.Count < MaxFailureKinds)
            {
                result[part[..eq]] = Math.Min(n, MaxCount);
            }
        }

        return result;
    }

    public static string FormatFailures(IReadOnlyDictionary<string, int> failures) =>
        string.Join(';', failures.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value}"));

    public static bool IsFailureKey(string key)
    {
        var parts = key.Split(':');
        return parts.Length == 3 && FailureKinds.Contains($"{parts[0]}:{parts[2]}")
            && (parts[1] == "manual" || Omnishelf.Sources.AllSources.Create().Any(s => s.Id.Value == parts[1]));
    }

    // ---- Crashes, written to a small file as the app goes down ----------------------------------

    /// <summary>Set by the app while the setting is on; the crash handler writes nothing otherwise.</summary>
    private static volatile bool enabled;

    public static bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    private const int MaxCrashLines = 20;

    /// <summary>%LOCALAPPDATA%\Omnishelf\crashes.txt: one "type, tab, method" line per crash, nothing else.</summary>
    public static string CrashFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf", "crashes.txt");

    /// <summary>The exception's type and the innermost Omnishelf method on its stack, or "" when none.</summary>
    public static (string Type, string At) Describe(Exception ex)
    {
        var type = ex.GetType().FullName ?? "";
        var at = "";
        foreach (var frame in new System.Diagnostics.StackTrace(ex, false).GetFrames())
        {
            if (frame.GetMethod() is { DeclaringType: { } declaring } method && (declaring.FullName ?? "").StartsWith("Omnishelf.", StringComparison.Ordinal))
            {
                at = $"{CleanName(declaring.FullName!)}.{CleanName(method.Name)}";
                break;
            }
        }

        return (IsCodeName(type) ? type : "", IsCodeName(at) ? at : "");
    }

    /// <summary>"LibraryViewModel+&lt;ScanOnceAsync&gt;d__12" → "LibraryViewModel.ScanOnceAsync".</summary>
    private static string CleanName(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name.Replace('+', '.'), @"<([A-Za-z0-9_]+)>[A-Za-z0-9_]*", "$1");

    /// <summary>Only code names: letters, digits, '_', '.' and '`'. A message or path can never pass.</summary>
    public static bool IsCodeName(string s) => s.Length is > 0 and <= 160 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '`');

    public static void RecordCrash(string file, Exception ex) => RecordCrash(file, ex, Enabled);

    internal static void RecordCrash(string file, Exception ex, bool enabled)
    {
        if (!enabled)
        {
            return;
        }

        try
        {
            var (type, at) = Describe(ex);
            if (type.Length == 0)
            {
                return;
            }

            var lines = File.Exists(file) ? File.ReadLines(file).Take(MaxCrashLines).ToList() : [];
            if (lines.Count < MaxCrashLines)
            {
                File.AppendAllLines(file, [$"{type}\t{at}"]);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Going down anyway; a crash that can't be noted is simply not counted.
        }
    }

    public static IReadOnlyList<Crash> ReadCrashes(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 16 * 1024)
            {
                return [];
            }

            return [.. File.ReadLines(file).Take(MaxCrashLines)
                .Select(l => l.Split('\t'))
                .Where(p => p.Length == 2 && IsCodeName(p[0]) && (p[1].Length == 0 || IsCodeName(p[1])))
                .GroupBy(p => (p[0], p[1]))
                .Select(g => new Crash(g.Key.Item1, g.Key.Item2, g.Count()))
                .OrderByDescending(c => c.Count)
                .Take(MaxCrashes)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool Due(DateTimeOffset? lastSent, DateTimeOffset now) => lastSent is not { } last || now - last >= Interval || last > now;

    /// <summary>Sends one summary; true when the proxy took it. Never throws for a network problem.</summary>
    public static async Task<bool> SendAsync(HttpClient http, Uri proxy, string summary, CancellationToken cancel)
    {
        try
        {
            using var content = new StringContent(summary, Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await http.PostAsync(new Uri(proxy, "v1/stats"), content, cancel).ConfigureAwait(false);
            return response.StatusCode == System.Net.HttpStatusCode.NoContent;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
