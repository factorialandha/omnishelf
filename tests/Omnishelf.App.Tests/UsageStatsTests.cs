using System.Net;
using System.Runtime.InteropServices;
using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class UsageStatsTests
{
    private static readonly string[] AllLaunchers = ["steam", "epic", "gog", "ubisoft", "xbox", "ea", "battlenet", "amazon", "itch", "riot", "rockstar"];

    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1-9")]
    [InlineData(9, "1-9")]
    [InlineData(27, "10-49")]
    [InlineData(199, "50-199")]
    [InlineData(5000, "200+")]
    public void Counts_are_sent_as_ranges(int n, string bucket) => Assert.Equal(bucket, UsageStats.Bucket(n));

    [Fact]
    public void The_summary_has_the_fixed_shape_the_proxy_accepts()
    {
        var json = UsageStats.Build(new Version(0, 1, 1700, 5), new Version(10, 0, 22631, 4460), Architecture.Arm64,
            [("steam", 27), ("gog", 1)], ["tray", "owned", "something-else"]);
        Assert.Equal("{\n  \"v\": 1,\n  \"app\": \"0.1.1700\",\n  \"os\": \"10.0.22631\",\n  \"arch\": \"arm64\",\n  \"launchers\": {\n    \"gog\": \"1-9\",\n    \"steam\": \"10-49\"\n  },\n  \"on\": [\n    \"owned\",\n    \"tray\"\n  ],\n  \"failures\": {},\n  \"crashes\": []\n}", json);
    }

    [Fact]
    public void The_largest_summary_stays_under_the_proxys_8_KB_cap()
    {
        var all = AllLaunchers.Select(s => (s, 500));
        var failures = AllLaunchers.Append("manual")
            .SelectMany(s => UsageStats.FailureKinds.Select(k => UsageStats.FailureKey(k, s)))
            .ToDictionary(k => k, _ => 500);
        var name = new string('A', 160);
        var crashes = Enumerable.Range(0, 9).Select(i => new UsageStats.Crash(name, name, 500)).ToList();
        var json = UsageStats.Build(new Version(9999, 9999, 999999), new Version(10, 0, 99999), Architecture.Arm64, all, UsageStats.Features, failures, crashes);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(json) < 6000, json.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("\"n\": 99", json, StringComparison.Ordinal);
        Assert.Equal(UsageStats.MaxCrashes, json.Split("\"type\"").Length - 1);
        Assert.Equal(UsageStats.MaxFailureKinds, json.Split(": 99").Length - 1 - UsageStats.MaxCrashes);
    }

    [Fact]
    public void Failure_counts_round_trip_and_unknown_keys_are_dropped()
    {
        var parsed = UsageStats.ParseFailures("scan:steam:timeout=3;launch:manual:error=1;launch:steam:C:\\x=4;scan:nope:failed=2;install:epic:error=500;junk");
        Assert.Equal(3, parsed["scan:steam:timeout"]);
        Assert.Equal(1, parsed["launch:manual:error"]);
        Assert.Equal(99, parsed["install:epic:error"]);
        Assert.Equal(3, parsed.Count);
        Assert.Equal("install:epic:error=99;launch:manual:error=1;scan:steam:timeout=3", UsageStats.FormatFailures(parsed));
        Assert.Equal("scan:gog:timeout", UsageStats.FailureKey("scan:timeout", "gog"));
    }

    [Fact]
    public void A_crash_is_noted_as_its_type_and_method_only_and_only_when_on()
    {
        var file = Path.Combine(Path.GetTempPath(), $"omnishelf-crash-{Guid.NewGuid():N}.txt");
        try
        {
            Exception thrown;
            try
            {
                Thrower.Fail(@"C:\Users\Robin\secret.txt");
                return;
            }
            catch (InvalidOperationException ex)
            {
                thrown = ex;
            }

            UsageStats.RecordCrash(file, thrown, enabled: false);
            Assert.False(File.Exists(file));

            UsageStats.RecordCrash(file, thrown, enabled: true);
            UsageStats.RecordCrash(file, thrown, enabled: true);
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Robin", text, StringComparison.Ordinal);

            var crash = Assert.Single(UsageStats.ReadCrashes(file));
            Assert.Equal("System.InvalidOperationException", crash.Type);
            Assert.Equal("Omnishelf.App.Tests.UsageStatsTests.Thrower.Fail", crash.At);
            Assert.Equal(2, crash.Count);

            File.AppendAllText(file, "C:\\Users\\x\tbad\n");
            Assert.Single(UsageStats.ReadCrashes(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static class Thrower
    {
        public static void Fail(string path) => throw new InvalidOperationException($"Couldn't read {path}");
    }

    [Fact]
    public void Due_once_a_week_and_after_a_clock_change()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(UsageStats.Due(null, now));
        Assert.False(UsageStats.Due(now.AddDays(-6), now));
        Assert.True(UsageStats.Due(now.AddDays(-7), now));
        Assert.True(UsageStats.Due(now.AddDays(3), now));
    }

    [Fact]
    public async Task Sends_json_to_the_stats_route_and_never_throws()
    {
        var handler = new Recorder(HttpStatusCode.NoContent);
        using var http = new HttpClient(handler);
        Assert.True(await UsageStats.SendAsync(http, new Uri("https://proxy.test/"), "{}", CancellationToken.None));
        Assert.Equal("https://proxy.test/v1/stats", handler.Url);
        Assert.Equal("application/json", handler.Type);

        using var failing = new HttpClient(new Recorder(null));
        Assert.False(await UsageStats.SendAsync(failing, new Uri("https://proxy.test/"), "{}", CancellationToken.None));
    }

    private sealed class Recorder(HttpStatusCode? status) : HttpMessageHandler
    {
        public string? Url { get; private set; }

        public string? Type { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Url = request.RequestUri?.AbsoluteUri;
            Type = request.Content?.Headers.ContentType?.MediaType;
            return status is { } s ? Task.FromResult(new HttpResponseMessage(s)) : throw new HttpRequestException("offline");
        }
    }

    [Fact]
    public void Rules_are_checked_daily_then_less_often_after_failures()
    {
        var now = DateTimeOffset.UtcNow;
        var jitter = TimeSpan.FromMinutes(30);
        Assert.True(ViewModels.LibraryViewModel.RulesCheckDue(null, 0, now, jitter));
        Assert.False(ViewModels.LibraryViewModel.RulesCheckDue(now.AddHours(-23), 0, now, jitter));
        Assert.True(ViewModels.LibraryViewModel.RulesCheckDue(now.AddHours(-25), 0, now, jitter));
        Assert.False(ViewModels.LibraryViewModel.RulesCheckDue(now.AddDays(-3), 2, now, jitter));
        Assert.True(ViewModels.LibraryViewModel.RulesCheckDue(now.AddDays(-5), 2, now, jitter));
        Assert.False(ViewModels.LibraryViewModel.RulesCheckDue(now.AddDays(-6), 9, now, jitter));
        Assert.True(ViewModels.LibraryViewModel.RulesCheckDue(now.AddDays(-8), 9, now, jitter));
        Assert.True(ViewModels.LibraryViewModel.RulesCheckDue(now.AddDays(2), 0, now, jitter));
    }
}
