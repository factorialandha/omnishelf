using System.Globalization;
using System.Security.Cryptography;
using Omnishelf.Rules;

// omnishelf-rules check  <bundle.json>
// omnishelf-rules keygen <private-key.pem>          writes the private key there (never into the repo); prints the public key to pin
// omnishelf-rules sign   <bundle.json> <out.sig>    private key PEM from OMNISHELF_RULES_KEY (CI secret, main only)
// omnishelf-rules verify <bundle.json> <bundle.sig> <public-key-base64>
// omnishelf-rules verify-pinned <bundle.json> <bundle.sig>   against the keys this build pins (RulesKeys)
// omnishelf-rules sign-release <releases-dir> <out-dir> <version>   a signed manifest per full package in vpk's feeds;
//                                                             private key PEM from OMNISHELF_RELEASE_KEY (CI secret, main and beta)
// omnishelf-rules verify-release-pinned <releases-dir> <out-dir> <version>   every manifest against ReleaseKeys and its package
// (keygen makes the release key too: store it as OMNISHELF_RELEASE_KEY and pin its public key in ReleaseKeys.)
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

            Console.WriteLine("Private key written. Store it as the OMNISHELF_RULES_KEY (or OMNISHELF_RELEASE_KEY) secret and keep it out of the repo.");
            Console.WriteLine("Public key to pin in RulesKeys (or ReleaseKeys) (SubjectPublicKeyInfo, base64):");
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

        case ["sign-release", var releasesDir, var outDir, var runVersion]:
        {
            var pem = Environment.GetEnvironmentVariable("OMNISHELF_RELEASE_KEY");
            if (string.IsNullOrWhiteSpace(pem))
            {
                Console.Error.WriteLine("OMNISHELF_RELEASE_KEY is not set.");
                return 2;
            }

            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (key.ExportParameters(false).Curve.Oid.Value != RulesSignature.P256Oid)
            {
                Console.Error.WriteLine("The release key is not a P-256 key.");
                return 2;
            }

            Directory.CreateDirectory(outDir);
            var signed = 0;
            foreach (var manifest in ReleaseFeeds.FullPackages(releasesDir, runVersion))
            {
                var bytes = manifest.ToBytes();
                var name = ReleaseManifest.AssetName(manifest.PackageId, manifest.Version, manifest.Channel);
                File.WriteAllBytes(Path.Combine(outDir, name), bytes);
                File.WriteAllBytes(Path.Combine(outDir, name + ".sig"), ReleaseManifest.Sign(bytes, key));
                Console.WriteLine($"Signed {name}: {manifest.FileName}, {manifest.Size} bytes, sha256 {manifest.Sha256}");
                signed++;
            }

            if (signed == 0)
            {
                Console.Error.WriteLine("No full packages found in the update feeds.");
                return 1;
            }

            return 0;
        }

        case ["verify-release-pinned", var releasesDir, var outDir, var runVersion]:
        {
            // The release job's check that every package has a manifest signed by a key this build pins, matching it.
            var keys = ReleaseKeys.Pinned.Select(k => RulesSignature.ImportPinnedKey(k)).ToList();
            try
            {
                if (keys.Count == 0)
                {
                    Console.Error.WriteLine("No release key is pinned in ReleaseKeys.");
                    return 1;
                }

                var expected = ReleaseFeeds.FullPackages(releasesDir, runVersion).ToList();
                foreach (var want in expected)
                {
                    var path = Path.Combine(outDir, ReleaseManifest.AssetName(want.PackageId, want.Version, want.Channel));
                    var bytes = File.ReadAllBytes(path);
                    if (!ReleaseManifest.Verify(bytes, File.ReadAllBytes(path + ".sig"), keys) || ReleaseManifest.Parse(bytes) != want)
                    {
                        Console.Error.WriteLine($"{Path.GetFileName(path)} does NOT verify against the pinned keys or doesn't match {want.FileName}.");
                        return 1;
                    }
                }

                Console.WriteLine($"{expected.Count} release manifests OK against a pinned key.");
                return expected.Count > 0 ? 0 : 1;
            }
            finally
            {
                keys.ForEach(k => k.Dispose());
            }
        }

        default:
            Console.Error.WriteLine("Usage: omnishelf-rules check <bundle> | keygen <key.pem> | sign <bundle> <out.sig> | verify <bundle> <sig> <public-key-base64> | verify-pinned <bundle> <sig> | sign-release <releases-dir> <out-dir> <version> | verify-release-pinned <releases-dir> <out-dir> <version>");
            return 2;
    }
}
catch (Exception ex) when (ex is RulesFormatException or CryptographicException or IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Text.Json.JsonException or InvalidOperationException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
