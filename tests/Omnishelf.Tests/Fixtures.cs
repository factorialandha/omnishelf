using Microsoft.Data.Sqlite;
using Omnishelf.Core.Host;

namespace Omnishelf.Tests;

/// <summary>
/// A synthetic PC with all seven launchers, written by hand from the research report's file
/// descriptions. Phase 0 adds captured fixtures from a real install next to these.
/// It also plants the account and token files sources must never read.
/// </summary>
public static class Fixtures
{
    public const string SteamRoot = @"C:\Program Files (x86)\Steam";
    public const string SteamLib2 = @"D:\SteamLibrary";

    public static readonly string[] CanaryFiles =
    [
        SteamRoot + @"\config\config.vdf",
        SteamRoot + @"\config\loginusers.vdf",
        SteamRoot + @"\ssfn1234567890",
        @"C:\Users\Player\AppData\Local\EpicGamesLauncher\Saved\Config\Windows\GameUserSettings.ini",
        @"C:\Users\Player\AppData\Local\com.epicgames.eglv2\settings\app-settings.json",
        @"C:\ProgramData\EA Desktop\530c11479fe252fc5aabc24935b9776d4900eb3ba58fdc271e0d6229413ad40e\IS",
        @"C:\Users\Player\AppData\Roaming\Battle.net\Battle.net.config",
        @"C:\ProgramData\GOG.com\Galaxy\config.json",
        @"C:\Users\Player\AppData\Local\Amazon Games\Data\Oauth\token.json",
        @"C:\Users\Player\AppData\Roaming\itch\config.json",
        @"C:\Users\Player\AppData\Local\Riot Games\Riot Client\Data\RiotGamesPrivateSettings.yaml",
        @"C:\ProgramData\Riot Games\machine.cfg",
        @"C:\Users\Player\Documents\Rockstar Games\Social Club\Profiles\ABC\profile.dat",
        @"C:\ProgramData\Rockstar Games\Launcher\titles.dat",
    ];

