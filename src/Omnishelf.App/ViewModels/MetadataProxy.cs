namespace Omnishelf.App.ViewModels;

/// <summary>Where cover art comes from: the Omnishelf metadata Worker on Cloudflare (services/metadata-proxy).</summary>
internal static class MetadataProxy
{
    /// <summary>The production Worker (deployed from main by Cloudflare Workers Builds).</summary>
    public const string DefaultUrl = "https://omnishelf-metadata.itstrategy.workers.dev/";

    /// <summary>The staging Worker (deployed from preview); Settings > Privacy > "Use the test art server".</summary>
    public const string StagingUrl = "https://omnishelf-metadata-staging.itstrategy.workers.dev/";
}
