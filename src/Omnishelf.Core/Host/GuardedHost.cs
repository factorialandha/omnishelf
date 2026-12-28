using System.Collections.Concurrent;
using System.Text;

namespace Omnishelf.Core.Host;

/// <summary>
/// Wraps the raw machine for one source: canonicalises every path, applies the global
/// <see cref="DenyList"/> and the source's <see cref="ReadPolicy"/>, and records every
/// read so tests can compare it with the declared policy (threat T8).
/// </summary>
public sealed class GuardedHost(IRawHost inner, ReadPolicy policy) : IReadOnlyHost
{
    private readonly ConcurrentQueue<string> log = new();
    private readonly ConcurrentQueue<string> denied = new();

    /// <summary>Every access that was allowed, in order, as "kind:target".</summary>
    public IReadOnlyCollection<string> AccessLog => log;

    /// <summary>
    /// Every access that was refused, recorded before the exception is thrown, so a source that
    /// swallows the exception still shows up here (threat T8). Empty for a well-behaved source.
    /// </summary>
    public IReadOnlyCollection<string> DeniedLog => denied;

    public string? ReadRegistryString(RegistryHive hive, RegistryView view, string keyPath, string valueName)
    {
        CheckRegistry(hive, keyPath);
        log.Enqueue($"reg:{hive}\\{ReadPolicy.NormalizeKey(keyPath)}\\{valueName}");
        return inner.ReadRegistryString(hive, view, ReadPolicy.NormalizeKey(keyPath), valueName);
    }

    public IReadOnlyList<string> ListRegistrySubKeys(RegistryHive hive, RegistryView view, string keyPath)
    {
        CheckRegistry(hive, keyPath);
        log.Enqueue($"regkeys:{hive}\\{ReadPolicy.NormalizeKey(keyPath)}");
        return inner.ListRegistrySubKeys(hive, view, ReadPolicy.NormalizeKey(keyPath));
    }

    public bool FileExists(string path)
    {
        var p = CheckFile(path);
        log.Enqueue($"exists:{p}");
        return inner.FileExists(p);
    }

    public bool DirectoryExists(string path)
    {
        var p = CheckDirectory(path);
        log.Enqueue($"exists:{p}");
        return inner.DirectoryExists(p);
    }

    public IReadOnlyList<string> ListFiles(string directory, string pattern)
    {
        var p = CheckListing(directory, pattern);
        log.Enqueue($"list:{p}\\{pattern}");
        return [.. inner.ListFiles(p, pattern).Select(WinPath.Canonicalize).OfType<string>()];
    }

    public IReadOnlyList<(string Path, DateTimeOffset Modified)> ListFileTimes(string directory, string pattern)
    {
        var p = CheckListing(directory, pattern);
        log.Enqueue($"times:{p}\\{pattern}");
        return [.. inner.ListFileTimes(p, pattern)
            .Select(f => (Path: WinPath.Canonicalize(f.Path), f.Modified))
            .Where(f => f.Path is not null)
            .Select(f => (f.Path!, f.Modified))];
    }

    private string CheckListing(string directory, string pattern)
    {
        var p = CheckDirectory(directory);
        if (pattern.Contains('\\', StringComparison.Ordinal) || pattern.Contains('/', StringComparison.Ordinal) || pattern.Contains("..", StringComparison.Ordinal))
        {
            throw Deny($"pattern {pattern}");
        }

        return p;
    }

    public IReadOnlyList<string> ListDirectories(string directory)
    {
        var p = CheckDirectory(directory);
        log.Enqueue($"list:{p}");
        return [.. inner.ListDirectories(p).Select(WinPath.Canonicalize).OfType<string>()];
    }

    public string ReadAllText(string path, long maxBytes)
    {
        var bytes = ReadAllBytes(path, maxBytes);
        return new UTF8Encoding(false, false).GetString(bytes).TrimStart('﻿');
    }

    public byte[] ReadAllBytes(string path, long maxBytes)
    {
        var p = CheckFile(path);
        log.Enqueue($"read:{p}");

        // A link inside an allowed folder could point at a denied file (threat T3), so the
        // path the handle really opened is checked again before a single byte is read.
        return inner.ReadAllBytes(p, maxBytes, final =>
        {
            var f = WinPath.Canonicalize(final);
            if (f is not null && (string.Equals(f, p, StringComparison.OrdinalIgnoreCase) || (!DenyList.IsDenied(f) && policy.AllowsFile(f))))
            {
                return true;
            }

            denied.Enqueue($"{p} -> {final}");
            return false;
        });
    }

    public long? GetFileSize(string path)
    {
        var p = CheckFile(path);
        log.Enqueue($"size:{p}");
        return inner.GetFileSize(p);
    }

    public IReadOnlyList<string> FixedDriveRoots()
    {
        if (!policy.DriveRoots)
        {
            throw Deny("drive roots");
        }

        log.Enqueue("drives");
        return inner.FixedDriveRoots();
    }

    public string? GetKnownFolder(KnownFolder folder) => inner.GetKnownFolder(folder);

    public IReadOnlyList<InstalledPackage> FindPackagesForCurrentUser()
    {
        if (!policy.Packages)
        {
            throw Deny("packages");
        }

        log.Enqueue("packages");
        return inner.FindPackagesForCurrentUser();
    }

    /// <summary>Windows' own game list: allowed with packages, since it only names package families.</summary>
    public IReadOnlySet<string> FindGamePackageFamilies()
    {
        if (!policy.Packages)
        {
            throw Deny("gamelist");
        }

        log.Enqueue("gamelist");
        return inner.FindGamePackageFamilies();
    }

    private ReadDeniedException Deny(string what)
    {
        denied.Enqueue(what);
        return new ReadDeniedException(what);
    }

    private string CheckFile(string path)
    {
        var p = WinPath.Canonicalize(path) ?? throw Deny($"non-canonical path {path}");
        if (DenyList.IsDenied(p) || !policy.AllowsFile(p))
        {
            throw Deny(p);
        }

        return p;
    }

    private string CheckDirectory(string path)
    {
        var p = WinPath.Canonicalize(path) ?? throw Deny($"non-canonical path {path}");
        if (DenyList.IsDenied(p) || !policy.AllowsDirectory(p))
        {
            throw Deny(p);
        }

        return p;
    }

    private void CheckRegistry(RegistryHive hive, string keyPath)
    {
        if (!policy.AllowsRegistry(hive, keyPath))
        {
            throw Deny($"registry {hive}\\{keyPath}");
        }
    }
}
