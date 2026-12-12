using Microsoft.Win32;

namespace Omnishelf.App.Services;

/// <summary>Where the "start when I sign in" entry lives; the real one is the user's Run key.</summary>
public interface ISignInStartStore
{
    string? Read();

    void Write(string command);

    void Delete();
}

/// <summary>
/// Start Omnishelf when the user signs in to Windows, through one value in the user's own Run key
/// (HKCU, no admin): the installed exe, quoted, with one fixed flag and nothing else. The registry is the
/// only record of the choice, so a settings file can never turn it on (it isn't exported or imported).
/// Offered only for an installed copy, whose exe path stays the same across updates.
/// </summary>
public sealed class SignInStart(ISignInStartStore store, string? exePath)
{
    public const string Flag = "--at-sign-in";

    public const string ValueName = "Omnishelf";

    /// <summary>Only a full local path (C:\...) to an .exe can be written; anything else turns the option off.</summary>
    public bool CanUse => exePath is { Length: > 3 } p && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\'
        && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !p.Contains('"', StringComparison.Ordinal);

    public string? Command => CanUse ? $"\"{exePath}\" {Flag}" : null;

    /// <summary>On when our value is there, whatever path it names (it is repaired by <see cref="Repair"/>).</summary>
    public bool IsOn
    {
        get
        {
            try
            {
                return store.Read() is { Length: > 0 };
            }
            catch (Exception ex) when (IsRegistryError(ex))
            {
                return false;
            }
        }
    }

    /// <summary>Turns it on or off; false when Windows refused, so the switch can go back.</summary>
    public bool Set(bool on)
    {
        try
        {
            if (on)
            {
                if (Command is not { } command)
                {
                    return false;
                }

                store.Write(command);
            }
            else
            {
                store.Delete();
            }

            return true;
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            return false;
        }
    }

    /// <summary>When on, makes the value exactly our command again (say, after a reinstall elsewhere).</summary>
    public void Repair()
    {
        try
        {
            if (Command is { } command && store.Read() is { Length: > 0 } current && current != command)
            {
                store.Write(command);
            }
        }
        catch (Exception ex) when (IsRegistryError(ex))
        {
            // Left as it is; the switch still shows it on.
        }
    }

    private static bool IsRegistryError(Exception ex) =>
        ex is UnauthorizedAccessException or System.Security.SecurityException or IOException or PlatformNotSupportedException;

    /// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run, value "Omnishelf".</summary>
    public sealed class RunKey : ISignInStartStore
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public string? Read()
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(ValueName) as string;
        }

        public void Write(string command)
        {
            if (!OperatingSystem.IsWindows())
            {
                throw new PlatformNotSupportedException();
            }

            using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }

        public void Delete()
        {
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            using var key = Registry.CurrentUser.OpenSubKey(Key, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
