using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Avalonia.Threading;

namespace Omnishelf.App.Tests;

/// <summary>
/// One long-lived thread that owns Avalonia's UI dispatcher for the whole test run. Dispatcher.UIThread
/// belongs to whichever thread first touches it, and many tests build view models that post to it from
/// xUnit's pool threads; the window test then failed with "a different thread owns it" depending on
/// test order. Creating the dispatcher here, when the test assembly loads, and running the window test
/// on this thread makes the owner the same every time.
/// </summary>
internal static class UiThread
{
    private static readonly BlockingCollection<Action> Work = [];

    private static readonly ManualResetEventSlim Ready = new();

#pragma warning disable CA2255 // A module initializer is the only hook that runs before every test.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Start()
    {
        // No waiting here: code in this assembly can't run on another thread until the module initializer
        // returns. The thread starts at once, long before xUnit has discovered the first test.
        var thread = new Thread(() =>
        {
            _ = Dispatcher.UIThread; // the dispatcher now belongs to this thread
            Ready.Set();
            foreach (var work in Work.GetConsumingEnumerable())
            {
                work();
            }
        })
        {
            IsBackground = true,
            Name = "Avalonia UI (tests)",
        };
        thread.Start();
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread and waits; its exception is rethrown here.</summary>
    public static void Run(Action action)
    {
        Ready.Wait();
        ExceptionDispatchInfo? failure = null;
        using var done = new ManualResetEventSlim();
        Work.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                done.Set();
            }
        });
        done.Wait();
        failure?.Throw();
    }
}
