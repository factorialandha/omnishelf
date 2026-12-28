using System.Net;
using System.Text.RegularExpressions;
using Omnishelf.Core.Accounts;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Sources;
using Omnishelf.Formats;
using Omnishelf.Rules;
using Omnishelf.Sources.Accounts;
using Omnishelf.Sources.Ubisoft;
using Xunit;

namespace Omnishelf.Tests;

public sealed class UbisoftAccountTests
{
    private const string App = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string Page = "aaaaaaaa-0000-4000-8000-000000000002";
    private const string User = "11111111-2222-3333-4444-555555555555";
    private const string Session = "66666666-7777-8888-9999-000000000000";
    private const string SpaceA = "bbbbbbbb-0000-4000-8000-000000000001";
    private const string SpaceB = "bbbbbbbb-0000-4000-8000-000000000002";
    private const string Sessions = "https://public-ubiservices.ubi.com/v3/profiles/sessions";
    private const string Origin = "https://connect.ubisoft.com";

    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private static readonly SessionTicket Ticket = new("TICKET.abc", Session, User);

    private static UbisoftAccountProvider Provider(params UbisoftGame[] games) =>
        new(new UbisoftClient(App, Page), () => games, (_, _) => Task.CompletedTask);

    private sealed class UbiHttp(Func<Uri, AccountResponse> answer) : IAccountHttp
    {
        public List<(Uri Uri, AccountAuth Auth)> Calls { get; } = [];

        public Task<AccountResponse> GetAsync(Uri uri, CancellationToken ct) => throw new InvalidOperationException("Ubisoft never uses cookies.");

        public Task<AccountResponse> GetAsync(Uri uri, AccountAuth auth, CancellationToken ct)
        {
            Calls.Add((uri, auth));
            return Task.FromResult(answer(uri));
        }
    }

    private static AccountResponse Stats(params (string Name, string Value, string Unit)[] cards) => new(HttpStatusCode.OK,
        "{\"Statscards\":[" + string.Join(",", cards.Select(c => $$"""{"displayName":"x","statName":"{{c.Name}}","value":"{{c.Value}}","unit":"{{c.Unit}}"}""")) + "]}", "application/json");

