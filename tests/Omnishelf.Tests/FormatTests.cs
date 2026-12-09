using Omnishelf.Formats;
using Xunit;
using FormatException = Omnishelf.Formats.FormatException;

namespace Omnishelf.Tests;

public class FormatTests
{
    [Fact]
    public void Vdf_parses_nested_objects_comments_and_escapes()
    {
        var vdf = VdfReader.Parse("""
            // comment
            "Root" { "a" "1" "Nested" { "path" "C:\\Games\\X" } "b" "say \"hi\"" }
            """);

        Assert.Equal("1", vdf.GetString("root", "A"));
        Assert.Equal(@"C:\Games\X", vdf.GetString("Root", "nested", "path"));
        Assert.Equal("say \"hi\"", vdf.GetString("Root", "b"));
    }

    [Theory]
    [InlineData("\"a\" { \"b\" \"c\"")]
    [InlineData("\"a\" \"unterminated")]
    [InlineData("}")]
    [InlineData("\"a\"")]
    public void Vdf_rejects_malformed_input(string text) =>
        Assert.Throws<FormatException>(() => VdfReader.Parse(text));

    [Fact]
    public void Vdf_caps_nesting_depth()
    {
        var bomb = string.Concat(Enumerable.Repeat("\"k\" { ", 1000)) + string.Concat(Enumerable.Repeat("} ", 1000));
        Assert.Throws<FormatException>(() => VdfReader.Parse(bomb));
    }

    [Fact]
    public void Protobuf_rejects_truncated_and_oversized_lengths()
    {
        Assert.Throws<FormatException>(() => BattleNetProductDb.Parse([0x0a, 0xff, 0xff, 0x03, 0x01]));
        Assert.Throws<FormatException>(() => BattleNetProductDb.Parse([0x0a]));
        Assert.Throws<FormatException>(() => BattleNetProductDb.Parse([0x0b, 0x00]));
    }

    [Fact]
    public void Ea_xml_with_a_dtd_is_refused()
    {
        const string xxe = """<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file:///c:/windows/win.ini">]><DiPManifest><contentIDs><contentID>&e;</contentID></contentIDs></DiPManifest>""";
        Assert.Throws<FormatException>(() => XmlFormats.ParseEaInstallerData(xxe));
    }

    [Fact]
    public void Ea_xml_older_layout_reads_title_by_locale()
    {
        var data = XmlFormats.ParseEaInstallerData("""
            <game><metadata>
              <localeInfo locale="de_DE"><title>Spiel</title></localeInfo>
              <localeInfo locale="en_US"><title>Game</title></localeInfo>
            </metadata><contentIDs><contentID>71171</contentID></contentIDs></game>
            """);
        Assert.Equal("Game", data.Title);
        Assert.Equal(["71171"], data.ContentIds);
    }

    [Fact]
    public void Json_depth_is_capped()
    {
        var deep = "{\"a\":" + string.Concat(Enumerable.Repeat("[", 200)) + string.Concat(Enumerable.Repeat("]", 200)) + "}";
        Assert.Throws<FormatException>(() => JsonFormats.ParseGogInfo(deep));
    }

    [Fact]
    public void Gaming_root_reads_folders_and_rejects_other_files()
    {
        Assert.Equal(["XboxGames", "Games"], GamingRoot.Parse(Fixtures.GamingRootBytes("XboxGames", "Games")));
        Assert.Throws<FormatException>(() => GamingRoot.Parse("MZ\0\0\0\0\0\0"u8));
    }

    [Theory]
    [InlineData("-a -b", new[] { "-a", "-b" })]
    [InlineData("-skip \"intro movie\" x", new[] { "-skip", "intro movie", "x" })]
    [InlineData("  ", new string[0])]
    public void Command_line_split_removes_quotes(string input, string[] expected) =>
        Assert.Equal(expected, Omnishelf.Sources.CommandLine.Split(input));

    [Theory]
    [InlineData("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", "8wekyb3d8bbwe")]
    public void Publisher_id_matches_windows(string publisher, string expected) =>
        Assert.Equal(expected, Omnishelf.Formats.PackageIdentity.PublisherId(publisher));

    [Fact]
    public void Package_manifest_rejects_dtds() =>
        Assert.Throws<Omnishelf.Formats.FormatException>(() => Omnishelf.Formats.PackageManifest.ParseIdentity(
            "<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]><Package><Identity Name=\"&e;\" Publisher=\"CN=x\"/></Package>"));
}
