using System.Globalization;
using System.Security.Cryptography;
using Omnishelf.Rules;

// omnishelf-rules check  <bundle.json>
// omnishelf-rules keygen <private-key.pem>          writes the private key there (never into the repo); prints the public key to pin
// omnishelf-rules sign   <bundle.json> <out.sig>    private key PEM from OMNISHELF_RULES_KEY (CI secret, main only)
// omnishelf-rules verify <bundle.json> <bundle.sig> <public-key-base64>
// omnishelf-rules verify-pinned <bundle.json> <bundle.sig>   against the keys this build pins (RulesKeys)
var invariant = CultureInfo.InvariantCulture;
try
{
    switch (args)
    {
        case ["check", var bundlePath]:
        {
            var rules = RulesBundle.Parse(File.ReadAllBytes(bundlePath));
            Console.WriteLine(string.Create(invariant, $"OK: format {rules.Format}, version {rules.Version}, issued {rules.Issued:yyyy-MM-dd}, xbox games {rules.XboxGames.Count}, not games {rules.XboxNotGames.Count}, rockstar titles {rules.RockstarTitles.Count}"));
            return 0;
        }

        case ["keygen", var keyPath]:
        {
            if (File.Exists(keyPath))
            {
                Console.Error.WriteLine("Refusing to overwrite an existing key file.");
                return 2;
            }

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var pem = key.ExportPkcs8PrivateKeyPem();
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var file = new FileStream(keyPath, options))
            using (var writer = new StreamWriter(file))
            {
                writer.Write(pem);
            }

            Console.WriteLine("Private key written. Store it as the OMNISHELF_RULES_KEY secret and keep it out of the repo.");
            Console.WriteLine("Public key to pin in RulesKeys (SubjectPublicKeyInfo, base64):");
            Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
            return 0;
        }

        case ["sign", var bundlePath, var sigPath]:
        {
            var pem = Environment.GetEnvironmentVariable("OMNISHELF_RULES_KEY");
            if (string.IsNullOrWhiteSpace(pem))
            {
                Console.Error.WriteLine("OMNISHELF_RULES_KEY is not set.");
                return 2;
            }

            var bundle = File.ReadAllBytes(bundlePath);
            RulesBundle.Parse(bundle); // Never sign something the app would refuse.
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (key.ExportParameters(false).Curve.Oid.Value != RulesSignature.P256Oid)
            {
                Console.Error.WriteLine("The signing key is not a P-256 key.");
                return 2;
            }

            File.WriteAllBytes(sigPath, RulesSignature.Sign(bundle, key));
            Console.WriteLine("Signed.");
            return 0;
        }

        case ["verify", var bundlePath, var sigPath, var publicKey]:
        {
            using var key = RulesSignature.ImportPinnedKey(Convert.FromBase64String(publicKey));
            var bundle = File.ReadAllBytes(bundlePath);
            if (!RulesSignature.Verify(bundle, File.ReadAllBytes(sigPath), [key]))
            {
                Console.Error.WriteLine("Signature does NOT verify.");
                return 1;
            }

            var rules = RulesBundle.Parse(bundle);
            Console.WriteLine(string.Create(invariant, $"Signature OK, version {rules.Version}."));
            return 0;
        }

        case ["verify-pinned", var bundlePath, var sigPath]:
        {
            // The release job's check that the secret signing key matches a key this build pins.
            var keys = RulesKeys.Pinned.Select(k => RulesSignature.ImportPinnedKey(k)).ToList();
            try
            {
                var bundle = File.ReadAllBytes(bundlePath);
                if (keys.Count == 0 || !RulesSignature.Verify(bundle, File.ReadAllBytes(sigPath), keys))
                {
                    Console.Error.WriteLine("Signature does NOT verify against the pinned keys.");
                    return 1;
                }

                Console.WriteLine(string.Create(invariant, $"Signature OK against a pinned key, version {RulesBundle.Parse(bundle).Version}."));
                return 0;
            }
            finally
            {
                keys.ForEach(k => k.Dispose());
            }
        }

        default:
            Console.Error.WriteLine("Usage: omnishelf-rules check <bundle> | keygen <key.pem> | sign <bundle> <out.sig> | verify <bundle> <sig> <public-key-base64> | verify-pinned <bundle> <sig>");
            return 2;
    }
}
catch (Exception ex) when (ex is RulesFormatException or CryptographicException or IOException or UnauthorizedAccessException or FormatException or ArgumentException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
