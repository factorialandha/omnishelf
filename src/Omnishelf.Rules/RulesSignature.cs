using System.Security.Cryptography;
using System.Text;

namespace Omnishelf.Rules;

/// <summary>
/// Detached ECDSA P-256 / SHA-256 signatures over a rules bundle (agreed in security review in place of
/// Ed25519, which the .NET base library does not have). The signed message is a fixed prefix plus the
/// exact bundle bytes, so the key can never vouch for anything else. Signatures are 64 bytes (r || s).
/// </summary>
public static class RulesSignature
{
    public const int SignatureLength = 64;

    /// <summary>OID of NIST P-256 (secp256r1).</summary>
    public const string P256Oid = "1.2.840.10045.3.1.7";

    private static readonly byte[] Domain = Encoding.ASCII.GetBytes("omnishelf-rules-v1\n");

    /// <summary>The bytes that are actually signed: the domain prefix, then the bundle.</summary>
    public static byte[] Message(ReadOnlySpan<byte> bundle)
    {
        var message = new byte[Domain.Length + bundle.Length];
        Domain.CopyTo(message, 0);
        bundle.CopyTo(message.AsSpan(Domain.Length));
        return message;
    }

    /// <summary>
    /// Imports a pinned public key (SubjectPublicKeyInfo, DER) and checks it is a P-256 key. Throws
    /// <see cref="CryptographicException"/> otherwise, so a wrong pin fails closed.
    /// </summary>
    public static ECDsa ImportPinnedKey(ReadOnlySpan<byte> subjectPublicKeyInfo)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out var read);
            if (read != subjectPublicKeyInfo.Length)
            {
                throw new CryptographicException("Pinned key has trailing bytes.");
            }

            var curve = key.ExportParameters(false).Curve;
            if (!curve.IsNamed || curve.Oid.Value != P256Oid)
            {
                throw new CryptographicException("Pinned key is not a P-256 key.");
            }

            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>True only if <paramref name="signature"/> is exactly 64 bytes and verifies under one of the keys.</summary>
    public static bool Verify(ReadOnlySpan<byte> bundle, ReadOnlySpan<byte> signature, IReadOnlyList<ECDsa> keys)
    {
        if (signature.Length != SignatureLength || keys.Count == 0)
        {
            return false;
        }

        var message = Message(bundle);
        foreach (var key in keys)
        {
            if (key.VerifyData(message, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Signs a bundle (release tooling and tests only; the app never holds a private key).</summary>
    public static byte[] Sign(ReadOnlySpan<byte> bundle, ECDsa privateKey) =>
        privateKey.SignData(Message(bundle), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
}
