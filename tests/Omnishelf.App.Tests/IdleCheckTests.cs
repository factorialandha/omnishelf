using Omnishelf.App.Services;
using Xunit;

namespace Omnishelf.App.Tests;

public sealed class IdleCheckTests
{
    [Fact]
    public void Cpu_share_is_cpu_time_over_wall_time_on_all_cores()
    {
        // 0.6 s of CPU in 60 s on 4 cores: 0.25%.
        Assert.Equal(0.25, IdleCheck.CpuPercent(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.6), TimeSpan.FromSeconds(60), 4), 6);
        Assert.Equal(0, IdleCheck.CpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.Zero, 4));
        Assert.Equal(0, IdleCheck.CpuPercent(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60), 4));
    }

    [Fact]
    public void Passes_only_under_both_targets_and_writes_plain_numbers()
    {
        var ok = new IdleCheck.Result(0.4, 120L * 1048576, 90L * 1048576);
        Assert.True(ok.Passes);
        Assert.Equal("cpuPercent=0.400\nworkingSetMB=120.0\nprivateMB=90.0\npass=true\n", ok.Text);
        Assert.False((ok with { CpuPercent = 1.0 }).Passes);
        Assert.False((ok with { WorkingSetBytes = IdleCheck.MaxWorkingSetBytes }).Passes);
    }
}

/// <summary>Idle-check mode must not go online: every HttpClient without its own proxy asks the default one first.</summary>
[Collection("App folders")]
public sealed class IdleCheckOfflineTests
{
    private sealed class NoNetwork : System.Net.IWebProxy
    {
        public int Asked;

        public System.Net.ICredentials? Credentials { get; set; }

        public Uri? GetProxy(Uri destination)
        {
            Interlocked.Increment(ref Asked);
            throw new InvalidOperationException("Idle check went online: " + destination.Host);
        }

        public bool IsBypassed(Uri host)
        {
            Interlocked.Increment(ref Asked);
            return false;
        }
    }

    [Fact]
    public async Task Nothing_goes_online_in_idle_mode()
    {
        var proxy = HttpClient.DefaultProxy;
        var coversOff = ViewModels.LibraryViewModel.CoversOff;
        var rules = ViewModels.LibraryViewModel.CreateRulesFetcher;
        var noNetwork = new NoNetwork();
        HttpClient.DefaultProxy = noNetwork;
        try
        {
            IdleCheck.ConfigureOffline(Path.Combine(Path.GetTempPath(), "idle-unused.txt"));
            Assert.Null(ViewModels.LibraryViewModel.CreateRulesFetcher());

            // A fresh window model in idle mode, with covers and the background lookup switched on: the
            // lookup and stats have no server to talk to, so nothing reaches the network.
            using var vm = new ViewModels.LibraryViewModel();
            vm.DownloadCovers = true;
            await vm.EnsureExploreLookup().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Task.Delay(500, TestContext.Current.CancellationToken);
            Assert.Equal(0, noNetwork.Asked);
        }
        finally
        {
            HttpClient.DefaultProxy = proxy;
            ViewModels.LibraryViewModel.CoversOff = coversOff;
            ViewModels.LibraryViewModel.CreateRulesFetcher = rules;
            IdleCheck.File = null;
        }
    }
}

/// <summary>The idle check's fixed library: only its made-up Steam games, read through the real sources.</summary>
[Collection("App folders")]
public sealed class IdleLibraryHostTests
{
    [Fact]
    public async Task Every_source_sees_only_the_fixed_steam_library()
    {
        var results = await new Core.Detection.DetectionRunner(new IdleLibraryHost(), includeOwned: true)
            .RunAllAsync(Omnishelf.Sources.AllSources.Create(), TestContext.Current.CancellationToken);

        var steam = Assert.Single(results, r => r.Source.Id == Core.Sources.SourceId.Steam);
        Assert.Equal(Core.Detection.SourceStatus.Ok, steam.Status);
        Assert.Equal(IdleLibraryHost.Games, steam.Games.Count);
        Assert.Contains(steam.Games, g => g.Title == "Idle Game 001");
        Assert.All(results.Where(r => r.Source.Id != Core.Sources.SourceId.Steam), r => Assert.Empty(r.Games));
    }

    [Fact]
    public void Idle_mode_moves_the_data_folder_next_to_the_result()
    {
        var root = AppData.Root;
        var host = ViewModels.LibraryViewModel.CreateHost;
        var coversOff = ViewModels.LibraryViewModel.CoversOff;
        var rules = ViewModels.LibraryViewModel.CreateRulesFetcher;
        try
        {
            var file = Path.Combine(Path.GetTempPath(), "idle-check-test", "idle.txt");
            IdleCheck.ConfigureOffline(file);
            Assert.Equal(Path.Combine(Path.GetTempPath(), "idle-check-test", "omnishelf-idle-data"), AppData.Root);
            Assert.IsType<IdleLibraryHost>(ViewModels.LibraryViewModel.CreateHost());
        }
        finally
        {
            AppData.Root = root;
            ViewModels.LibraryViewModel.CreateHost = host;
            ViewModels.LibraryViewModel.CoversOff = coversOff;
            ViewModels.LibraryViewModel.CreateRulesFetcher = rules;
            IdleCheck.File = null;
        }
    }
}
