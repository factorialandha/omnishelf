namespace Omnishelf.Formats;

/// <summary>One install recorded in Battle.net's <c>product.db</c>.</summary>
/// <param name="Flavor">WoW-style flavor folder (<c>_retail_</c>, <c>_forever_</c>) when the product has one.</param>
/// <param name="Playable">base_product_state.playable, null when absent.</param>
/// <param name="UpdateComplete">base_product_state.update_complete, null when absent.</param>
public sealed record BattleNetInstall(
    string Uid,
    string ProductCode,
    string? InstallPath,
    string? Flavor = null,
    bool? Playable = null,
    bool? UpdateComplete = null)
{
    /// <summary>True only when the agent says the game is playable and fully updated.</summary>
    public bool IsReady => Playable == true && UpdateComplete == true;
}

/// <summary>
/// Reads Battle.net's <c>product.db</c> (a protobuf message). Layout, from the publicly
/// documented schema: Database { repeated ProductInstall product_install = 1; }
/// ProductInstall { string uid = 1; string product_code = 2; UserSettings settings = 3;
/// CachedProductState cached_product_state = 4; } UserSettings { string install_path = 1;
/// string flavor = 13; } CachedProductState { BaseProductState base_product_state = 1; }
/// BaseProductState { bool installed = 1; bool playable = 2; bool update_complete = 3; }.
/// Field numbers checked against a real product.db in Phase 0. Unknown fields are skipped.
/// </summary>
public static class BattleNetProductDb
{
    public const int MaxInstalls = 1_000;

    public static IReadOnlyList<BattleNetInstall> Parse(ReadOnlySpan<byte> data)
    {
        var result = new List<BattleNetInstall>();
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                var install = ParseInstall(r.ReadBytes());
                if (install is not null)
                {
                    result.Add(install);
                    if (result.Count > MaxInstalls)
                    {
                        throw new FormatException("product.db lists too many installs");
                    }
                }
            }
            else
            {
                r.Skip(wire);
            }
        }

        return result;
    }

    private static BattleNetInstall? ParseInstall(ReadOnlySpan<byte> data)
    {
        string? uid = null, code = null, path = null, flavor = null;
        bool? playable = null, updateComplete = null;
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, 2):
                    uid = r.ReadString();
                    break;
                case (2, 2):
                    code = r.ReadString();
                    break;
                case (3, 2):
                    (path, flavor) = ParseSettings(r.ReadBytes());
                    break;
                case (4, 2):
                    (playable, updateComplete) = ParseCachedState(r.ReadBytes());
                    break;
                default:
                    r.Skip(wire);
                    break;
            }
        }

        return uid is null || code is null
            ? null
            : new BattleNetInstall(uid, code, path, string.IsNullOrWhiteSpace(flavor) ? null : flavor, playable, updateComplete);
    }

    private static (string? Path, string? Flavor) ParseSettings(ReadOnlySpan<byte> data)
    {
        string? path = null, flavor = null;
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, 2):
                    path = r.ReadString();
                    break;
                case (13, 2):
                    flavor = r.ReadString();
                    break;
                default:
                    r.Skip(wire);
                    break;
            }
        }

        return (path, flavor);
    }

    private static (bool? Playable, bool? UpdateComplete) ParseCachedState(ReadOnlySpan<byte> data)
    {
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            if (field == 1 && wire == 2)
            {
                return ParseBaseState(r.ReadBytes());
            }

            r.Skip(wire);
        }

        return (null, null);
    }

    private static (bool? Playable, bool? UpdateComplete) ParseBaseState(ReadOnlySpan<byte> data)
    {
        bool? playable = null, updateComplete = null;
        var r = new ProtoReader(data);
        while (r.Next(out var field, out var wire))
        {
            switch (field, wire)
            {
                case (2, 0):
                    playable = r.ReadVarint() != 0;
                    break;
                case (3, 0):
                    updateComplete = r.ReadVarint() != 0;
                    break;
                default:
                    r.Skip(wire);
                    break;
            }
        }

        return (playable, updateComplete);
    }
}
