using Omnishelf.Core.Host;

namespace Omnishelf.Sources;

/// <summary>One installed-programs entry (the "Apps and features" list).</summary>
public sealed record UninstallEntry(string KeyName, string? DisplayName, string? Publisher, string? InstallLocation, string? UninstallString);

/// <summary>Reads HKLM's uninstall entries from both registry views, de-duplicated by key name.</summary>
public static class UninstallEntries
{
    public const int MaxEntries = 5_000;

    public static IReadOnlyList<UninstallEntry> Read(IReadOnlyHost host, Func<string, bool>? keyFilter = null)
    {
        var result = new Dictionary<string, UninstallEntry>(StringComparer.OrdinalIgnoreCase);
        var root = RegistryPrefix.Uninstall.Prefix;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            foreach (var key in host.ListRegistrySubKeys(RegistryHive.LocalMachine, view, root).Take(MaxEntries))
            {
                if (result.ContainsKey(key) || (keyFilter is not null && !keyFilter(key)))
                {
                    continue;
                }

                var path = $"{root}\\{key}";
                string? Get(string name) => host.ReadRegistryString(RegistryHive.LocalMachine, view, path, name);
                result[key] = new UninstallEntry(key, Get("DisplayName"), Get("Publisher"), Get("InstallLocation"), Get("UninstallString"));
            }
        }

        return [.. result.Values];
    }
}