    [Fact]
    public async Task Playtime_is_read_for_listed_games_only_through_the_one_allowed_address()
    {
        var http = new UbiHttp(u => u.Query.EndsWith(SpaceA, StringComparison.Ordinal)
            ? Stats(("TotalPlaytimeDarkzone", "999999", "Seconds"), ("TotalAbsolutePlaytime", "7260", "Seconds"))
            : new AccountResponse(HttpStatusCode.NotFound, "{}", "application/json"));
        var import = await Provider(new("4932", "A", SpaceA), new("635", "B", SpaceB), new("not-an-id", "C", SpaceB), new("1253", "D", "x"))
            .ImportWithTicketAsync(http, Ticket, Now, CancellationToken.None);

        Assert.Equal(new AccountGame("4932", "A", 121), Assert.Single(import.Games));
        Assert.Equal(2, http.Calls.Count);
        Assert.All(http.Calls, c =>
        {
            Assert.True(AccountEndpoints.Ubisoft.AllowsApi(c.Uri));
            Assert.Equal("Ubi_v1 t=TICKET.abc", c.Auth.Authorization);
            Assert.Contains(new KeyValuePair<string, string>("Ubi-AppId", App), c.Auth.Headers);
            Assert.Contains(new KeyValuePair<string, string>("Ubi-SessionId", Session), c.Auth.Headers);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task A_refusal_stops_the_import_at_once(HttpStatusCode status)
    {
        var http = new UbiHttp(_ => new AccountResponse(status, "{}", "application/json"));
        await Assert.ThrowsAsync<InvalidDataException>(() => Provider(new("4932", "A", SpaceA), new("635", "B", SpaceB)).ImportWithTicketAsync(http, Ticket, Now, CancellationToken.None));
        Assert.Single(http.Calls);
    }

    [Fact]
    public async Task At_most_300_games_are_asked_about()
    {
        var http = new UbiHttp(_ => Stats());
        await Provider([.. Enumerable.Range(1, 400).Select(i => new UbisoftGame(i.ToString(System.Globalization.CultureInfo.InvariantCulture), "G", SpaceA))])
            .ImportWithTicketAsync(http, Ticket, Now, CancellationToken.None);
        Assert.Equal(300, http.Calls.Count);
    }

    [Theory]
    [InlineData("TotalPlaytime", "120", "Seconds", 2)]
    [InlineData("Playtime", "120.9", "Seconds", 2)]
    [InlineData("Playtime", "120", "Hours", null)]
    [InlineData("Playtime", "-5", "Seconds", null)]
    [InlineData("Playtime", "0", "Seconds", null)]
    [InlineData("Playtime", "99999999999", "Seconds", null)]
    [InlineData("TotalPlaytimePve", "120", "Seconds", null)]
    public void Only_known_believable_totals_count(string name, string value, string unit, int? minutes) =>
        Assert.Equal(minutes, UbisoftAccountProvider.ParseMinutes(Stats((name, value, unit)).Body));

    [Fact]
    public void Parts_are_added_only_without_a_total()
    {
        Assert.Equal(6, UbisoftAccountProvider.ParseMinutes(Stats(("SoloGlobalPlaytime", "60", "Seconds"), ("CoopGlobalPlaytime", "120", "Seconds"), ("PvPGlobalPlaytime", "180", "Seconds")).Body));
        Assert.Equal(1, UbisoftAccountProvider.ParseMinutes(Stats(("SoloGlobalPlaytime", "600", "Seconds"), ("TotalPlaytime", "60", "Seconds")).Body));
        Assert.Throws<InvalidDataException>(() => UbisoftAccountProvider.ParseMinutes("<html>"));
    }

    [Theory]
    [InlineData("POST", Sessions, 200, "application/json; charset=utf-8", Origin, true)]
    [InlineData("GET", Sessions, 200, "application/json", Origin, false)]
    [InlineData("POST", Sessions + "?x=1", 200, "application/json", Origin, false)]
    [InlineData("POST", Sessions + "/x", 200, "application/json", Origin, false)]
    [InlineData("POST", "https://public-ubiservices.ubi.com.evil.example/v3/profiles/sessions", 200, "application/json", Origin, false)]
    [InlineData("POST", Sessions, 401, "application/json", Origin, false)]
    [InlineData("POST", Sessions, 200, "text/html", Origin, false)]
    [InlineData("POST", Sessions, 200, "application/json", "https://www.google.com", false)]
    [InlineData("POST", Sessions, 200, "application/json", "https://www.google.com/recaptcha/enterprise/anchor", false)]
    [InlineData("POST", Sessions, 200, "application/json", "https://other.connect.ubisoft.com", false)]
    [InlineData("POST", Sessions, 200, "application/json", "https://connect.ubisoft.com/login?x=1", true)]
    [InlineData("POST", Sessions, 200, "application/json", null, false)]
    [InlineData("POST", Sessions, 200, "application/json", "about:blank", false)]
    public void Only_the_pages_own_sign_in_answer_is_read(string method, string uri, int status, string type, string? askedBy, bool expected) =>
        Assert.Equal(expected, Provider().IsSignInAnswer(method, uri, status, type, askedBy));

    [Fact]
    public void The_session_needs_all_three_values_in_the_right_shape()
    {
        var p = Provider();
        string Body(string ticket, string session = Session, string user = User) => $$"""{"ticket":"{{ticket}}","sessionId":"{{session}}","userId":"{{user}}","rememberMeTicket":"NEVER-READ"}""";
        Assert.Equal(Ticket, p.ReadTicket(Body("TICKET.abc")));
        Assert.Null(p.ReadTicket("""{"twoFactorAuthenticationTicket":"abc"}""")); // The two-step code is still to come.
        Assert.Null(p.ReadTicket(Body("has space")));
        Assert.Null(p.ReadTicket(Body(new string('a', 4097))));
        Assert.Null(p.ReadTicket(Body("ok", session: "x")));
        Assert.Null(p.ReadTicket(Body("ok", user: "../x")));
        Assert.Null(p.ReadTicket("not json"));
        Assert.DoesNotContain("TICKET", Ticket.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Addresses_stay_on_the_sign_in_page_its_captcha_and_the_statistics()
    {
        var e = AccountEndpoints.Ubisoft;
        Assert.True(e.AllowsNavigation(Provider().SignInUri));
        Assert.False(e.AllowsNavigation(new Uri("https://store.ubisoft.com/")));
        Assert.True(e.AllowsFrame(new Uri("https://www.google.com/recaptcha/enterprise/anchor?k=1")));
        Assert.False(e.AllowsFrame(new Uri("https://www.google.com/search")));
        Assert.False(e.AllowsFrame(new Uri("https://www.google.com.evil.example/recaptcha/")));
        const string stats = "https://public-ubiservices.ubi.com/v1/profiles/" + User + "/statscard?spaceId=" + SpaceA;
        Assert.True(e.AllowsApi(new Uri(stats)));
        Assert.False(e.AllowsApi(new Uri(stats + "&x=1")));
        Assert.False(e.AllowsApi(new Uri("https://public-ubiservices.ubi.com/v1/profiles/" + User)));
        Assert.False(e.AllowsApi(new Uri("https://public-ubiservices.ubi.com/v1/profiles/" + User + "/friends")));
        Assert.Empty(e.PostEndpoints);
        Assert.Equal(64 * 1024, e.MaxBodyBytes);
    }

    [Fact]
    public void The_client_comes_from_its_own_rules_section_and_can_be_switched_off()
    {
        static RulesBundle Rules(string more) => RulesBundle.Parse(System.Text.Encoding.UTF8.GetBytes("""{"format":2,"version":9,"issued":"2026-12-28","xbox":{"games":[],"notGames":[]}""" + more + "}"));
        const string client = ",\"ubisoftClient\":{\"appId\":\"" + App + "\",\"genomeId\":\"" + Page + "\"}";
        Assert.IsType<UbisoftAccountProvider>(AccountProviders.For(SourceId.Ubisoft, Rules(client)));
        Assert.Null(AccountProviders.For(SourceId.Ubisoft, Rules("")));
        Assert.False(Rules(client + ",\"accounts\":{\"off\":[\"ubisoft\"]}").AllowsSignIn(SourceId.Ubisoft));
        Assert.Throws<RulesFormatException>(() => Rules(",\"ubisoftClient\":{\"appId\":\"x\",\"genomeId\":\"" + Page + "\"}"));
        Assert.Throws<RulesFormatException>(() => Rules(client.Replace("\"genomeId\"", "\"url\":\"https://evil.example\",\"genomeId\"", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("root:\n  name: A\n  space_id: BBBBBBBB-0000-4000-8000-000000000001\n", SpaceA)]
    [InlineData("root:\n  nested:\n    space_id: " + SpaceB + "\n", null)]
    [InlineData("other:\n  space_id: " + SpaceB + "\n", null)]
    [InlineData("root:\n  space_id: 00000000-0000-0000-0000-000000000000\n", null)]
    [InlineData("root:\n  space_id: ../x\n", null)]
    public void Space_ids_come_only_from_the_products_own_line(string yaml, string? expected) =>
        Assert.Equal(expected, UbisoftConfigurations.ReadSpaceIds(OwnedGamesTests.UbiConfig((4932, yaml), (635, "root:\n  space_id: " + SpaceB + "\n")), new HashSet<string> { "4932" }).GetValueOrDefault("4932"));

    [Fact]
    public void An_import_never_adds_a_game()
    {
        var local = new SourceResult(new UbisoftSource(), SourceStatus.Ok, SourceProbe.NotInstalled, [new DetectedGame(SourceId.Ubisoft, "4932", "A", null)], null, TimeSpan.Zero, []);
        var merged = AccountMerge.Apply(local, new AccountImport(SourceId.Ubisoft, Now, [new("4932", "A", 121), new("635", "B", 5)]), includeOwned: true);
        Assert.Equal(121, Assert.Single(merged.Games).PlaytimeMinutes);
    }

    /// <summary>What the sign-in page sends holds the password, so no code may read a request's body.</summary>
    [Fact]
    public void No_sign_in_code_reads_what_the_page_sends()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Omnishelf.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var window = File.ReadAllText(Path.Combine(root.FullName, "src", "Omnishelf.App", "Views", "SignInWindow.cs"));
        Assert.Contains("WebResourceResponseReceived", window, StringComparison.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Omnishelf.App"), "*.cs", SearchOption.AllDirectories))
        {
            Assert.False(Regex.IsMatch(File.ReadAllText(file), @"Request\s*\??\.\s*Content|WebResourceRequested|ExecuteScript|AddScriptToExecute"), Path.GetFileName(file));
        }
    }
}
