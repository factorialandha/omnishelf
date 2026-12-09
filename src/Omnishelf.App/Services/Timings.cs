using System.Diagnostics;
using System.Globalization;

namespace Omnishelf.App.Services;

/// <summary>
/// How fast Omnishelf really is on this PC: cold start to library on screen, and each full rescan, one line
/// each in %LOCALAPPDATA%\Omnishelf\timings.txt (the last <see cref="MaxLines"/> are kept). Only a name, the
/// time in ms and a game count: no paths, titles or launchers. Local only; nothing reads it but people.
/// </summary>
public static class Timings
{
    public const int MaxLines = 200;

    public static string File { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf", "timings.txt");

    private static readonly Lock Gate = new();

    /// <summary>Time since the process started (the runtime's own start included), or null if Windows won't say.</summary>
    public static TimeSpan? SinceProcessStart()
    {
        try
        {
            using var me = Process.GetCurrentProcess();
            return DateTime.Now - me.StartTime;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Appends "time name ms games" and keeps the file short. Never throws: timing must not break the app.</summary>
    public static void Record(string name, TimeSpan elapsed, int games)
    {
        var line = string.Create(CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow:yyyy-MM-ddTHH:mm:ssZ} {name} {elapsed.TotalMilliseconds:0} ms {games} games");
        Trace.WriteLine(line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                var lines = System.IO.File.Exists(File) ? System.IO.File.ReadLines(File).TakeLast(MaxLines - 1).ToList() : [];
                lines.Add(line);
                System.IO.File.WriteAllLines(File, lines);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Read-only or busy: the trace line is enough.
            }
        }
    }
}
