using Omnishelf.Core.Host;

namespace Omnishelf.Core.Launch;

/// <summary>
/// What the user agrees to when they confirm a direct run: the canonical executable and its exact
/// arguments. A launch counts as confirmed only when a freshly made plan has the same key, so a
/// rescan or an edited game file between the prompt and the click can't swap in another file.
/// </summary>
public static class ConfirmedRun
{
    // Arguments that reach here passed the validator, which refuses control characters, so this can't appear in them.
    private const char Separator = '\u001f';

    /// <summary>The key for this plan, or null when its executable path isn't canonical.</summary>
    public static string? Key(LaunchPlan.GameExe plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (WinPath.Canonicalize(plan.ExePath) is not { } exe || plan.Args.Any(a => a.Contains(Separator, StringComparison.Ordinal)))
        {
            return null;
        }

        // Windows paths are case-insensitive; arguments are compared exactly.
        return string.Join(Separator, [exe.ToUpperInvariant(), .. plan.Args]);
    }

    /// <summary>Whether <paramref name="plan"/> is exactly what was agreed to.</summary>
    public static bool Matches(LaunchPlan.GameExe plan, string? agreedKey) =>
        agreedKey is not null && Key(plan) is { } key && string.Equals(key, agreedKey, StringComparison.Ordinal);
}
