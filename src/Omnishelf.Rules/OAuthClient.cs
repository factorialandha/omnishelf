namespace Omnishelf.Rules;

/// <summary>A store launcher's public OAuth client (ID and secret), from the signed rules bundle.</summary>
public sealed record OAuthClient(string ClientId, string ClientSecret)
{
    public static bool IsHex32(string value) =>
        value.Length == 32 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>Never print the secret.</summary>
    public override string ToString() => $"OAuthClient {{ ClientId = {ClientId} }}";
}
