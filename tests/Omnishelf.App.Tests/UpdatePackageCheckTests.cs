using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class UpdatePackageCheckTests : IDisposable
{
    private const string Ms2011 = "8F43288AD272F3103B6FB1428485EA3014C0BCFE";
    private const string Eku = UpdatePackageCheck.OurEku;

    private static readonly SignerFacts Ours = new(["IT Strategy LLC", "IT Strategy LLC"], "Microsoft ID Verified CS EOC CA 01", [Eku, "1.3.6.1.5.5.7.3.3"], "ABC");
    private static readonly SignerFacts Microsoft = new(["Microsoft Corporation", "Microsoft Corporation"], "Microsoft Code Signing PCA 2011", [], Ms2011);

    private readonly string dir = Path.Combine(Path.GetTempPath(), "omnishelf-upd-" + Guid.NewGuid().ToString("N"));

    public UpdatePackageCheckTests() => Directory.CreateDirectory(dir);

    public void Dispose() => Directory.Delete(dir, recursive: true);

    private string Package(params (string Name, string Body)[] entries)
    {
        var path = Path.Combine(dir, $"p{Guid.NewGuid():N}.nupkg");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, body) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(body);
        }

        return path;
    }

    // Fake programs: "MZ" then who signed it ("ours", "ms", or anything else for unsigned).
    private static SignerFacts? Signer(string file) => File.ReadAllText(file)[2..] switch
    {
        "ours" => Ours,
        "ms" => Microsoft,
        _ => null,
    };

    [Fact]
    public void Trusts_only_our_artifact_signing_identity_or_microsofts_roots()
    {
        Assert.True(UpdatePackageCheck.IsTrustedSigner(Ours));
        Assert.True(UpdatePackageCheck.IsTrustedSigner(Microsoft));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(null));

        // Same name, another CA (a different company called IT Strategy LLC with an ordinary certificate).
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = "Sectigo Public Code Signing CA R36" }));
        // Microsoft rotates Artifact Signing certificates between its EOC and AOC issuing CAs.
        Assert.True(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = "Microsoft ID Verified CS AOC CA 04" }));
        Assert.True(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = "Microsoft ID Verified CS EOC CA 02" }));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = "Microsoft ID Verified CS XOC CA 01" }));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = "Microsoft ID Verified CS AOC CA 04 Evil" }));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { IssuerCommonName = null }));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { Ekus = ["1.3.6.1.5.5.7.3.3"] }));
        // Another Artifact Signing identity, even with our name and issuer.
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { Ekus = ["1.3.6.1.4.1.311.97.1.2.3", "1.3.6.1.5.5.7.3.3"] }));
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Ours with { SubjectNames = ["IT Strategy LLC Evil"] }));

        // "Microsoft Corporation" from anywhere but Microsoft's roots.
        Assert.False(UpdatePackageCheck.IsTrustedSigner(Microsoft with { RootThumbprint = "0000" }));
    }

    [Fact]
    public void Reads_names_by_oid_so_a_quoted_comma_cant_fake_one()
    {
        var name = new X500DistinguishedName("CN=Evil, O=\"Evil, O=IT Strategy LLC\"");
        Assert.Equal(["Evil, O=IT Strategy LLC"], SignerFacts.Values(name, "2.5.4.10"));
        Assert.Equal(["Evil"], SignerFacts.Values(name, "2.5.4.3"));
    }

    [Fact]
    public void Passes_a_clean_package_and_names_every_problem_in_a_bad_one()
    {
        var good = Package(
            ("lib/app/Omnishelf.exe", "MZours"),
            ("lib/app/System.Private.CoreLib.dll", "MZms"),
            ("lib/app/Omnishelf.runtimeconfig.json", """{"runtimeOptions":{"tfm":"net10.0","configProperties":{"System.GC.Concurrent":true,"System.StartupHookProvider.IsSupported":false}}}"""),
            ("lib/app/Omnishelf.deps.json", """{"targets":{"x":{"Avalonia/12.1.6":{"runtime":{"lib/net8.0/Avalonia.dll":{}}}}}}"""),
            ("Omnishelf.nuspec", "<package/>"),
            ("[Content_Types].xml", "<Types/>"));
        Assert.Empty(UpdatePackageCheck.Check(good, Path.Combine(dir, "s1"), Signer));

        var bad = Package(
            ("lib/app/Omnishelf.exe", "MZours"),
            ("lib/app/Update.exe", "MZnobody"),
            ("lib/app/readme.txt", "MZnobody"), // A program by content, whatever its name.
            ("lib/app/payload.bin", "data"),
            ("lib/app/Omnishelf.runtimeconfig.json", """{"runtimeOptions":{"configProperties":{"STARTUP_HOOKS":"evil.dll"}}}"""),
            ("lib/app/Other.runtimeconfig.json", """{"runtimeOptions":{"additionalProbingPaths":["C:\\evil"]}}"""),
            ("lib/app/Omnishelf.runtimeconfig.dev.json", """{"runtimeOptions":{}}"""),
            ("lib/app/Omnishelf.deps.json", """{"targets":{"x":{"Evil/1.0":{"runtime":{"../../evil.dll":{}}}}}}"""));
        Assert.Equal(
        [
            "lib/app/Update.exe: not signed by a pinned publisher",
            "lib/app/readme.txt: not signed by a pinned publisher",
            "lib/app/payload.bin: file type not allowed",
            "lib/app/Omnishelf.runtimeconfig.json: runtime config adds a startup hook or probing path",
            "lib/app/Other.runtimeconfig.json: runtime config adds a startup hook or probing path",
            "lib/app/Omnishelf.runtimeconfig.dev.json: dev runtime config not allowed",
            "lib/app/Omnishelf.deps.json: deps file points outside the package",
        ], UpdatePackageCheck.Check(bad, Path.Combine(dir, "s2"), Signer));
    }

    // Omnishelf.runtimeconfig.json from the same real package.
    private const string RealRuntimeConfig = """
        {"runtimeOptions":{"tfm":"net10.0","includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.16"}],
        "configProperties":{"MVVMTOOLKIT_ENABLE_INOTIFYPROPERTYCHANGING_SUPPORT":true,
        "System.Reflection.Metadata.MetadataUpdater.IsSupported":false,
        "System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization":false,
        "CSWINRT_USE_WINDOWS_UI_XAML_PROJECTIONS":false}}}
        """;

    [Fact]
    public void Passes_the_files_vpk_puts_in_every_real_package()
    {
        // Every non-program entry of a real beta package (v0.1.3225, win-x64), with made-up bodies.
        var real = Package(
            ("_rels/.rels", "<Relationships/>"),
            ("OmnishelfApp.nuspec", "<package/>"),
            ("[Content_Types].xml", "<Types/>"),
            ("package/services/metadata/core-properties/0123456789abcdef.psmdcp", "<coreProperties/>"),
            ("lib/app/sq.version", "<package><metadata><id>OmnishelfApp</id></metadata></package>"),
            ("lib/app/Omnishelf.exe", "MZours"),
            ("lib/app/Omnishelf.runtimeconfig.json", RealRuntimeConfig),
            ("lib/app/Omnishelf.deps.json", """{"targets":{}}"""));
        Assert.Empty(UpdatePackageCheck.Check(real, Path.Combine(dir, "real"), Signer));

        // Only at that exact path: anywhere else it is just an unknown file type.
        var moved = Package(
            ("lib/app/Omnishelf.exe", "MZours"),
            ("lib/app/sub/sq.version", "<package/>"),
            ("sq.version", "<package/>"));
        Assert.Equal(
        [
            "lib/app/sub/sq.version: file type not allowed",
            "sq.version: file type not allowed",
        ], UpdatePackageCheck.Check(moved, Path.Combine(dir, "moved"), Signer));
    }

    [Theory]
    [InlineData("""{"runtimeOptions":{"configProperties":{"System.StartupHookProvider.IsSupported":true}}}""", false)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"Avalonia.Something":1}}}""", true)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"Evil.Switch":true}}}""", false)]
    [InlineData("""{"runtimeOptions":{"configProperties":{"MVVMTOOLKIT_ENABLE_INOTIFYPROPERTYCHANGING_SUPPORT_EVIL":true}}}""", false)]
    [InlineData("""{"runtimeOptions":{}}""", true)]
    [InlineData("""{}""", false)]
    [InlineData("""not json""", false)]
    public void Runtime_config_rules(string json, bool safe) => Assert.Equal(safe, UpdatePackageCheck.IsSafeRuntimeConfig(json));

    [Theory]
    [InlineData("""{"a":"lib/net8.0/x.dll"}""", true)]
    [InlineData("""{"a":"C:\\evil\\x.dll"}""", false)]
    [InlineData("""{"/abs/x.dll":{}}""", false)]
    [InlineData("""{"a":["ok","..\\up.dll"]}""", false)]
    public void Deps_rules(string json, bool safe) => Assert.Equal(safe, UpdatePackageCheck.IsSafeDeps(json));

    [Fact]
    public void Entry_names_never_choose_where_a_program_is_unpacked()
    {
        var staging = Path.Combine(dir, "s3");
        Assert.Empty(UpdatePackageCheck.Check(Package(("../../outside.dll", "MZours")), staging, Signer));
        Assert.False(File.Exists(Path.Combine(dir, "outside.dll")));
        Assert.All(Directory.GetFiles(staging), f => Assert.StartsWith(Path.GetFullPath(staging), Path.GetFullPath(f), StringComparison.Ordinal));
    }

    [Fact]
    public void A_package_with_no_programs_or_not_a_zip_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => UpdatePackageCheck.Check(Package(("notes.txt", "hi")), Path.Combine(dir, "s4"), Signer));
        var notZip = Path.Combine(dir, "junk.nupkg");
        File.WriteAllText(notZip, "not a zip");
        Assert.Throws<InvalidDataException>(() => UpdatePackageCheck.Check(notZip, Path.Combine(dir, "s5"), Signer));
    }
}
