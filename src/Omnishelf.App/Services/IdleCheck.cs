using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;

namespace Omnishelf.App.Services;

/// <summary>
/// CI's idle check (<c>Omnishelf.exe --idle-check result.txt</c>): start as usual with the window open, let the
/// first scan settle, then measure memory and CPU over a quiet stretch, write them and exit. Nothing goes
/// online in this mode (no covers, no update check), and the file holds only the numbers.
/// </summary>
internal static class IdleCheck
{
    /// <summary>The flag; the file name follows it.</summary>
    public const string Flag = "--idle-check";

    /// <summary>The 1.0 targets: under 150 MB in memory and under 1% of the CPU while idle.</summary>
    public const long MaxWorkingSetBytes = 150L * 1024 * 1024;

    public const double MaxCpuPercent = 1.0;

    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    /// <summary>The file to write, when started with the flag; null otherwise.</summary>
    internal static string? File { get; set; }

    /// <summary>One measurement: CPU used over the window, as a share of all cores, and memory at its end.</summary>
    internal readonly record struct Result(double CpuPercent, long WorkingSetBytes, long PrivateBytes)
    {
        public bool Passes => CpuPercent < MaxCpuPercent && WorkingSetBytes < MaxWorkingSetBytes;

        /// <summary>key=value lines, invariant culture, so CI can read them without a JSON parser.</summary>
        public string Text => string.Create(
            CultureInfo.InvariantCulture,
            $"cpuPercent={CpuPercent:0.000}\nworkingSetMB={WorkingSetBytes / 1048576.0:0.0}\nprivateMB={PrivateBytes / 1048576.0:0.0}\npass={(Passes ? "true" : "false")}\n");
    }

    /// <summary>
    /// Idle-check mode, first launch only: its own data folder and a fixed library, and nothing goes online.
    /// No covers (which also stops the background Explore lookup and the weekly summary, both gated on
    /// covers), no rules check; App skips the update check.
    /// </summary>
    internal static void ConfigureOffline(string file)
    {
        File = file;
        // Its own data folder next to the result file, and a fixed made-up library instead of this machine's
        // launchers: the numbers are repeatable, and a person's real library is never opened.
        AppData.Root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)) ?? Path.GetTempPath(), "omnishelf-idle-data");
        ViewModels.LibraryViewModel.CreateHost = () => new IdleLibraryHost();
        ViewModels.LibraryViewModel.CoversOff = true;
        ViewModels.LibraryViewModel.CreateRulesFetcher = () => null;
    }

    /// <summary>CPU share from two CPU-time readings over a stretch of wall time, on this many cores.</summary>
    internal static double CpuPercent(TimeSpan cpuBefore, TimeSpan cpuAfter, TimeSpan wall, int cores) =>
        wall <= TimeSpan.Zero || cores <= 0 ? 0 : Math.Max(0, (cpuAfter - cpuBefore).TotalMilliseconds) / (wall.TotalMilliseconds * cores) * 100;

    /// <summary>
    /// Extra lines to tell where memory goes when the check fails: managed heap vs the rest, growth over the
    /// window, threads, handles, window size in pixels and how many games are listed. Numbers only.
    /// </summary>
    internal static string Details(Process p, long workingSetAtStart, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var gc = GC.GetGCMemoryInfo();
        var window = desktop.MainWindow;
        var scale = window?.RenderScaling ?? 1;
        var vm = window?.DataContext as ViewModels.LibraryViewModel;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"workingSetAtStartMB={workingSetAtStart / 1048576.0:0.0}\ngcHeapMB={gc.HeapSizeBytes / 1048576.0:0.0}\ngcCommittedMB={gc.TotalCommittedBytes / 1048576.0:0.0}\nthreads={p.Threads.Count}\nhandles={p.HandleCount}\nwindowPx={(window is null ? 0 : (int)(window.Bounds.Width * scale))}x{(window is null ? 0 : (int)(window.Bounds.Height * scale))}\ninstalledGames={vm?.LibraryCount ?? -1}\nnotInstalledGames={vm?.NotInstalledCount ?? -1}\nthreadPoolThreads={ThreadPool.ThreadCount}\nthreadStarts={ThreadStarts(p)}\n");
    }

    /// <summary>
    /// Which module each thread started in, most first (top 6), such as "coreclr.dll:4900,ntdll.dll:60":
    /// tells a runaway thread pool from a native library that keeps starting threads. Module file names only.
    /// </summary>
    internal static string ThreadStarts(Process p)
    {
        try
        {
            var modules = p.Modules.Cast<ProcessModule>()
                .Select(m => (Start: (ulong)m.BaseAddress, End: (ulong)m.BaseAddress + (ulong)m.ModuleMemorySize, Name: m.ModuleName))
                .ToList();
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcessThread t in p.Threads)
            {
                string name;
                try
                {
                    var at = (ulong)t.StartAddress;
                    name = modules.FirstOrDefault(m => at >= m.Start && at < m.End).Name ?? "unknown";
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    name = "unreadable";
                }

                counts[name] = counts.GetValueOrDefault(name) + 1;
            }

            return string.Join(",", counts.OrderByDescending(c => c.Value).Take(6).Select(c => string.Create(CultureInfo.InvariantCulture, $"{c.Key}:{c.Value}")));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return "unavailable";
        }
    }

    /// <summary>Waits <see cref="Settle"/>, measures for <see cref="Window"/>, writes the file and shuts down.</summary>
    public static void Start(string file, IClassicDesktopStyleApplicationLifetime desktop)
    {
        DispatcherTimer.RunOnce(
            () =>
            {
                using var me = Process.GetCurrentProcess();
                var cpu0 = me.TotalProcessorTime;
                var workingSetAtStart = me.WorkingSet64;
                var wall = Stopwatch.StartNew();
                DispatcherTimer.RunOnce(
                    () =>
                    {
                        using var p = Process.GetCurrentProcess();
                        var result = new Result(CpuPercent(cpu0, p.TotalProcessorTime, wall.Elapsed, Environment.ProcessorCount), p.WorkingSet64, p.PrivateMemorySize64);
                        try
                        {
                            System.IO.File.WriteAllText(file, result.Text + Details(p, workingSetAtStart, desktop));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                        {
                            Trace.TraceError($"Idle check couldn't write its result: {ex.GetType().Name}");
                        }

                        desktop.Shutdown(result.Passes ? 0 : 3);
                    },
                    Window);
            },
            Settle);
    }
}
