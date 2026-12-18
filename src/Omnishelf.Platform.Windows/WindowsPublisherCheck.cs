using System.Security.Cryptography.X509Certificates;
using Omnishelf.Core.Launch;

namespace Omnishelf.Platform.Windows;

/// <summary>
/// Authenticode check of a launcher's exe at launch time. The file is opened first with read sharing
/// only (no write, rename or delete), then verified fresh with WinVerifyTrust and the signer's subject
/// O and CN read per RDN. Nothing is cached: a cache keyed on size and write time could be fooled by a
/// swapped, padded file with a reset timestamp.
/// </summary>
internal sealed class WindowsPublisherCheck : IPublisherCheck
{
    private const string CnOid = "2.5.4.3";
    private const string OOid = "2.5.4.10";

    public IDisposable? HoldIfSignedBy(string exePath, string publisher)
    {
        FileStream? hold = null;
        try
        {
            // Fails if anyone has the file open for writing: that counts as not signed.
            hold = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var cert = Authenticode.ValidSigner(exePath);
            if (cert is not null && (Has(cert.SubjectName, OOid, publisher) || Has(cert.SubjectName, CnOid, publisher)))
            {
                var result = hold;
                hold = null;
                return result;
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            hold?.Dispose();
        }
    }

    private static bool Has(X500DistinguishedName name, string oid, string expected)
    {
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (!rdn.HasMultipleElements && rdn.GetSingleElementType().Value == oid
                && string.Equals(rdn.GetSingleElementValue(), expected, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
