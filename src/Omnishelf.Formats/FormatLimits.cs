namespace Omnishelf.Formats;

/// <summary>Caps that keep a hostile launcher file from exhausting memory or the stack (threat T2).</summary>
public static class FormatLimits
{
    public const int MaxDepth = 32;
    public const int MaxNodes = 200_000;
    public const int MaxStringLength = 64 * 1024;
}

/// <summary>
/// A launcher file could not be parsed. Carries no file contents, only a position. Sources may show
/// the message in the detection report, so messages must be constant text plus numbers, never file
/// content or paths.
/// </summary>
public sealed class FormatException(string message) : Exception(message);
