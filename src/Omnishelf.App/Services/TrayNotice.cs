using System.Security;

namespace Omnishelf.App.Services;

/// <summary>
/// The one-time Windows notification the first time closing the window leaves Omnishelf in the
/// notification area. Toasts need the app's AppUserModelID, which Velopack sets on the process and on
/// the Start menu shortcut of an installed copy; a copy that isn't installed has none and shows nothing.
/// Best effort: if Windows refuses, the close still just hides the window.
/// </summary>
public static class TrayNotice
{
    public static string Title => Omnishelf.App.Resources.Strings.TrayNoticeTitle;

    public static string Body => Omnishelf.App.Resources.Strings.TrayNoticeBody;

    /// <summary>The toast XML, with the text escaped.</summary>
    internal static string Xml(string title, string body) =>
        "<toast><visual><binding template=\"ToastGeneric\">"
        + $"<text>{SecurityElement.Escape(title)}</text><text>{SecurityElement.Escape(body)}</text>"
        + "</binding></visual></toast>";

    public static void Show(string? appUserModelId)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763) || string.IsNullOrEmpty(appUserModelId))
        {
            return;
        }

        try
        {
            var xml = new Windows.Data.Xml.Dom.XmlDocument();
            xml.LoadXml(Xml(Title, Body));
            Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(appUserModelId)
                .Show(new Windows.UI.Notifications.ToastNotification(xml));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or TypeLoadException)
        {
            // Notifications off, or no shortcut: nothing to show.
        }
    }
}
