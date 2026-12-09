namespace Omnishelf.Core;

/// <summary>
/// The public GitHub repository that every built-in address points at: the update feed, the detection
/// rules, Report a problem, the privacy policy and the About links. Moving the code to another repository
/// means changing <see cref="Owner"/> and <see cref="Name"/> here and nowhere else; CI's anonymous download
/// check (ci/check-public-downloads.sh) reads the same two values from this file.
/// </summary>
public static class PublicRepo
{
    public const string Owner = "factorialandha";

    public const string Name = "omnishelf";

    /// <summary>https://github.com/OWNER/NAME, with no trailing slash.</summary>
    public const string Url = "https://github.com/" + Owner + "/" + Name;

    /// <summary>"github.com/OWNER/NAME", for link text.</summary>
    public const string Display = "github.com/" + Owner + "/" + Name;

    /// <summary>The path GitHub serves a tagged release's files under.</summary>
    public const string ReleaseDownloadsPath = "/" + Owner + "/" + Name + "/releases/download/";

    public const string LatestDownloadUrl = Url + "/releases/latest/download/";

    public const string PrivacyUrl = Url + "/blob/main/PRIVACY.md";

    public const string NoticesUrl = Url + "/blob/main/THIRD-PARTY-NOTICES.md";

    public const string NewIssueUrl = Url + "/issues/new";
}
