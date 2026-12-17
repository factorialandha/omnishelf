using Omnishelf.Core.Launch;

namespace Omnishelf.Platform.Linux;

/// <summary>Linux has no Authenticode: a launcher that must carry a publisher's signature never starts here.</summary>
internal sealed class LinuxPublisherCheck : IPublisherCheck
{
    public IDisposable? HoldIfSignedBy(string exePath, string publisher) => null;
}
