namespace Omnishelf.Core.Sources;

/// <summary>Stable identifier of a game source (a launcher or store).</summary>
public readonly record struct SourceId(string Value)
{
    public static readonly SourceId Steam = new("steam");
    public static readonly SourceId Epic = new("epic");
    public static readonly SourceId Gog = new("gog");
    public static readonly SourceId Ubisoft = new("ubisoft");
    public static readonly SourceId Xbox = new("xbox");
    public static readonly SourceId Ea = new("ea");
    public static readonly SourceId BattleNet = new("battlenet");
    public static readonly SourceId Amazon = new("amazon");
    public static readonly SourceId Itch = new("itch");
    public static readonly SourceId Riot = new("riot");
    public static readonly SourceId Rockstar = new("rockstar");

    /// <summary>Linux: games installed through Heroic (Epic, GOG and Amazon games, and games added to Heroic).</summary>
    public static readonly SourceId Heroic = new("heroic");

    /// <summary>Linux: games installed through Lutris (Wine, Proton and native games, including other stores' clients).</summary>
    public static readonly SourceId Lutris = new("lutris");

    /// <summary>Games the user added by picking an .exe ("Added by you").</summary>
    public static readonly SourceId Manual = new("manual");

    public override string ToString() => Value;
}
