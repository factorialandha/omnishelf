namespace Omnishelf.Rules;

/// <summary>Ubisoft Connect's public app ID and sign-in page ID, from the signed rules bundle. Both lower-case UUIDs; neither is a secret.</summary>
public sealed record UbisoftClient(string AppId, string GenomeId);
