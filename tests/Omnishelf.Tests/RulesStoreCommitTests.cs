using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Omnishelf.Rules;
using Xunit;

namespace Omnishelf.Tests;

/// <summary>M3: a rules update cut short at any step leaves either the whole old generation or the whole new one.</summary>
public sealed class RulesStoreCommitTests : IDisposable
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

    private static byte[] Bundle(long version, string game) => Encoding.UTF8.GetBytes(
        $$$"""{"format":1,"version":{{{version}}},"issued":"2026-12-22","xbox":{"games":["{{{game}}}"],"notGames":[]}}""");

    private RulesStore Store() => new(folder, [signer.ExportSubjectPublicKeyInfo()], Bundle(1, "Builtin.Game_8wekyb3d8bbwe"));

    private RulesAcceptResult Accept(RulesStore store, long version, string game)
    {
        var bundle = Bundle(version, game);
        return store.TryAccept(bundle, RulesSignature.Sign(bundle, signer));
    }

    /// <summary>The store starts with a valid downloaded generation, version 5.</summary>
    private void StartWithVersion5()
    {
        using var store = Store();
        Assert.Equal(RulesAcceptResult.Accepted, Accept(store, 5, "Old.Game_8wekyb3d8bbwe"));
    }

    [Theory]
    [InlineData("written", false)]
    [InlineData("committed", true)]
    public void A_crash_at_any_step_leaves_one_whole_generation(string step, bool newWins)
    {
        StartWithVersion5();
        using (var store = Store())
        {
            store.FaultAt = at =>
            {
                if (at == step)
                {
                    throw new IOException("power cut");
                }
            };

            var result = Accept(store, 6, "New.Game_8wekyb3d8bbwe");
            Assert.Equal(newWins ? RulesAcceptResult.Accepted : RulesAcceptResult.WriteFailed, result);
        }

        using var reopened = Store();
        var (version, game) = newWins ? (6, "New.Game_8wekyb3d8bbwe") : (5, "Old.Game_8wekyb3d8bbwe");
        Assert.Equal(version, reopened.Current.Version);
        Assert.Equal([game], reopened.Current.XboxGames);
        Assert.Empty(Directory.EnumerateFiles(folder, "*.tmp"));

        // Rollback protection holds whichever state survived.
        Assert.Equal(RulesAcceptResult.NotNewer, Accept(reopened, version - 1, "Older.Game_8wekyb3d8bbwe"));
    }

    [Fact]
    public void A_half_written_temporary_file_is_ignored_and_removed()
    {
        StartWithVersion5();
        var temp = Path.Combine(folder, "rules.bin.0123456789abcdef.tmp");
        File.WriteAllBytes(temp, "OSRULES1"u8.ToArray());

        using var reopened = Store();
        Assert.Equal(5, reopened.Current.Version);
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void A_damaged_generation_falls_back_to_the_built_in_rules_and_keeps_the_floor()
    {
        StartWithVersion5();
        var path = Path.Combine(folder, "rules.bin");
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..20]);

        using var reopened = Store();
        Assert.Equal(1, reopened.Current.Version);
        Assert.Equal(RulesAcceptResult.NotNewer, Accept(reopened, 5, "Same.Game_8wekyb3d8bbwe"));
        Assert.Equal(RulesAcceptResult.Accepted, Accept(reopened, 6, "New.Game_8wekyb3d8bbwe"));
    }

    [Fact]
    public void A_generation_whose_saved_version_does_not_match_its_signed_bundle_is_refused()
    {
        StartWithVersion5();
        var path = Path.Combine(folder, "rules.bin");
        var bytes = File.ReadAllBytes(path);
        BitConverter.TryWriteBytes(bytes.AsSpan(8, 8), 99L);
        File.WriteAllBytes(path, bytes);
        File.Delete(Path.Combine(folder, "accepted-version"));

        using var reopened = Store();
        Assert.Equal(1, reopened.Current.Version);
    }

    [Fact]
    public void An_older_build_s_files_are_still_used_and_their_floor_kept()
    {
        // What builds before this one left: the pair and the floor.
        Directory.CreateDirectory(folder);
        var v5 = Bundle(5, "Old.Game_8wekyb3d8bbwe");
        File.WriteAllBytes(Path.Combine(folder, "rules.json"), v5);
        File.WriteAllBytes(Path.Combine(folder, "rules.json.sig"), RulesSignature.Sign(v5, signer));
        File.WriteAllText(Path.Combine(folder, "accepted-version"), 5.ToString(CultureInfo.InvariantCulture));

        using (var store = Store())
        {
            Assert.Equal(5, store.Current.Version);
            Assert.Equal(RulesAcceptResult.NotNewer, Accept(store, 4, "Older.Game_8wekyb3d8bbwe"));
            Assert.Equal(RulesAcceptResult.Accepted, Accept(store, 6, "New.Game_8wekyb3d8bbwe"));
        }

        using var reopened = Store();
        Assert.Equal(6, reopened.Current.Version);
        Assert.Equal("6", File.ReadAllText(Path.Combine(folder, "accepted-version")));
    }

    [Fact]
    public void A_damaged_generation_never_falls_back_to_an_older_build_s_pair()
    {
        Directory.CreateDirectory(folder);
        var v5 = Bundle(5, "Old.Game_8wekyb3d8bbwe");
        File.WriteAllBytes(Path.Combine(folder, "rules.json"), v5);
        File.WriteAllBytes(Path.Combine(folder, "rules.json.sig"), RulesSignature.Sign(v5, signer));
        using (var store = Store())
        {
            Assert.Equal(RulesAcceptResult.Accepted, Accept(store, 6, "New.Game_8wekyb3d8bbwe"));
        }

        var path = Path.Combine(folder, "rules.bin");
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..20]);
        File.Delete(Path.Combine(folder, "accepted-version"));

        using var reopened = Store();
        Assert.Equal(1, reopened.Current.Version);
    }

    [Fact]
    public void An_older_build_s_floor_alone_still_refuses_rollback()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "accepted-version"), "7");
        using var store = Store();
        Assert.Equal(RulesAcceptResult.NotNewer, Accept(store, 6, "Older.Game_8wekyb3d8bbwe"));
        Assert.Equal(RulesAcceptResult.Accepted, Accept(store, 8, "New.Game_8wekyb3d8bbwe"));
    }
}
