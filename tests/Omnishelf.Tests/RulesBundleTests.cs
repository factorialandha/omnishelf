using System.Security.Cryptography;
using System.Text;
using Omnishelf.Rules;
using Omnishelf.Sources.Xbox;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>The signed rules bundle (threat table, rules row): verify before parse, strict schema, no rollback.</summary>
public sealed class RulesBundleTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "omnishelf-rules-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose()
    {
        signer.Dispose();
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static byte[] Bundle(long version, string games = "\"Contoso.Game_8wekyb3d8bbwe\"", string extra = "") => Encoding.UTF8.GetBytes(
        $$"""{"format":1,"version":{{version}},"issued":"2026-11-22","xbox":{"games":[{{games}}],"notGames":[]}{{extra}}}""");

    private byte[] PublicKey => signer.ExportSubjectPublicKeyInfo();

    private RulesStore Store(params byte[][] keys) => new(folder, keys.Length == 0 ? [PublicKey] : keys, Bundle(1));

    [Fact]
    public void Repo_bundle_is_valid_and_feeds_the_xbox_list()
    {
        var rules = RulesStore.BuiltInBundle;
        Assert.Equal(RulesBundle.CurrentFormat, rules.Format);
        Assert.True(rules.Version >= 1);
        Assert.Contains("Microsoft.GamingApp_8wekyb3d8bbwe", rules.XboxNotGames);
        Assert.True(XboxKnownGames.Embedded.IsKnownNotGame("Microsoft.GamingApp_8wekyb3d8bbwe"));
        Assert.Contains(rules.RockstarTitles, t => t is { Id: "gta5", Exe: "PlayGTAV.exe", RegistryKey: "Grand Theft Auto V" });
        Assert.Contains(rules.RockstarTitles, t => t is { Id: "gta3unreal", Exe: "Gameface/Binaries/Win64/LibertyCity.exe" });
    }

    [Fact]
    public void Format_1_bundles_still_parse_without_rockstar_titles()
    {
        var rules = RulesBundle.Parse("""{"format":1,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]}}"""u8);
        Assert.Empty(rules.RockstarTitles);
    }

    [Fact]
    public void Newer_signed_bundle_is_accepted_saved_and_reloaded()
    {
        var bundle = Bundle(5);
        using (var store = Store())
        {
            Assert.Equal(RulesAcceptResult.Accepted, store.TryAccept(bundle, RulesSignature.Sign(bundle, signer)));
            Assert.Equal(5, store.Current.Version);
            Assert.Contains("Contoso.Game_8wekyb3d8bbwe", store.Current.XboxGames);
        }

        using var reopened = Store();
        Assert.Equal(5, reopened.Current.Version);
    }

    [Fact]
    public void Tampered_byte_is_rejected()
    {
        var bundle = Bundle(5);
        var sig = RulesSignature.Sign(bundle, signer);
        bundle[^3] ^= 0x01;
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, store.TryAccept(bundle, sig));
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public void Wrong_key_is_rejected()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bundle = Bundle(5);
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, store.TryAccept(bundle, RulesSignature.Sign(bundle, other)));
    }

    [Fact]
    public void Either_of_two_pinned_keys_verifies_for_rotation()
    {
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bundle = Bundle(5);
        using var store = Store(PublicKey, next.ExportSubjectPublicKeyInfo());
        Assert.Equal(RulesAcceptResult.Accepted, store.TryAccept(bundle, RulesSignature.Sign(bundle, next)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(63)]
    [InlineData(65)]
    public void Signature_of_the_wrong_length_is_rejected(int length)
    {
        var bundle = Bundle(5);
        var sig = RulesSignature.Sign(bundle, signer);
        var wrong = new byte[length];
        Array.Copy(sig, wrong, Math.Min(length, sig.Length));
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, store.TryAccept(bundle, wrong));
    }

    [Fact]
    public void Signature_without_the_domain_prefix_is_rejected()
    {
        var bundle = Bundle(5);
        var bare = signer.SignData(bundle, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        using var store = Store();
        Assert.Equal(RulesAcceptResult.BadSignature, store.TryAccept(bundle, bare));
    }

    [Fact]
    public void Rollback_and_equal_versions_are_rejected()
    {
        using var store = Store();
        var v5 = Bundle(5);
        Assert.Equal(RulesAcceptResult.Accepted, store.TryAccept(v5, RulesSignature.Sign(v5, signer)));

        var again = Bundle(5, games: "\"Other.Game_8wekyb3d8bbwe\"");
        Assert.Equal(RulesAcceptResult.NotNewer, store.TryAccept(again, RulesSignature.Sign(again, signer)));
        var older = Bundle(3);
        Assert.Equal(RulesAcceptResult.NotNewer, store.TryAccept(older, RulesSignature.Sign(older, signer)));
        Assert.Equal(5, store.Current.Version);
    }

    [Fact]
    public void Version_not_newer_than_the_built_in_one_is_rejected()
    {
        var v1 = Bundle(1);
        using var store = Store();
        Assert.Equal(RulesAcceptResult.NotNewer, store.TryAccept(v1, RulesSignature.Sign(v1, signer)));
    }

    [Fact]
    public void Rollback_stays_rejected_after_the_saved_bundle_is_lost()
    {
        using (var store = Store())
        {
            var v5 = Bundle(5);
            store.TryAccept(v5, RulesSignature.Sign(v5, signer));
        }

        File.Delete(Path.Combine(folder, "rules.bin"));
        using var reopened = Store();
        var v4 = Bundle(4);
        Assert.Equal(RulesAcceptResult.NotNewer, reopened.TryAccept(v4, RulesSignature.Sign(v4, signer)));
    }

    [Fact]
    public void Oversize_bundle_is_rejected_before_verifying()
    {
        var huge = new byte[RulesBundle.MaxBytes + 1];
        using var store = Store();
        Assert.Equal(RulesAcceptResult.TooLarge, store.TryAccept(huge, new byte[64]));
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(huge));
    }

    [Fact]
    public void Signed_bundle_with_an_unknown_top_level_section_is_accepted_and_the_section_ignored()
    {
        // A newer section (such as accounts) must not make older apps drop the whole
        // bundle and miss Xbox list updates. The bundle is signed; nothing reads a section it doesn't know.
        var bundle = Bundle(5, extra: ",\"launch\":\"cmd.exe\"");
        using var store = Store();
        Assert.Equal(RulesAcceptResult.Accepted, store.TryAccept(bundle, RulesSignature.Sign(bundle, signer)));
        Assert.Equal(5, store.Current.Version);
    }

    [Fact]
    public void Unknown_section_repeated_is_still_refused() =>
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(Bundle(5, extra: ",\"later\":1,\"later\":2")));

    [Theory]
    [InlineData("\"not a family name\"")]
    [InlineData("\"..\\\\evil_8wekyb3d8bbwe\"")]
    [InlineData("1")]
    public void Bad_xbox_entry_is_refused(string entry)
    {
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(Bundle(5, games: entry)));
    }

    [Theory]
    [InlineData("""{"format":1,"version":2,"version":3,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]}}""")]
    [InlineData("""{"format":3,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]}}""")]
    [InlineData("""{"format":1,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"..\\cmd.exe"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"C:\\x.exe"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"PlayGTAV.bat"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"GTA 5","name":"GTA","exe":"a.exe"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"a.exe"},{"id":"gta5","name":"Again","exe":"b.exe"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"a.exe","registryKey":"..\\Microsoft"}]}}""")]
    [InlineData("""{"format":2,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},"rockstar":{"titles":[{"id":"gta5","name":"GTA","exe":"a.exe","run":"calc.exe"}]}}""")]
    [InlineData("""{"format":1,"version":0,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]}}""")]
    [InlineData("""{"format":1,"version":2,"issued":"22/11/2026","xbox":{"games":[],"notGames":[]}}""")]
    [InlineData("""{"format":1,"version":2,"issued":"2026-11-22"}""")]
    [InlineData("""{"format":1,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[],"extra":[]}}""")]
    [InlineData("""[]""")]
    [InlineData("""{"format":1,"version":2,"issued":"2026-11-22","xbox":{"games":[],"notGames":[]},}""")]
    public void Malformed_bundles_are_refused(string json)
    {
        Assert.Throws<RulesFormatException>(() => RulesBundle.Parse(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Without_a_pinned_key_nothing_downloaded_is_trusted()
    {
        var bundle = Bundle(5);
        using var store = new RulesStore(folder, [], Bundle(1));
        Assert.Equal(RulesAcceptResult.NoTrustedKey, store.TryAccept(bundle, RulesSignature.Sign(bundle, signer)));
        Assert.Equal(1, store.Current.Version);
    }

    [Fact]
    public void A_pinned_key_that_is_not_p256_fails_closed()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);
        Assert.Throws<CryptographicException>(() => new RulesStore(folder, [p384.ExportSubjectPublicKeyInfo()], Bundle(1)));
        Assert.ThrowsAny<CryptographicException>(() => new RulesStore(folder, [rsa.ExportSubjectPublicKeyInfo()], Bundle(1)));
    }

    [Fact]
    public void An_older_signed_file_dropped_in_the_folder_is_not_used()
    {
        var v3 = Bundle(3);
        var v3Sig = RulesSignature.Sign(v3, signer);
        using (var store = Store())
        {
            var v5 = Bundle(5);
            store.TryAccept(v5, RulesSignature.Sign(v5, signer));
        }

        // As an older build's pair: the saved generation wins.
        File.WriteAllBytes(Path.Combine(folder, "rules.json"), v3);
        File.WriteAllBytes(Path.Combine(folder, "rules.json.sig"), v3Sig);
        using (var reopened = Store())
        {
            Assert.Equal(5, reopened.Current.Version);
        }

        // As a whole generation: the floor (5, in accepted-version) refuses it.
        var other = Path.Combine(Path.GetTempPath(), "omnishelf-rules-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var v3Store = new RulesStore(other, [PublicKey], Bundle(1)))
            {
                Assert.Equal(RulesAcceptResult.Accepted, v3Store.TryAccept(v3, v3Sig));
            }

            File.Copy(Path.Combine(other, "rules.bin"), Path.Combine(folder, "rules.bin"), overwrite: true);
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }

        using var again = Store();
        Assert.Equal(1, again.Current.Version);
    }

    [Fact]
    public void A_tampered_saved_bundle_falls_back_to_the_built_in_one()
    {
        using (var store = Store())
        {
            var v5 = Bundle(5);
            store.TryAccept(v5, RulesSignature.Sign(v5, signer));
        }

        var path = Path.Combine(folder, "rules.bin");
        var bytes = File.ReadAllBytes(path);
        bytes[^3] ^= 0x01;
        File.WriteAllBytes(path, bytes);

        using var reopened = Store();
        Assert.Equal(1, reopened.Current.Version);
    }

    [Fact]
    public void This_build_pins_one_P256_rules_key_so_signed_updates_are_accepted()
    {
        var pinned = Assert.Single(RulesKeys.Pinned);
        using var key = RulesSignature.ImportPinnedKey(pinned);
        Assert.Equal(256, key.KeySize);
        using var store = new RulesStore(Path.Combine(Path.GetTempPath(), $"rules-{Guid.NewGuid():N}"), RulesKeys.Pinned, RulesStore.BuiltInBytes());
        Assert.True(store.CanAcceptDownloads);
    }
}
