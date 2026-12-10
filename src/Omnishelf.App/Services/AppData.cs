namespace Omnishelf.App.Services;

/// <summary>
/// The app's own data folder, %LOCALAPPDATA%\Omnishelf: library, settings, covers, logs. Every path the app
/// writes under is built from here. Only the idle check moves it (to a folder of its own), before anything
/// reads it, so a CI run never touches a person's real library.
/// </summary>
internal static class AppData
{
    /// <remarks>
    /// Set it before anything touches UsageStats, Timings, CustomCovers or DisplayRevertFile: their file
    /// paths are read from here once, when the type first loads.
    /// </remarks>
    public static string Root { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Omnishelf");

    public static string In(params string[] parts) => Path.Combine([Root, .. parts]);
}