    public static FakeRawHost FullMachine()
    {
        var m = new FakeRawHost();
        m.Drives.Add(@"D:\");
        AddCanaries(m);
        AddSteam(m);
        AddEpic(m);
        AddGog(m);
        AddUbisoft(m);
        AddEa(m);
        AddBattleNet(m);
        AddXbox(m);
        AddAmazon(m);
        AddItch(m);
        AddRiot(m);
        AddRockstar(m);
        return m;
    }

    public static void AddCanaries(FakeRawHost m)
    {
        foreach (var f in CanaryFiles)
        {
            m.File(f, "SECRET-TOKEN");
        }
    }

    public static void AddSteam(FakeRawHost m)
    {
        m.Reg(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath", "c:/program files (x86)/steam");
        m.File(SteamRoot + @"\steam.exe", "MZ");
        m.File(SteamRoot + @"\steamapps\libraryfolders.vdf", """
            "libraryfolders"
            {
                "0"
                {
                    "path"		"C:\\Program Files (x86)\\Steam"
                    "apps" { "570" "123" }
                }
                "1"
                {
                    "path"		"D:\\SteamLibrary"
                }
            }
            """);
        m.File(SteamRoot + @"\steamapps\appmanifest_570.acf", Acf("570", "Dota 2", "dota 2 beta", 4));
        m.File(SteamRoot + @"\steamapps\appmanifest_228980.acf", Acf("228980", "Steamworks Common Redistributables", "Steamworks Shared", 4));
        m.File(SteamRoot + @"\steamapps\appmanifest_400.acf", Acf("400", "Portal (downloading)", "Portal", 1026 & ~4));
        m.File(SteamLib2 + @"\steamapps\appmanifest_620.acf", Acf("620", "Portal 2", "Portal 2", 4));
        m.File(SteamLib2 + @"\steamapps\appmanifest_666.acf", Acf("666", "Escape", @"..\..\..\Windows", 4));
        m.File(SteamLib2 + @"\steamapps\appmanifest_777.acf", "\"AppState\" { \"appid\" ");
        m.File(SteamRoot + @"\userdata\12345\config\localconfig.vdf", """
            "UserLocalConfigStore"
            {
                "Software" { "Valve" { "Steam" { "apps" {
                    "570" { "LastPlayed" "1763700000" "Playtime" "1320" }
                    "620" { "LastPlayed" "1700000000" "Playtime" "99999999999" }
                } } } }
            }
            """);
    }

    public static string Acf(string id, string name, string dir, int flags) => $$"""
        "AppState"
        {
            "appid"		"{{id}}"
            "name"		"{{name}}"
            "StateFlags"		"{{flags}}"
            "installdir"		"{{dir.Replace(@"\", @"\\", StringComparison.Ordinal)}}"
            "SizeOnDisk"		"1000"
        }
        """;

    public static void AddEpic(FakeRawHost m)
    {
        const string dir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
        m.File(dir + @"\A.item", EpicItem("Fortnite", "Fortnite", @"C:\Games\Fortnite", "fn", "4fe75bbc5a674f4f9b356b5c90567da5", "[\"public\",\"games\",\"applications\"]"));
        m.File(dir + @"\B.item", EpicItem("UE_5.4", "Unreal Engine 5.4", @"C:\Epic\UE_5.4", "ue", "item1", "[\"engines\",\"plugins/engine\"]"));
        m.File(dir + @"\C.item", EpicItem("Addon1", "Some add-on", @"C:\Games\Addon", "ns2", "item2", "[\"addons\"]"));
        m.File(dir + @"\D.item", EpicItem("Hostile", "Hostile", @"C:\Games\Hostile", "ns&calc", "item3", "[\"games\"]"));
        m.File(dir + @"\E.item", "{ not json");
        m.File(@"C:\ProgramData\Epic\UnrealEngineLauncher\LauncherInstalled.dat",
            """{"InstallationList":[{"InstallLocation":"C:\\Games\\Fortnite","NamespaceId":"fn","ItemId":"4fe75bbc5a674f4f9b356b5c90567da5","AppName":"Fortnite"}]}""");
    }

    /// <summary>Epic's catalog cache: base64 text of a JSON array, as the launcher writes it.</summary>
    public static void AddEpicCatalog(FakeRawHost m, string base64) =>
        m.File(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Catalog\catcache.bin", base64);

    public static string EpicItem(string app, string name, string path, string ns, string item, string cats) =>
        $$"""{"AppName":"{{app}}","DisplayName":"{{name}}","InstallLocation":"{{path.Replace(@"\", @"\\", StringComparison.Ordinal)}}","CatalogNamespace":"{{ns}}","CatalogItemId":"{{item}}","AppCategories":{{cats}},"bIsIncompleteInstall":false,"MainGameAppName":"{{app}}","InstallSize":42}""";

    public static void AddGog(FakeRawHost m)
    {
        m.Reg(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client", @"C:\Program Files (x86)\GOG Galaxy", RegistryView.Registry32);
        m.File(@"C:\Program Files (x86)\GOG Galaxy\GalaxyClient.exe", "MZ");
        GogGame(m, "1207658924", "The Witcher 3", @"C:\GOG Games\The Witcher 3", rootId: "1207658924", tasks: true);
        GogGame(m, "1640424747", "Witcher 3 DLC", @"C:\GOG Games\The Witcher 3", rootId: "1207658924", tasks: false);
        GogGame(m, "1495134320", "Disco Elysium", @"C:\GOG Games\Disco Elysium", rootId: "1495134320", tasks: true);
    }

    private static void GogGame(FakeRawHost m, string id, string name, string path, string rootId, bool tasks)
    {
        var key = $@"SOFTWARE\GOG.com\Games\{id}";
        m.Reg(RegistryHive.LocalMachine, key, "gameID", id, RegistryView.Registry32);
        m.Reg(RegistryHive.LocalMachine, key, "gameName", name, RegistryView.Registry32);
        m.Reg(RegistryHive.LocalMachine, key, "path", path, RegistryView.Registry32);
        var playTasks = tasks ? """[{"isPrimary":true,"type":"FileTask","path":"bin\\x64\\game.exe","arguments":"-skip \"intro movie\""}]""" : "[]";
        m.File($@"{path}\goggame-{id}.info", $$"""{"gameId":"{{id}}","rootGameId":"{{rootId}}","name":"{{name}}","playTasks":{{playTasks}}}""");
    }

    public static void AddUbisoft(FakeRawHost m)
    {
        const string launcher = @"SOFTWARE\Ubisoft\Launcher";
        m.Reg(RegistryHive.LocalMachine, launcher, "InstallDir", @"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\", RegistryView.Registry32);
        m.File(@"C:\Program Files (x86)\Ubisoft\Ubisoft Game Launcher\upc.exe", "MZ");
        m.Reg(RegistryHive.LocalMachine, launcher + @"\Installs\635", "InstallDir", @"C:/Games/Assassin's Creed Unity/", RegistryView.Registry32);
        m.Reg(RegistryHive.LocalMachine, launcher + @"\Installs\5595", "InstallDir", @"D:/Ubisoft/Far Cry 6/", RegistryView.Registry32);
        m.Reg(RegistryHive.LocalMachine, launcher + @"\Installs\12;calc", "InstallDir", @"C:/Games/Evil/", RegistryView.Registry32);

        // Ubisoft Connect's installed-programs entries carry the real titles (folder names can differ).
        Uninstall(m, "Uplay Install 5595", "Far Cry® 6", "Ubisoft", @"D:\Ubisoft\Far Cry 6", null, RegistryView.Registry32);
        Uninstall(m, "Uplay Install 635", "Bad\u0007Title", "Ubisoft", @"C:\Games\Assassin's Creed Unity", null, RegistryView.Registry32);
        Uninstall(m, "Uplay Install 12;calc", "Evil", "Ubisoft", @"C:\Games\Evil", null, RegistryView.Registry32);
        Uninstall(m, "Uplay Install 777", "Reversed\u202Eexe.txt", "Ubisoft", @"C:\Games\Seven", null, RegistryView.Registry32);
        m.Reg(RegistryHive.LocalMachine, launcher + @"\Installs\777", "InstallDir", @"C:/Games/Seven/", RegistryView.Registry32);
    }

    public static void AddEa(FakeRawHost m)
    {
        const string exeDir = @"C:\Program Files\Electronic Arts\EA Desktop\EA Desktop";
        m.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Electronic Arts\EA Desktop", "ClientPath", exeDir + @"\EADesktop.exe");
        m.File(exeDir + @"\EALauncher.exe", "MZ");
        Uninstall(m, "{EA-APP}", "EA app", "Electronic Arts", @"C:\Program Files\Electronic Arts\EA Desktop", null);
        Uninstall(m, "{EA-PVZ}", "Plants vs. Zombies Garden Warfare 2", "Electronic Arts", @"C:\Program Files\EA Games\PVZ GW2", null);
        m.File(@"C:\Program Files\EA Games\PVZ GW2\__Installer\installerdata.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <DiPManifest version="4.0">
              <contentIDs><contentID>1026023</contentID><contentID>Origin.OFR.50.0001131</contentID></contentIDs>
              <gameTitles><gameTitle locale="en_US">Plants vs. Zombies GW2</gameTitle></gameTitles>
            </DiPManifest>
            """);
        Uninstall(m, "{EA-XXE}", "Hostile EA game", "Electronic Arts", @"C:\Program Files\EA Games\Evil", null);
        m.File(@"C:\Program Files\EA Games\Evil\__Installer\installerdata.xml", """
            <?xml version="1.0"?>
            <!DOCTYPE foo [ <!ENTITY xxe SYSTEM "file:///c:/windows/win.ini"> ]>
            <DiPManifest><contentIDs><contentID>&xxe;</contentID></contentIDs></DiPManifest>
            """);
    }

    public static void AddBattleNet(FakeRawHost m)
    {
        const string bnet = @"C:\Program Files (x86)\Battle.net";
        Uninstall(m, "Battle.net", "Battle.net", "Blizzard Entertainment", bnet, $"\"{bnet}\\Battle.net Launcher.exe\" --uninstall", RegistryView.Registry32);
        m.File(bnet + @"\Battle.net.exe", "MZ");
        Uninstall(m, "Overwatch", "Overwatch", "Blizzard Entertainment", @"C:\Program Files (x86)\Overwatch",
            "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --lang=enUS --uid=prometheus --displayname=\"Overwatch\"", RegistryView.Registry32);
        Uninstall(m, "Mystery", "Mystery game", "Blizzard Entertainment", @"C:\Program Files (x86)\Mystery",
            "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --uid=unknown_product", RegistryView.Registry32);
    }

    public static void AddXbox(FakeRawHost m)
    {
        m.File(@"D:\.GamingRoot", GamingRootBytes("XboxGames"));
        m.Packages.Add(new("Microsoft.HaloInfinite_8wekyb3d8bbwe", "Microsoft.HaloInfinite_1.0_x64__8wekyb3d8bbwe", @"D:\XboxGames\Halo Infinite\Content", "Halo Infinite", ["Game"], false, false, true));
        m.Packages.Add(new("Contoso.GdkGame_abcdefghjkmnp", "Contoso.GdkGame_1.0_x64__abcdefghjkmnp", @"C:\Games\Contoso\Content", "Contoso Game", ["App"], false, false, true));
        m.File(@"C:\Games\Contoso\Content\MicrosoftGame.config", "<Game configVersion=\"0\"/>");
        m.Packages.Add(new("Microsoft.MinecraftUWP_8wekyb3d8bbwe", "Microsoft.MinecraftUWP_1.21_x64__8wekyb3d8bbwe", @"C:\Program Files\WindowsApps\Microsoft.MinecraftUWP_1.21_x64__8wekyb3d8bbwe", "Minecraft", ["App"], false, false, true));
        m.Packages.Add(new("Microsoft.WindowsCalculator_8wekyb3d8bbwe", "Microsoft.WindowsCalculator_11_x64__8wekyb3d8bbwe", @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11_x64__8wekyb3d8bbwe", "Calculator", ["App"], false, false, true));
        m.Packages.Add(new("Microsoft.VCLibs.140.00_8wekyb3d8bbwe", "Microsoft.VCLibs.140.00_14_x64__8wekyb3d8bbwe", @"D:\XboxGames\VCLibs", "VCLibs", [], true, false, true));
        // GDK game as installed on a real PC: the package API reports the WindowsApps junction,
        // while the files sit under the gaming root with their own appxmanifest.xml.
        m.File(@"D:\XboxGames\Forza Horizon 6\Content\appxmanifest.xml",
            "<?xml version=\"1.0\"?><Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Identity Name=\"Microsoft.ForteBaseGame\" Publisher=\"CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US\" Version=\"1.0.0.0\"/></Package>");
        m.Packages.Add(new("Microsoft.ForteBaseGame_8wekyb3d8bbwe", "Microsoft.ForteBaseGame_1.0_x64__8wekyb3d8bbwe", @"C:\Program Files\WindowsApps\Microsoft.ForteBaseGame_1.0_x64__8wekyb3d8bbwe", "Forza Horizon 6", ["Game"], false, false, true));
        // A manifest whose publisher does not match the registered package must not promote it.
        m.File(@"D:\XboxGames\Impostor\Content\appxmanifest.xml",
            "<Package><Identity Name=\"Microsoft.WindowsCalculator\" Publisher=\"CN=Someone Else\"/></Package>");
        m.Packages.Add(new("Sideloaded.Game_abcdefghjkmnp", "Sideloaded.Game_1_x64__abcdefghjkmnp", @"D:\XboxGames\Sideloaded", "Sideloaded", ["App"], false, false, false));
    }

    public static byte[] GamingRootBytes(params string[] folders)
    {
        var body = System.Text.Encoding.Unicode.GetBytes(string.Concat(folders.Select(f => f + "\0")));
        var header = new byte[8];
        "RGBX"u8.CopyTo(header);
        BitConverter.GetBytes((uint)folders.Length).CopyTo(header, 4);
        return [.. header, .. body];
    }

    public static void Uninstall(FakeRawHost m, string key, string name, string publisher, string location, string? uninstall, RegistryView view = RegistryView.Registry64)
    {
        var k = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{key}";
        m.Reg(RegistryHive.LocalMachine, k, "DisplayName", name, view);
        m.Reg(RegistryHive.LocalMachine, k, "Publisher", publisher, view);
        m.Reg(RegistryHive.LocalMachine, k, "InstallLocation", location, view);
        if (uninstall is not null)
        {
            m.Reg(RegistryHive.LocalMachine, k, "UninstallString", uninstall, view);
        }
    }

    public const string AmazonDb = @"C:\Users\Player\AppData\Local\Amazon Games\Data\Games\Sql\GameInstallInfo.sqlite";
    public const string AmazonFallout = "amzn1.adg.product.1a2b3c4d-0000-4000-8000-0a0b0c0d0e0f";

    public static void AddAmazon(FakeRawHost m)
    {
        m.File(@"C:\Users\Player\AppData\Local\Amazon Games\App\Amazon Games.exe", "MZ");
        m.File(AmazonDb, AmazonDatabase());
    }

    public static byte[] AmazonDatabase(string? extraSql = null) => SqliteBytes($$"""
        CREATE TABLE DbSet (Id TEXT PRIMARY KEY, InstallDirectory TEXT, Installed INTEGER, ProductTitle TEXT, ProductAsin TEXT);
        INSERT INTO DbSet VALUES ('{{AmazonFallout}}', 'C:\Amazon Games\Library\Fallout 3', 1, 'Fallout 3: Game of the Year Edition', 'B0');
        INSERT INTO DbSet VALUES ('amzn1.adg.product.99999999-0000-4000-8000-000000000000', 'C:\Amazon Games\Library\Gone', 0, 'Uninstalled game', 'B1');
        INSERT INTO DbSet VALUES ('../../evil', 'C:\Amazon Games\Library\Evil', 1, 'Evil', 'B2');
        {{extraSql}}
        """);

    public const string ItchDb = @"C:\Users\Player\AppData\Roaming\itch\db\butler.db";

    public static void AddItch(FakeRawHost m)
    {
        m.File(@"C:\Users\Player\AppData\Local\itch\itch.exe", "MZ");
        m.File(ItchDb, ItchDatabase());
    }

    public static byte[] ItchDatabase() => SqliteBytes("""
        CREATE TABLE profiles (id INTEGER PRIMARY KEY, api_key TEXT);
        INSERT INTO profiles VALUES (1, 'SECRET-TOKEN');
        CREATE TABLE install_locations (id TEXT PRIMARY KEY, path TEXT);
        INSERT INTO install_locations VALUES ('loc1', 'C:\Users\Player\AppData\Roaming\itch\apps');
        CREATE TABLE games (id INTEGER PRIMARY KEY, title TEXT, classification TEXT);
        INSERT INTO games VALUES (1001, 'Celeste Classic', 'game'), (1002, 'Pixel Tool', 'tool'), (1003, 'Escape Attempt', 'game'), (1004, 'Linux Only', 'game'), (1005, 'Elsewhere', 'game');
        CREATE TABLE caves (id TEXT PRIMARY KEY, game_id INTEGER, install_location_id TEXT, install_folder_name TEXT, custom_install_folder TEXT, verdict TEXT);
        INSERT INTO caves VALUES ('c1', 1001, 'loc1', 'celeste-classic', NULL, '{"basePath":"X:\\ignored","candidates":[{"path":"readme.txt","flavor":"windows"},{"path":"bin/Celeste.exe","flavor":"windows","arch":"amd64"}]}');
        INSERT INTO caves VALUES ('c2', 1002, 'loc1', 'pixel-tool', NULL, '{"candidates":[{"path":"tool.exe","flavor":"windows"}]}');
        INSERT INTO caves VALUES ('c3', 1003, 'loc1', 'escape', NULL, '{"candidates":[{"path":"../../../Windows/System32/calc.exe","flavor":"windows"}]}');
        INSERT INTO caves VALUES ('c4', 1004, 'loc1', 'linux-only', NULL, '{"candidates":[{"path":"game.x86_64","flavor":"linux"}]}');
        INSERT INTO caves VALUES ('c5', 1005, NULL, NULL, 'D:\Games\Elsewhere', '{"candidates":[{"path":"Elsewhere.exe","flavor":"windows"}]}');
        INSERT INTO caves VALUES ('c6', 1001, 'loc1', 'celeste-classic-2', NULL, '{"candidates":[{"path":"Other.exe","flavor":"windows"}]}');
        """);

    public static void AddRiot(FakeRawHost m)
    {
        const string root = @"C:\ProgramData\Riot Games";
        m.File(root + @"\RiotClientInstalls.json", """{"associated_client":{"C:/Riot Games/VALORANT/live/":"C:/Riot Games/Riot Client/RiotClientServices.exe"},"rc_default":"C:/Riot Games/Riot Client/RiotClientServices.exe","rc_live":"C:/Riot Games/Riot Client/RiotClientServices.exe"}""");
        m.File(@"C:\Riot Games\Riot Client\RiotClientServices.exe", "MZ");
        m.File(root + @"\Metadata\valorant.live\valorant.live.product_settings.yaml", "product_install_full_path: \"C:/Riot Games/VALORANT/live\"\nproduct_install_root: \"C:/Riot Games\"\nshould_repair: false\n");
        m.File(root + @"\Metadata\league_of_legends.live\league_of_legends.live.product_settings.yaml", "product_install_full_path: 'D:/Riot Games/League of Legends'\r\n");
        m.File(root + @"\Metadata\riot_client.live\riot_client.live.product_settings.yaml", "product_install_full_path: \"C:/Riot Games/Riot Client\"\n");
        m.File(root + @"\Metadata\Evil;calc\Evil;calc.product_settings.yaml", "product_install_full_path: \"C:/Evil\"\n");
        m.File(root + @"\Metadata\newgame.pbe\newgame.pbe.product_settings.yaml", "product_install_full_path: \"C:/Riot Games/New Game (PBE)\"\n");
    }

    public const string RockstarLauncher = @"C:\Program Files\Rockstar Games\Launcher";

    public static void AddRockstar(FakeRawHost m)
    {
        // As on a real PC: the launcher's own entry names a title, "launcher".
        Uninstall(m, "Rockstar Games Launcher", "Rockstar Games Launcher", "Rockstar Games", RockstarLauncher, $"\"{RockstarLauncher}\\uninstall.exe\" -uninstall=launcher", RegistryView.Registry32);
        Uninstall(m, "Rockstar Games Social Club", "Rockstar Games Social Club", "Rockstar Games", @"C:\Program Files\Rockstar Games\Social Club",
            $"\"{RockstarLauncher}\\uninstall.exe\" -uninstall=socialclub", RegistryView.Registry32);
        m.File(RockstarLauncher + @"\Launcher.exe", "MZ");

        // Found by its installed-programs entry.
        Uninstall(m, "{RDR2}", "Red Dead Redemption 2", "Rockstar Games", @"E:\Games\Red Dead Redemption 2",
            $"\"{RockstarLauncher}\\Launcher.exe\" -enableFullMode -uninstall=rdr2", RegistryView.Registry32);
        m.File(@"E:\Games\Red Dead Redemption 2\RDR2.exe", "MZ");

        // A leftover entry whose exe is gone.
        Uninstall(m, "{LAN}", "L.A. Noire", "Rockstar Games", @"E:\Games\LA Noire",
            $"\"{RockstarLauncher}\\Launcher.exe\" -enableFullMode -uninstall=lanoire", RegistryView.Registry32);

        // A title the rules don't know yet still shows, with its own name.
        Uninstall(m, "{NEW}", "Brand New Rockstar Game", "Rockstar Games", @"E:\Games\New",
            $"\"{RockstarLauncher}\\Launcher.exe\" -enableFullMode -uninstall=newtitle", RegistryView.Registry32);

        // Found through the Rockstar Games registry key the rules map it to.
        m.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Rockstar Games\Grand Theft Auto V", "InstallFolder", @"D:\Games\GTAV", RegistryView.Registry32);
        m.File(@"D:\Games\GTAV\PlayGTAV.exe", "MZ");

        // As on a real PC: a key with no InstallFolder (not installed).
        m.Reg(RegistryHive.LocalMachine, @"SOFTWARE\Rockstar Games\GTA V Enhanced", "Language", "en-US", RegistryView.Registry32);
    }

    /// <summary>A real SQLite file built from <paramref name="sql"/>, returned as bytes.</summary>
    public static byte[] SqliteBytes(string sql)
    {
        var path = Path.Combine(Path.GetTempPath(), $"fixture-{Guid.NewGuid():N}.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }

            return System.IO.File.ReadAllBytes(path);
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
