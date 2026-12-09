namespace Omnishelf.Core.Host;

public enum RegistryHive
{
    CurrentUser,
    LocalMachine,
}

/// <summary>Which registry view to read. Many launchers write 32-bit keys.</summary>
public enum RegistryView
{
    Default,
    Registry32,
    Registry64,
}

/// <summary>An installed Windows app package, as the package API reports it.</summary>
public sealed record InstalledPackage(
    string FamilyName,
    string FullName,
    string? InstallLocation,
    string? DisplayName,
    IReadOnlyList<string> AppIds,
    bool IsFramework,
    bool IsResource,
    bool IsStoreSigned)
{
    public string? LogoPath { get; init; }
}
