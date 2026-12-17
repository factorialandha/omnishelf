using Omnishelf.Core.Sources;
using Omnishelf.Sources.Amazon;
using Omnishelf.Sources.BattleNet;
using Omnishelf.Sources.Ea;
using Omnishelf.Sources.Epic;
using Omnishelf.Sources.Gog;
using Omnishelf.Sources.Heroic;
using Omnishelf.Sources.Itch;
using Omnishelf.Sources.Lutris;
using Omnishelf.Sources.Riot;
using Omnishelf.Sources.Rockstar;
using Omnishelf.Sources.Steam;
using Omnishelf.Sources.Ubisoft;
using Omnishelf.Sources.Xbox;

namespace Omnishelf.Sources;

public static class AllSources
{
    /// <param name="rules">The rules bundle in use; the one built into the app when not given.</param>
    public static IReadOnlyList<ISource> Create(Omnishelf.Rules.RulesBundle? rules = null) =>
        Linux ? CreateLinux() : CreateWindows(rules);

    /// <summary>Set once at start by the app when it runs on Linux; the Windows sources otherwise (and in tests).</summary>
    public static bool Linux { get; set; }

    /// <summary>
    /// Linux (feature/linux): Steam (native or Flatpak), and Heroic and Lutris, which install and start
    /// Epic, GOG, Amazon and other stores' games with their own Wine or Proton setup.
    /// </summary>
    public static IReadOnlyList<ISource> CreateLinux() =>
    [
        new SteamSource(),
        new HeroicSource(),
        new LutrisSource(),
    ];

    public static IReadOnlyList<ISource> CreateWindows(Omnishelf.Rules.RulesBundle? rules = null) =>
    [
        new SteamSource(),
        new EpicSource(),
        new GogSource(),
        new UbisoftSource(),
        new XboxSource(rules is null ? null : XboxKnownGames.From(rules)),
        new EaSource(),
        new BattleNetSource(),
        new AmazonSource(),
        new ItchSource(),
        new RiotSource(),
        new RockstarSource(rules?.RockstarTitles),
    ];
}
