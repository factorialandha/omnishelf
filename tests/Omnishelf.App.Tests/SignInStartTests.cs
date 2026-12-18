using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class SignInStartTests
{
    internal sealed class FakeRunKey : ISignInStartStore
    {
        public string? Value { get; set; }

        public bool Refuse { get; set; }

        public string? Read() => Value;

        public void Write(string command) => Value = Refuse ? throw new UnauthorizedAccessException() : command;

        public void Delete() => Value = Refuse ? throw new UnauthorizedAccessException() : null;
    }

    private const string Exe = @"C:\Users\Sam\AppData\Local\Omnishelf\current\Omnishelf.exe";

    [Fact]
    public void Turning_it_on_writes_only_the_quoted_exe_and_the_fixed_flag()
    {
        var key = new FakeRunKey();
        var start = new SignInStart(key, Exe);
        Assert.True(start.CanUse);
        Assert.False(start.IsOn);
        Assert.True(start.Set(true));
        Assert.Equal("\"" + Exe + "\" --at-sign-in", key.Value);
        Assert.True(start.IsOn);
        Assert.True(start.Set(false));
        Assert.Null(key.Value);
        Assert.False(start.IsOn);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Omnishelf.exe")]
    [InlineData(@"C:\Games\Omnishelf.dll")]
    [InlineData("C:\\Odd\"name\\Omnishelf.exe")]
    public void A_copy_without_a_lasting_exe_path_isnt_offered(string? exe)
    {
        var key = new FakeRunKey();
        var start = new SignInStart(key, exe);
        Assert.False(start.CanUse);
        Assert.False(start.Set(true));
        Assert.Null(key.Value);
    }

    [Fact]
    public void An_entry_for_an_old_path_is_pointed_at_this_copy_and_an_absent_one_stays_absent()
    {
        var key = new FakeRunKey { Value = "\"D:\\Old\\Omnishelf.exe\" --at-sign-in" };
        new SignInStart(key, Exe).Repair();
        Assert.Equal("\"" + Exe + "\" --at-sign-in", key.Value);

        var none = new FakeRunKey();
        new SignInStart(none, Exe).Repair();
        Assert.Null(none.Value);
    }

    [Fact]
    public void When_windows_refuses_the_change_is_reported_not_thrown()
    {
        var key = new FakeRunKey { Refuse = true };
        Assert.False(new SignInStart(key, Exe).Set(true));
        key.Value = "x";
        Assert.False(new SignInStart(key, Exe).Set(false));
    }

    [Fact]
    public void The_settings_file_never_carries_it()
    {
        var json = System.Text.Encoding.UTF8.GetString(SettingsBackup.Export(true, true, ViewModels.LibrarySort.Name, [], new Dictionary<Omnishelf.Library.GameKey, Omnishelf.Library.GameStats>()).Bytes!);
        Assert.DoesNotContain("sign", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("startup", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_notice_text_is_escaped_into_the_toast()
    {
        Assert.Equal(
            "<toast><visual><binding template=\"ToastGeneric\"><text>A &amp; B</text><text>&lt;i&gt;</text></binding></visual></toast>",
            TrayNotice.Xml("A & B", "<i>"));
    }
}
