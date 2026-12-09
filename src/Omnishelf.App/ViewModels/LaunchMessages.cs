using System.ComponentModel;
using System.Runtime.InteropServices;
using Omnishelf.Core.Launch;

using Omnishelf.App.Resources;

namespace Omnishelf.App.ViewModels;

/// <summary>Plain-language launch errors that name the launcher involved, never raw exception text.</summary>
internal static class LaunchMessages
{
    private const int FileNotFound = 2;
    private const int PathNotFound = 3;
    private const int AccessDenied = 5;
    private const int ElevationRequired = 740;
    private const int Cancelled = 1223;

    public static bool IsLaunchFailure(Exception ex) =>
        ex is InvalidOperationException or Win32Exception or COMException or TimeoutException;

    public static string Blocked(GameTileViewModel tile, LaunchVerdict verdict) =>
        Strings.Format(Strings.OmnishelfStoppedThisLaunchBecauseItDidnt, verdict.Reason);

    public static string ForLaunch(GameTileViewModel tile, LaunchPlan plan, Exception ex)
    {
        var target = plan is LaunchPlan.GameExe ? Strings.TheGamesFile : tile.SourceName;
        return ex switch
        {
            Win32Exception { NativeErrorCode: FileNotFound or PathNotFound } =>
                Strings.Format(Strings.XCouldNotBeFoundItMay, target),
            Win32Exception { NativeErrorCode: ElevationRequired } when tile.IsManual =>
                Strings.Format(Strings.XAsksForAdministratorRightsWhichOmnishelf, tile.Title),
            Win32Exception { NativeErrorCode: ElevationRequired } =>
                Strings.Format(Strings.XAsksForAdministratorRightsStartIt, tile.Title, tile.SourceName),
            Win32Exception { NativeErrorCode: Cancelled } => Strings.Format(Strings.StartingXWasCancelled, tile.Title),
            Win32Exception { NativeErrorCode: AccessDenied } => Strings.Format(Strings.WindowsDidntAllowOmnishelfToStartX, tile.Title),
            COMException => Strings.Format(Strings.WindowsCouldntStartXTryOpeningIt, tile.Title),
            TimeoutException => Strings.Format(Strings.XTookTooLongToOpenCheck, tile.SourceName),
            _ => Strings.Format(Strings.XCouldntStartX, tile.SourceName, tile.Title),
        };
    }

    public static string ForLauncher(GameTileViewModel tile, Exception ex) => ex switch
    {
        Win32Exception { NativeErrorCode: FileNotFound or PathNotFound } =>
            Strings.Format(Strings.XCouldNotBeFoundShort, tile.SourceName),
        _ => Strings.Format(Strings.XCouldntBeOpened, tile.SourceName),
    };
}
