using System.Security.Cryptography;
using System.Text;
using Omnishelf.Rules;
using Xunit;

namespace Omnishelf.Tests;

public sealed class ReleaseManifestTests : IDisposable
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => key.Dispose();

    private static ReleaseManifest Sample() =>
        new("OmnishelfApp", "0.1.3600", "win-x64-beta", "x64", "OmnishelfApp-0.1.3600-win-x64-beta-full.nupkg", 1234, new string('a', 64));

    [Fact]
    public void Round_trips_and_verifies()
    {
        var bytes = Sample().ToBytes();
        Assert.Equal(Sample(), ReleaseManifest.Parse(bytes));
        Assert.True(ReleaseManifest.Verify(bytes, ReleaseManifest.Sign(bytes, key), [key]));
    }

    [Fact]
    public void A_rules_signature_never_verifies_as_a_release_signature()
    {
        var bytes = Sample().ToBytes();
        Assert.False(ReleaseManifest.Verify(bytes, RulesSignature.Sign(bytes, key), [key]));
        Assert.False(RulesSignature.Verify(bytes, ReleaseManifest.Sign(bytes, key), [key]));
    }

    [Theory]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"a.nupkg","size":1}""")]
    [InlineData("""{"format":2,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"a.nupkg","size":1,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"arm64","fileName":"a.nupkg","size":1,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"linux","architecture":"x64","fileName":"a.nupkg","size":1,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"../a.nupkg","size":1,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"a.nupkg","size":0,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"a.nupkg","size":1,"sha256":"AAAA"}""")]
    [InlineData("""{"format":1,"packageId":"OmnishelfApp","version":"0.1.1","channel":"win-x64","architecture":"x64","fileName":"a.nupkg","size":1,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","extra":1}""")]
    [InlineData("[]")]
    public void Malformed_manifests_are_refused(string json) =>
        Assert.Throws<RulesFormatException>(() => ReleaseManifest.Parse(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Architecture_comes_from_the_channel()
    {
        Assert.Equal("x64", ReleaseManifest.ArchitectureOf("win-x64"));
        Assert.Equal("arm64", ReleaseManifest.ArchitectureOf("win-arm64-beta"));
        Assert.Null(ReleaseManifest.ArchitectureOf("osx-x64"));
    }
}

public sealed class ReleaseFeedsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "omnishelf-feeds-" + Guid.NewGuid().ToString("N"));

    public ReleaseFeedsTests() => Directory.CreateDirectory(dir);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void Describes_each_full_package_of_this_build_per_channel()
    {
        File.WriteAllText(Path.Combine(dir, "OmnishelfApp-0.1.3600-win-x64-beta-full.nupkg"), "x64 package");
        File.WriteAllText(Path.Combine(dir, "OmnishelfApp-0.1.3600-win-arm64-beta-full.nupkg"), "arm package");
        File.WriteAllText(Path.Combine(dir, "releases.win-x64-beta.json"), """
            {"Assets":[
              {"PackageId":"OmnishelfApp","Version":"0.1.3600","Type":"Full","FileName":"OmnishelfApp-0.1.3600-win-x64-beta-full.nupkg","SHA256":"x","Size":11},
              {"PackageId":"OmnishelfApp","Version":"0.1.3600","Type":"Delta","FileName":"OmnishelfApp-0.1.3600-win-x64-beta-delta.nupkg","SHA256":"x","Size":1},
              {"PackageId":"OmnishelfApp","Version":"0.1.3500","Type":"Full","FileName":"OmnishelfApp-0.1.3500-win-x64-beta-full.nupkg","SHA256":"x","Size":1}]}
            """);
        File.WriteAllText(Path.Combine(dir, "releases.win-arm64-beta.json"), """
            {"Assets":[{"PackageId":"OmnishelfApp","Version":"0.1.3600","Type":1,"FileName":"OmnishelfApp-0.1.3600-win-arm64-beta-full.nupkg","SHA256":"x","Size":11}]}
            """);

        var manifests = ReleaseFeeds.FullPackages(dir).ToList();

        Assert.Equal(2, manifests.Count);
        var x64 = Assert.Single(manifests, m => m.Channel == "win-x64-beta");
        Assert.Equal(("x64", "0.1.3600", 11L), (x64.Architecture, x64.Version, x64.Size));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("x64 package"u8)), x64.Sha256);
        Assert.Equal("arm64", Assert.Single(manifests, m => m.Channel == "win-arm64-beta").Architecture);
    }

    [Fact]
    public void A_package_of_another_version_is_never_signed()
    {
        File.WriteAllText(Path.Combine(dir, "OmnishelfApp-0.1.3500-win-x64-full.nupkg"), "old package");
        File.WriteAllText(Path.Combine(dir, "releases.win-x64.json"), """
            {"Assets":[{"PackageId":"OmnishelfApp","Version":"0.1.3500","Type":"Full","FileName":"OmnishelfApp-0.1.3500-win-x64-full.nupkg","SHA256":"x","Size":11}]}
            """);
        Assert.Throws<RulesFormatException>(() => ReleaseFeeds.FullPackages(dir, "0.1.3600").ToList());
        Assert.Single(ReleaseFeeds.FullPackages(dir, "0.1.3500"));
    }

    [Fact]
    public void A_feed_without_a_package_of_this_build_fails()
    {
        File.WriteAllText(Path.Combine(dir, "releases.win-x64.json"), """{"Assets":[]}""");
        Assert.Throws<RulesFormatException>(() => ReleaseFeeds.FullPackages(dir).ToList());
    }
}
