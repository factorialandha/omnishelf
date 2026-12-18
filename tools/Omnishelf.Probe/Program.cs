using System.Text.Json;
using System.Text.Json.Nodes;
using Omnishelf.App.Services;
using Omnishelf.Core.Detection;
using Omnishelf.Core.Host;
using Omnishelf.Core.Launch;
using Omnishelf.Platform.Windows;
using Omnishelf.Sources;

// Phase 0 probe. Usage:
//   omnishelf-probe                         list every source and game, with launch plans
//   omnishelf-probe --json report.json      also write the report as JSON (paths under your profile are shortened)
//   omnishelf-probe --launch steam 570      launch one game through the validator
//   omnishelf-probe --capture fixtures\     copy the files the sources read, for test fixtures (review before sharing)
//   omnishelf-probe --check-update-package a.nupkg [b.nupkg ...]
//                                           run the app's update check (real signatures) on built packages; CI
var argsList = args.ToList();
if (argsList.Count > 0 && argsList[0] == "--check-update-package")
{
    return CheckUpdatePackages(argsList.Skip(1).ToList());
}

string? Arg(string name)
{
    var i = argsList.IndexOf(name);
    return i >= 0 && i + 1 < argsList.Count ? argsList[i + 1] : null;
}

var machine = WindowsPlatform.CreateHost();
var sources = AllSources.Create();
var results = await new DetectionRunner(machine).RunAllAsync(sources);
var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
string Short(string? path) => path is null ? "" :
    path.StartsWith(profile, StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%" + path[profile.Length..] : path;

if (argsList.Contains("--launch"))
{
    var i = argsList.IndexOf("--launch");
    if (i + 2 >= argsList.Count)
    {
        Console.Error.WriteLine("Usage: --launch <source> <id>");
        return 2;
    }

    var sourceId = argsList[i + 1];
    var gameId = argsList[i + 2];
    var r = results.FirstOrDefault(x => x.Source.Id.Value == sourceId);
    var game = r?.Games.FirstOrDefault(g => g.ExternalId == gameId);
    if (r is null || game is null)
    {
        Console.Error.WriteLine($"No {sourceId} game with ID {gameId}.");
        return 1;
    }

    var plan = r.Source.PlanLaunch(game, r.Probe);
    var verdict = LaunchPlanValidator.Validate(plan, game, r.Probe);
    Console.WriteLine($"Plan: {plan}");
    if (!verdict.Allowed)
    {
        Console.WriteLine($"Rejected: {verdict.Reason}");
        return 1;
    }

    var confirmed = false;
    if (verdict.NeedsConfirmation)
    {
        Console.Write($"Run {plan}? [y/N] ");
        confirmed = string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase);
        if (!confirmed)
        {
            return 1;
        }
    }

    await WindowsPlatform.CreateLauncher().LaunchAsync(plan, game, r.Probe, confirmed);
    Console.WriteLine("Started.");
    return 0;
}

var report = new JsonArray();
foreach (var r in results)
{
    Console.WriteLine();
    Console.WriteLine($"== {r.Source.DisplayName}: {r.Status} in {r.Elapsed.TotalMilliseconds:0} ms, {r.Games.Count} games{(r.Rejected > 0 ? $", {r.Rejected} rejected" : "")}");
    if (r.Error is not null)
    {
        Console.WriteLine($"   error: {r.Error}");
    }

    if (r.Probe.Installed)
    {
        Console.WriteLine($"   launcher: {Short(r.Probe.LauncherExe ?? r.Probe.InstallRoot)}");
    }

    var games = new JsonArray();
    foreach (var g in r.Games)
    {
        var plan = r.Source.PlanLaunch(g, r.Probe);
        var verdict = LaunchPlanValidator.Validate(plan, g, r.Probe);
        var mark = verdict.Allowed ? (verdict.NeedsConfirmation ? "confirm" : "ok") : $"REJECTED ({verdict.Reason})";
        Console.WriteLine($"   - {g.Title} [{g.ExternalId}] {Short(g.InstallPath)}");
        Console.WriteLine($"       launch: {plan} -> {mark}");
        games.Add(new JsonObject
        {
            ["id"] = g.ExternalId,
            ["title"] = g.Title,
            ["installPath"] = Short(g.InstallPath),
            ["lastPlayed"] = g.LastPlayed?.ToString("O"),
            ["launch"] = plan.ToString(),
            ["verdict"] = mark,
        });
    }

    report.Add(new JsonObject
    {
        ["source"] = r.Source.Id.Value,
        ["status"] = r.Status.ToString(),
        ["error"] = r.Error,
        ["elapsedMs"] = (int)r.Elapsed.TotalMilliseconds,
        ["launcher"] = Short(r.Probe.LauncherExe ?? r.Probe.InstallRoot),
        ["rejected"] = r.Rejected,
        ["games"] = games,
        ["reads"] = new JsonArray([.. r.AccessLog.Select(a => (JsonNode)Short(a))]),
    });
}

if (Arg("--json") is { } jsonPath)
{
    await File.WriteAllTextAsync(jsonPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"\nReport written to {jsonPath}");
}

if (Arg("--capture") is { } captureDir)
{
    // Copies only files a source was allowed to read (its access log), plus the registry values it read.
    var registry = new JsonArray();
    foreach (var r in results)
    {
        foreach (var entry in r.AccessLog)
        {
            if (entry.StartsWith("read:", StringComparison.Ordinal))
            {
                var path = entry[5..];
                var target = Path.Combine(captureDir, r.Source.Id.Value, path.Replace(":", "", StringComparison.Ordinal));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, machine.ReadAllBytes(path, 64L * 1024 * 1024, final => WinPath.Canonicalize(final) is { } f && !DenyList.IsDenied(f)));
            }
            else if (entry.StartsWith("reg:", StringComparison.Ordinal))
            {
                registry.Add($"{r.Source.Id.Value}: {Short(entry[4..])}");
            }
        }
    }

    await File.WriteAllTextAsync(Path.Combine(captureDir, "registry-reads.json"), registry.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"\nCaptured files under {captureDir}. Review them before sharing: Steam's localconfig.vdf holds per-account settings.");
}

return results.Any(r => r.Status is SourceStatus.Failed or SourceStatus.TimedOut) ? 1 : 0;

// Exactly what an installed copy runs on a downloaded update (the version comes from the package's nuspec),
// so a package users would refuse fails the release job instead.
static int CheckUpdatePackages(List<string> packages)
{
    if (packages.Count == 0)
    {
        Console.Error.WriteLine("Usage: --check-update-package <package.nupkg> [...]");
        return 2;
    }

    var failed = 0;
    foreach (var package in packages)
    {
        var staging = Path.Combine(Path.GetTempPath(), "omnishelf-pkgcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            var problems = UpdatePackageCheck.Check(package, staging, file =>
            {
                using var cert = Authenticode.ValidSigner(file);
                return cert is null ? null : SignerFacts.From(cert);
            });
            foreach (var problem in problems)
            {
                Console.WriteLine($"::error::{Path.GetFileName(package)}: {problem}");
            }

            failed += problems.Count;
            Console.WriteLine($"{Path.GetFileName(package)}: {(problems.Count == 0 ? "passed" : $"{problems.Count} problem(s)")}");
        }
        catch (InvalidDataException ex)
        {
            Console.WriteLine($"::error::{Path.GetFileName(package)}: {ex.Message}");
            failed++;
        }
        finally
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    return failed == 0 ? 0 : 1;
}
