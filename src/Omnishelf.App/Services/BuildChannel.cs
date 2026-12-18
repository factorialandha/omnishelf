using System.Reflection;

namespace Omnishelf.App.Services;

/// <summary>
/// The branch CI built this copy from, stamped at build time (AssemblyMetadata "OmnishelfChannel" from
/// ci/pipeline.yml). Preview builds always use the test art server: preview runs the
/// newest app code, which may call server routes that only the staging Worker has until the next promotion.
/// </summary>
internal static class BuildChannel
{
    public static string Name { get; } = typeof(BuildChannel).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "OmnishelfChannel")?.Value ?? "";

    /// <summary>True in preview builds: the art server is fixed to staging and its switch can't be turned off.</summary>
    public static bool ForcesTestArtServer { get; internal set; } = string.Equals(Name, "preview", StringComparison.Ordinal);
}
