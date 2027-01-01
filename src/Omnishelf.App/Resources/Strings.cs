using System.Globalization;
using System.Resources;

namespace Omnishelf.App.Resources;

/// <summary>
/// All user-facing text, from Strings.resx (one file, ready for translation). XAML uses
/// <c>{x:Static r:Strings.Name}</c>; code uses <c>Strings.Name</c> or <c>Strings.Format(Strings.Name, …)</c>.
/// </summary>
public static class Strings
{
    private static readonly ResourceManager Manager = new("Omnishelf.App.Resources.Strings", typeof(Strings).Assembly);

    /// <summary>The text for <paramref name="name"/> in the current UI language; the name itself if it is missing, so a gap shows rather than crashing.</summary>
    public static string Get(string name) => Manager.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    /// <summary>Fills {0}, {1}… in the current culture.</summary>
    public static string Format(string text, params object?[] args) => string.Format(CultureInfo.CurrentCulture, text, args);

    /// <summary>A</summary>
    public static string A => Get(nameof(A));

    /// <summary>About</summary>
    public static string About => Get(nameof(About));

    /// <summary>ABOUT</summary>
    public static string AboutCaps => Get(nameof(AboutCaps));

    /// <summary>A controller on USB or an Xbox Wireless Adapter can wake the PC when "Allow this device…</summary>
    public static string AControllerOnUSBOrAnXbox => Get(nameof(AControllerOnUSBOrAnXbox));

    /// <summary>Add a game…</summary>
    public static string AddAGame => Get(nameof(AddAGame));

    /// <summary>+  Add a game…</summary>
    public static string AddAGameButton => Get(nameof(AddAGameButton));

    /// <summary>Add any game by picking its .exe</summary>
    public static string AddAnyGameByPickingItsExe => Get(nameof(AddAnyGameByPickingItsExe));

    /// <summary>Added</summary>
    public static string Added => Get(nameof(Added));

    /// <summary>Added by you</summary>
    public static string AddedByYou => Get(nameof(AddedByYou));

    /// <summary>Added {0}. It asks once before its first start.</summary>
    public static string AddedXItAsksOnceBeforeIts => Get(nameof(AddedXItAsksOnceBeforeIts));

    /// <summary>Adding games needs the library file, which couldn't be opened.</summary>
    public static string AddingGamesNeedsTheLibraryFileWhich => Get(nameof(AddingGamesNeedsTheLibraryFileWhich));

    /// <summary>Add to favourites</summary>
    public static string AddToFavourites => Get(nameof(AddToFavourites));

    /// <summary>All</summary>
    public static string All => Get(nameof(All));

    /// <summary>All games</summary>
    public static string AllGames => Get(nameof(AllGames));

    /// <summary>All games · {0}</summary>
    public static string AllGamesX => Get(nameof(AllGamesX));

    /// <summary>Also added by you</summary>
    public static string AlsoAddedByYou => Get(nameof(AlsoAddedByYou));

    /// <summary>Also install beta versions: newer features a few days before everyone else, signed like…</summary>
    public static string AlsoInstallBetaVersionsNewerFeaturesA => Get(nameof(AlsoInstallBetaVersionsNewerFeaturesA));

    /// <summary>Also in {0}</summary>
    public static string AlsoInX => Get(nameof(AlsoInX));

    /// <summary>Also in {0}, and added by you</summary>
    public static string AlsoInXAndAddedByYou => Get(nameof(AlsoInXAndAddedByYou));


    /// <summary>A small signed file from Omnishelf's GitHub releases, checked daily, that carries nothi…</summary>
    public static string ASmallSignedFileFromOmnishelfsGitHub => Get(nameof(ASmallSignedFileFromOmnishelfsGitHub));

    /// <summary>B</summary>
    public static string B => Get(nameof(B));

    /// <summary>BACK</summary>
    public static string BACK => Get(nameof(BACK));

    /// <summary>Back to the library</summary>
    public static string BackToTheLibrary => Get(nameof(BackToTheLibrary));

    /// <summary>Back to the library (Esc)</summary>
    public static string BackToTheLibraryEsc => Get(nameof(BackToTheLibraryEsc));


    /// <summary>Beta updates</summary>
    public static string BetaUpdates => Get(nameof(BetaUpdates));

    /// <summary>Cancel</summary>
    public static string Cancel => Get(nameof(Cancel));

    /// <summary>Check for updates</summary>
    public static string CheckForUpdates => Get(nameof(CheckForUpdates));

    /// <summary>Checking for updates…</summary>
    public static string CheckingForUpdates => Get(nameof(CheckingForUpdates));

    /// <summary>Checks automatically every few hours.</summary>
    public static string ChecksAutomaticallyEveryFewHours => Get(nameof(ChecksAutomaticallyEveryFewHours));

    /// <summary>Choose an image…</summary>
    public static string ChooseAnImageButton => Get(nameof(ChooseAnImageButton));

    /// <summary>Choose an image</summary>
    public static string ChooseAnImageTitle => Get(nameof(ChooseAnImageTitle));

    /// <summary>Choose how games are ordered</summary>
    public static string ChooseHowGamesAreOrdered => Get(nameof(ChooseHowGamesAreOrdered));

    /// <summary>Close</summary>
    public static string Close => Get(nameof(Close));

    /// <summary>Continue</summary>
    public static string Continue => Get(nameof(Continue));

    /// <summary>Continue · {0}</summary>
    public static string ContinueX => Get(nameof(ContinueX));

    /// <summary>Can't read your games that aren't installed.</summary>
    public static string CantReadNotInstalled => Get(nameof(CantReadNotInstalled));

    /// <summary>Can't read your games that aren't installed. Showing the list from {0:d MMMM yyyy}.</summary>
    public static string CantReadNotInstalledShowingListFromX => Get(nameof(CantReadNotInstalledShowingListFromX));

    /// <summary>Could not read</summary>
    public static string CouldNotRead => Get(nameof(CouldNotRead));

    /// <summary>Couldn't add {0}: the library file is busy or read-only. Try again in a moment.</summary>
    public static string CouldntAddXTheLibraryFileIs => Get(nameof(CouldntAddXTheLibraryFileIs));

    /// <summary>Couldn't check for updates. Tried {0}.</summary>
    public static string CouldntCheckForUpdatesTriedX => Get(nameof(CouldntCheckForUpdatesTriedX));

    /// <summary>Couldn't hide {0}: the library file is busy or read-only. Try again in a moment.</summary>
    public static string CouldntHideX => Get(nameof(CouldntHideX));

    /// <summary>Couldn't import: the library file is busy or read-only. Try again in a moment.</summary>
    public static string CouldntImportTheLibraryFileIsBusy => Get(nameof(CouldntImportTheLibraryFileIsBusy));

    /// <summary>Couldn't read the file.</summary>
    public static string CouldntReadTheFile => Get(nameof(CouldntReadTheFile));

    /// <summary>Couldn't remember your choice for {0}; Omnishelf will ask again next time.</summary>
    public static string CouldntRememberYourChoiceForXOmnishelf => Get(nameof(CouldntRememberYourChoiceForXOmnishelf));

    /// <summary>Couldn't remove {0}: the library file is busy or read-only. Try again in a moment.</summary>
    public static string CouldntRemoveXTheLibraryFileIs => Get(nameof(CouldntRemoveXTheLibraryFileIs));

    /// <summary>Couldn't save playtime for {0}: the library file is busy or read-only.</summary>
    public static string CouldntSavePlaytimeForXTheLibrary => Get(nameof(CouldntSavePlaytimeForXTheLibrary));

    /// <summary>Couldn't save the setting: the library file is busy or read-only.</summary>
    public static string CouldntSaveTheSettingTheLibraryFile => Get(nameof(CouldntSaveTheSettingTheLibraryFile));

    /// <summary>Couldn't save your changes to {0}: the library file is busy or read-only. Try again in …</summary>
    public static string CouldntSaveYourChangesToXThe => Get(nameof(CouldntSaveYourChangesToXThe));

    /// <summary>Couldn't unhide {0}: the library file is busy or read-only. Try again in a moment.</summary>
    public static string CouldntUnhideX => Get(nameof(CouldntUnhideX));

    /// <summary>Couldn't update favourites for {0}: the library file is busy or read-only. Try again in…</summary>
    public static string CouldntUpdateFavouritesForXTheLibrary => Get(nameof(CouldntUpdateFavouritesForXTheLibrary));

    /// <summary>Couldn't write the file. Try another folder.</summary>
    public static string CouldntWriteTheFileTryAnotherFolder => Get(nameof(CouldntWriteTheFileTryAnotherFolder));

    /// <summary>Covers, and the description, screenshots and details on a game's page, come from Omnish…</summary>
    public static string CoversAndTheDescriptionScreenshotsAndDetails => Get(nameof(CoversAndTheDescriptionScreenshotsAndDetails));

    /// <summary>Ctrl F</summary>
    public static string CtrlF => Get(nameof(CtrlF));

    /// <summary>Description and images from IGDB.</summary>
    public static string DescriptionAndImagesFromIGDB => Get(nameof(DescriptionAndImagesFromIGDB));

    /// <summary>Details</summary>
    public static string Details => Get(nameof(Details));

    /// <summary>DETAILS</summary>
    public static string DetailsCaps => Get(nameof(DetailsCaps));

    /// <summary>Detection updates</summary>
    public static string DetectionUpdates => Get(nameof(DetectionUpdates));

    /// <summary>Developer</summary>
    public static string Developer => Get(nameof(Developer));


    /// <summary>Done</summary>
    public static string Done => Get(nameof(Done));

    /// <summary>Download cover art and game info</summary>
    public static string DownloadCoverArtAndGameInfo => Get(nameof(DownloadCoverArtAndGameInfo));

    /// <summary>Downloading version {0}…</summary>
    public static string DownloadingVersionX => Get(nameof(DownloadingVersionX));

    /// <summary>Edit…</summary>
    public static string Edit => Get(nameof(Edit));

    /// <summary>Editing games needs the library file, which couldn't be opened.</summary>
    public static string EditingGamesNeedsTheLibraryFileWhich => Get(nameof(EditingGamesNeedsTheLibraryFileWhich));

    /// <summary>Edit title and image…</summary>
    public static string EditTitleAndImage => Get(nameof(EditTitleAndImage));

    /// <summary>Exit to desktop</summary>
    public static string ExitToDesktop => Get(nameof(ExitToDesktop));

    /// <summary>Exit TV mode</summary>
    public static string ExitTVMode => Get(nameof(ExitTVMode));

    /// <summary>Export settings…</summary>
    public static string ExportSettingsButton => Get(nameof(ExportSettingsButton));

    /// <summary>Export settings</summary>
    public static string ExportSettingsTitle => Get(nameof(ExportSettingsTitle));

    /// <summary>F11</summary>
    public static string F11 => Get(nameof(F11));

    /// <summary>Favourites</summary>
    public static string Favourites => Get(nameof(Favourites));

    /// <summary>FAVOURITES</summary>
    public static string FavouritesCaps => Get(nameof(FavouritesCaps));

    /// <summary>Favourites need the library file, which couldn't be opened.</summary>
    public static string FavouritesNeedTheLibraryFileWhichCouldnt => Get(nameof(FavouritesNeedTheLibraryFileWhichCouldnt));

    /// <summary>Favourites · {0}</summary>
    public static string FavouritesX => Get(nameof(FavouritesX));

    /// <summary>{0}, {1} games</summary>
    public static string FilterNameGames => Get(nameof(FilterNameGames));

    /// <summary>{0}, 1 game</summary>
    public static string FilterNameOneGame => Get(nameof(FilterNameOneGame));

    /// <summary>First played</summary>
    public static string FirstPlayed => Get(nameof(FirstPlayed));

    /// <summary>Folder</summary>
    public static string Folder => Get(nameof(Folder));

    /// <summary>Found your games, but couldn't update the library file. Playtime may be out of date.</summary>
    public static string FoundYourGamesButCouldntUpdateThe => Get(nameof(FoundYourGamesButCouldntUpdateThe));

    /// <summary>Free and open source under the MIT licence.</summary>
    public static string FreeAndOpenSourceUnderTheMIT => Get(nameof(FreeAndOpenSourceUnderTheMIT));

    /// <summary>From files the launchers keep on this PC: your Steam, Epic and GOG libraries, and Ubisoft games with cloud saves here. Nothing is sent anywhere, and no sign-in is used. The other launchers show installed games only.</summary>
    public static string FromFilesTheLaunchersKeepOnThis => Get(nameof(FromFilesTheLaunchersKeepOnThis));

    /// <summary>Full screen, bigger tiles (F11)</summary>
    public static string FullScreenBiggerTilesF11 => Get(nameof(FullScreenBiggerTilesF11));

    /// <summary>Full screen with bigger tiles, for a TV and a controller. It's still being finished, so…</summary>
    public static string FullScreenWithBiggerTilesForA => Get(nameof(FullScreenWithBiggerTilesForA));

    /// <summary>Games with the same title are combined. Its page offers each launcher's copy. Turn this…</summary>
    public static string GamesWithTheSameTitleAreCombined => Get(nameof(GamesWithTheSameTitleAreCombined));

    /// <summary>Genres</summary>
    public static string Genres => Get(nameof(Genres));

    /// <summary>Helps decide which launchers and Windows versions to work on. It holds the Omnishelf an…</summary>
    public static string HelpsDecideWhichLaunchersAndWindowsVersions => Get(nameof(HelpsDecideWhichLaunchersAndWindowsVersions));

    /// <summary>Hidden</summary>
    public static string Hidden => Get(nameof(Hidden));

    /// <summary>Hidden games</summary>
    public static string HiddenGames => Get(nameof(HiddenGames));

    /// <summary>Hidden games stay out of the library until you bring them back.</summary>
    public static string HiddenGamesStayOutOfTheLibrary => Get(nameof(HiddenGamesStayOutOfTheLibrary));

    /// <summary>Hidden ({0})</summary>
    public static string HiddenX => Get(nameof(HiddenX));

    /// <summary>Hidden, {0} games</summary>
    public static string HiddenXGames => Get(nameof(HiddenXGames));

    /// <summary>Hide from library</summary>
    public static string HideFromLibrary => Get(nameof(HideFromLibrary));

    /// <summary>Hiding games needs the library file, which couldn't be opened.</summary>
    public static string HidingGamesNeedsTheLibraryFileWhich => Get(nameof(HidingGamesNeedsTheLibraryFileWhich));

    /// <summary>Home</summary>
    public static string Home => Get(nameof(Home));

    /// <summary>HOME</summary>
    public static string HomeCaps => Get(nameof(HomeCaps));

    /// <summary>If the game doesn't start by itself, press Play in Battle.net. It may update first. Omn…</summary>
    public static string IfTheGameDoesntStartByItself => Get(nameof(IfTheGameDoesntStartByItself));

    /// <summary>Image</summary>
    public static string Image => Get(nameof(Image));

    /// <summary>Import settings…</summary>
    public static string ImportSettingsButton => Get(nameof(ImportSettingsButton));

    /// <summary>Import settings</summary>
    public static string ImportSettingsTitle => Get(nameof(ImportSettingsTitle));

    /// <summary>In Sign-in options, set "If you've been away, when should Windows require you to sign i…</summary>
    public static string InSignInOptionsSetIfYouve => Get(nameof(InSignInOptionsSetIfYouve));

    /// <summary>In Sign-in options, turn off "Only allow Windows Hello sign-in". Then, signed in as an …</summary>
    public static string InSignInOptionsTurnOffOnly => Get(nameof(InSignInOptionsTurnOffOnly));

    /// <summary>Install</summary>
    public static string Install => Get(nameof(Install));

    /// <summary>Installed</summary>
    public static string Installed => Get(nameof(Installed));

    /// <summary>Installed · used by Play</summary>
    public static string InstalledUsedByPlay => Get(nameof(InstalledUsedByPlay));

    /// <summary>Install in {0}</summary>
    public static string InstallInX => Get(nameof(InstallInX));

    /// <summary>Install size</summary>
    public static string InstallSize => Get(nameof(InstallSize));

    /// <summary>Install {0} in {1}: opens {2}</summary>
    public static string InstallXInXOpensX => Get(nameof(InstallXInXOpensX));

    /// <summary>It keeps timing your games and noticing new installs. Its icon there opens the library …</summary>
    public static string ItKeepsTimingYourGamesAndNoticing => Get(nameof(ItKeepsTimingYourGamesAndNoticing));

    /// <summary>It starts quietly in the notification area, ready to time your games.</summary>
    public static string ItStartsQuietlyInTheNotificationArea => Get(nameof(ItStartsQuietlyInTheNotificationArea));

    /// <summary>Its window opens when you sign in. Turn on the option above to start it in the notifica…</summary>
    public static string ItsWindowOpensWhenYouSignIn => Get(nameof(ItsWindowOpensWhenYouSignIn));

    /// <summary>{0} {1}</summary>
    public static string Join => Get(nameof(Join));

    /// <summary>{0}, {1}</summary>
    public static string JoinComma => Get(nameof(JoinComma));

    /// <summary>{0}, {1}, {2}</summary>
    public static string JoinCommaComma => Get(nameof(JoinCommaComma));

    /// <summary>{0} · {1}</summary>
    public static string JoinDot => Get(nameof(JoinDot));

    /// <summary>Just now</summary>
    public static string JustNow => Get(nameof(JustNow));

    /// <summary>just now</summary>
    public static string JustNowLower => Get(nameof(JustNowLower));

    /// <summary>Keep Omnishelf running in the notification area when I close it</summary>
    public static string KeepOmnishelfRunningInTheNotificationArea => Get(nameof(KeepOmnishelfRunningInTheNotificationArea));

    /// <summary>Last played</summary>
    public static string LastPlayed => Get(nameof(LastPlayed));

    /// <summary>last played {0}</summary>
    public static string LastPlayedX => Get(nameof(LastPlayedX));

    /// <summary>Last sent: never</summary>
    public static string LastSentNever => Get(nameof(LastSentNever));

    /// <summary>Last sent: {0}</summary>
    public static string LastSentX => Get(nameof(LastSentX));

    /// <summary>Last week</summary>
    public static string LastWeek => Get(nameof(LastWeek));

    /// <summary>{0} +{1}</summary>
    public static string LauncherPlusCount => Get(nameof(LauncherPlusCount));


    /// <summary>Launchers with this game</summary>
    public static string LaunchersWithThisGame => Get(nameof(LaunchersWithThisGame));

    /// <summary>LB</summary>
    public static string LB => Get(nameof(LB));

    /// <summary>Leave it empty to use the launcher's own title.</summary>
    public static string LeaveItEmptyToUseTheLaunchers => Get(nameof(LeaveItEmptyToUseTheLaunchers));

    /// <summary>Library</summary>
    public static string Library => Get(nameof(Library));

    /// <summary>LIBRARY</summary>
    public static string LibraryCaps => Get(nameof(LibraryCaps));

    /// <summary>Library, {0} games</summary>
    public static string LibraryXGames => Get(nameof(LibraryXGames));

    /// <summary>{0} and {1}</summary>
    public static string ListAnd => Get(nameof(ListAnd));

    /// <summary>, </summary>
    public static string ListSeparator => Get(nameof(ListSeparator));

    /// <summary>Loading details</summary>
    public static string LoadingDetails => Get(nameof(LoadingDetails));

    /// <summary>Loading your library</summary>
    public static string LoadingYourLibrary => Get(nameof(LoadingYourLibrary));

    /// <summary>Look for {0} games</summary>
    public static string LookForXGames => Get(nameof(LookForXGames));

    /// <summary>Looking for games…</summary>
    public static string LookingForGames => Get(nameof(LookingForGames));

    /// <summary>Looking for games</summary>
    public static string LookingForGamesHeading => Get(nameof(LookingForGamesHeading));

    /// <summary>Looking for your games</summary>
    public static string LookingForYourGames => Get(nameof(LookingForYourGames));

    /// <summary>MENU</summary>
    public static string MENU => Get(nameof(MENU));

    /// <summary>More</summary>
    public static string More => Get(nameof(More));

    /// <summary>More for {0}</summary>
    public static string MoreForX => Get(nameof(MoreForX));

    /// <summary> +{0}</summary>
    public static string MoreLaunchersCount => Get(nameof(MoreLaunchersCount));

    /// <summary>Most played</summary>
    public static string MostPlayed => Get(nameof(MostPlayed));

    /// <summary>1 game</summary>
    public static string N1Game => Get(nameof(N1Game));

    /// <summary>1 hour ago</summary>
    public static string N1HourAgo => Get(nameof(N1HourAgo));

    /// <summary>1 minute ago</summary>
    public static string N1MinuteAgo => Get(nameof(N1MinuteAgo));

    /// <summary>1. Sign in automatically</summary>
    public static string N1SignInAutomatically => Get(nameof(N1SignInAutomatically));

    /// <summary>2. No sign-in after sleep</summary>
    public static string N2NoSignInAfterSleep => Get(nameof(N2NoSignInAfterSleep));

    /// <summary>3. Wake with a controller</summary>
    public static string N3WakeWithAController => Get(nameof(N3WakeWithAController));

    /// <summary>Name</summary>
    public static string Name => Get(nameof(Name));

    /// <summary>never</summary>
    public static string Never => Get(nameof(Never));

    /// <summary>New image: {0}. Saved when you press Save.</summary>
    public static string NewImageXSavedWhenYouPress => Get(nameof(NewImageXSavedWhenYouPress));

    /// <summary>No favourites yet.</summary>
    public static string NoFavouritesYet => Get(nameof(NoFavouritesYet));

    /// <summary>No favourites yet. Right-click a game, or open it, and choose Add to favourites.</summary>
    public static string NoFavouritesYetRightClickAGame => Get(nameof(NoFavouritesYetRightClickAGame));

    /// <summary>No games found</summary>
    public static string NoGamesFound => Get(nameof(NoGamesFound));

    /// <summary>No games match “{0}”.</summary>
    public static string NoGamesMatchX => Get(nameof(NoGamesMatchX));

    /// <summary>No installed games found yet.</summary>
    public static string NoInstalledGamesFoundYet => Get(nameof(NoInstalledGamesFoundYet));

    /// <summary>No installed games. Games you own but haven't installed are under Not installed.</summary>
    public static string NoInstalledGamesGamesYouOwnBut => Get(nameof(NoInstalledGamesGamesYouOwnBut));

    /// <summary>not found</summary>
    public static string NoneFoundShort => Get(nameof(NoneFoundShort));

    /// <summary>couldn't read</summary>
    public static string NotReadShort => Get(nameof(NotReadShort));

    /// <summary>Nothing played yet. Games you play, from Omnishelf or their own launchers, show up here.</summary>
    public static string NothingPlayedYetGamesYouPlayFrom => Get(nameof(NothingPlayedYetGamesYouPlayFrom));

    /// <summary>Not installed</summary>
    public static string NotInstalled => Get(nameof(NotInstalled));

    /// <summary>Not found on this PC</summary>
    public static string NotFoundOnThisPc => Get(nameof(NotFoundOnThisPc));

    /// <summary>NOT INSTALLED</summary>
    public static string NotInstalledCaps => Get(nameof(NotInstalledCaps));

    /// <summary>Not installed · {0}</summary>
    public static string NotInstalledDotX => Get(nameof(NotInstalledDotX));

    /// <summary>Not installed. Install it in {0} to play.</summary>
    public static string NotInstalledInstallItInXTo => Get(nameof(NotInstalledInstallItInXTo));

    /// <summary>Not installed ({0})</summary>
    public static string NotInstalledX => Get(nameof(NotInstalledX));

    /// <summary>Not installed, {0} games</summary>
    public static string NotInstalledXGames => Get(nameof(NotInstalledXGames));

    /// <summary>Not made by or affiliated with Valve, Epic Games, GOG, Ubisoft, Microsoft, Electronic A…</summary>
    public static string NotMadeByOrAffiliatedWithValve => Get(nameof(NotMadeByOrAffiliatedWithValve));

    /// <summary>Not played yet</summary>
    public static string NotPlayedYet => Get(nameof(NotPlayedYet));

    /// <summary>Omnishelf</summary>
    public static string Omnishelf => Get(nameof(Omnishelf));

    /// <summary>Omnishelf blocked an unexpected install link for {0}.</summary>
    public static string OmnishelfBlockedAnUnexpectedInstallLinkFor => Get(nameof(OmnishelfBlockedAnUnexpectedInstallLinkFor));

    /// <summary>OMNISHELF</summary>
    public static string OmnishelfCaps => Get(nameof(OmnishelfCaps));

    /// <summary>Omnishelf checks GitHub for a new version and installs it when you quit. Each update is…</summary>
    public static string OmnishelfChecksGitHubForANewVersion => Get(nameof(OmnishelfChecksGitHubForANewVersion));

    /// <summary>Omnishelf couldn't check the file {0} starts from. Rescan, then try again.</summary>
    public static string OmnishelfCouldntCheckTheFileXStarts => Get(nameof(OmnishelfCouldntCheckTheFileXStarts));

    /// <summary>Omnishelf looks for installed games in your launchers on this PC. Install a game or sign in to…</summary>
    public static string OmnishelfLooksForInstalledGamesInSteam => Get(nameof(OmnishelfLooksForInstalledGamesInSteam));

    /// <summary>Omnishelf reads the files your launchers keep on this PC. It never signs in to them, an…</summary>
    public static string OmnishelfReadsTheFilesYourLaunchersKeep => Get(nameof(OmnishelfReadsTheFilesYourLaunchersKeep));

    /// <summary>Omnishelf's library file was damaged, so it started a new one. Earlier playtime was kep…</summary>
    public static string OmnishelfsLibraryFileWasDamagedSoIt => Get(nameof(OmnishelfsLibraryFileWasDamagedSoIt));

    /// <summary>Omnishelf stopped this launch because it didn't pass a safety check ({0}). Rescan, then…</summary>
    public static string OmnishelfStoppedThisLaunchBecauseItDidnt => Get(nameof(OmnishelfStoppedThisLaunchBecauseItDidnt));

    /// <summary>On a handheld that starts in Xbox mode, Windows starts Omnishelf only once you switch t…</summary>
    public static string OnAHandheldThatStartsInXbox => Get(nameof(OnAHandheldThatStartsInXbox));

    /// <summary>Opened {0}.</summary>
    public static string OpenedX => Get(nameof(OpenedX));

    /// <summary>Opened {0} in {1}. Install it there; Omnishelf shows it once it's installed.</summary>
    public static string OpenedXInXInstallItThere => Get(nameof(OpenedXInXInstallItThere));

    /// <summary>Opening Battle.net…</summary>
    public static string OpeningBattleNet => Get(nameof(OpeningBattleNet));

    /// <summary>Opening {0} in Battle.net</summary>
    public static string OpeningXInBattleNet => Get(nameof(OpeningXInBattleNet));

    /// <summary>Open install folder</summary>
    public static string OpenInstallFolder => Get(nameof(OpenInstallFolder));

    /// <summary>Open Omnishelf</summary>
    public static string OpenOmnishelf => Get(nameof(OpenOmnishelf));

    /// <summary>Opens full screen in TV mode when you sign in. Windows keeps running underneath, so lau…</summary>
    public static string OpensFullScreenInTVModeWhen => Get(nameof(OpensFullScreenInTVModeWhen));

    /// <summary>Open-source licences</summary>
    public static string OpenSourceLicences => Get(nameof(OpenSourceLicences));

    /// <summary>Open the install folder {0}</summary>
    public static string OpenTheInstallFolderX => Get(nameof(OpenTheInstallFolderX));

    /// <summary>Open {0}</summary>
    public static string OpenX => Get(nameof(OpenX));

    /// <summary>Owned, not installed</summary>
    public static string OwnedCommaNotInstalled => Get(nameof(OwnedCommaNotInstalled));

    /// <summary>Owned · not installed</summary>
    public static string OwnedNotInstalled => Get(nameof(OwnedNotInstalled));

    /// <summary>Owned, not installed · used by Install</summary>
    public static string OwnedNotInstalledUsedByInstall => Get(nameof(OwnedNotInstalledUsedByInstall));

    /// <summary>Pick a file on this PC's own drives.</summary>
    public static string PickAFileOnThisPCsOwn => Get(nameof(PickAFileOnThisPCsOwn));

    /// <summary>Pick a random game</summary>
    public static string PickARandomGame => Get(nameof(PickARandomGame));

    /// <summary>Pick the game's program</summary>
    public static string PickTheGamesProgram => Get(nameof(PickTheGamesProgram));

    /// <summary>Play</summary>
    public static string Play => Get(nameof(Play));

    /// <summary>PLAY</summary>
    public static string PlayCaps => Get(nameof(PlayCaps));

    /// <summary>Played {0}</summary>
    public static string PlayedX => Get(nameof(PlayedX));

    /// <summary>Playing</summary>
    public static string Playing => Get(nameof(Playing));

    /// <summary>Playing now</summary>
    public static string PlayingNow => Get(nameof(PlayingNow));

    /// <summary>Playing {0}</summary>
    public static string PlayingX => Get(nameof(PlayingX));

    /// <summary>Play in {0}</summary>
    public static string PlayInX => Get(nameof(PlayInX));

    /// <summary>Playtime can't be saved right now: Omnishelf could not open its library file. Games sti…</summary>
    public static string PlaytimeCantBeSavedRightNowOmnishelf => Get(nameof(PlaytimeCantBeSavedRightNowOmnishelf));

    /// <summary>Play {0}</summary>
    public static string PlayX => Get(nameof(PlayX));

    /// <summary>Play {0} in {1}</summary>
    public static string PlayXInX => Get(nameof(PlayXInX));

    /// <summary>+{0}</summary>
    public static string PlusCount => Get(nameof(PlusCount));

    /// <summary>Power settings</summary>
    public static string PowerSettings => Get(nameof(PowerSettings));

    /// <summary>Preview</summary>
    public static string Preview => Get(nameof(Preview));

    /// <summary>Privacy</summary>
    public static string Privacy => Get(nameof(Privacy));

    /// <summary>Publisher</summary>
    public static string Publisher => Get(nameof(Publisher));

    /// <summary>Quit Omnishelf</summary>
    public static string QuitOmnishelf => Get(nameof(QuitOmnishelf));

    /// <summary>RB</summary>
    public static string RB => Get(nameof(RB));

    /// <summary>Reading the image…</summary>
    public static string ReadingTheImage => Get(nameof(ReadingTheImage));

    /// <summary>Recent</summary>
    public static string Recent => Get(nameof(Recent));

    /// <summary>Recently added</summary>
    public static string RecentlyAdded => Get(nameof(RecentlyAdded));

    /// <summary>RECENTLY ADDED</summary>
    public static string RecentlyAddedCaps => Get(nameof(RecentlyAddedCaps));

    /// <summary>Recently played · {0}</summary>
    public static string RecentlyPlayedX => Get(nameof(RecentlyPlayedX));

    /// <summary>Released</summary>
    public static string Released => Get(nameof(Released));

    /// <summary>Removed {0} from Omnishelf. Its files weren't touched.</summary>
    public static string RemovedXFromOmnishelfItsFilesWerent => Get(nameof(RemovedXFromOmnishelfItsFilesWerent));

    /// <summary>Remove from favourites</summary>
    public static string RemoveFromFavourites => Get(nameof(RemoveFromFavourites));

    /// <summary>Remove from Omnishelf</summary>
    public static string RemoveFromOmnishelf => Get(nameof(RemoveFromOmnishelf));

    /// <summary>Rescan</summary>
    public static string Rescan => Get(nameof(Rescan));

    /// <summary>Rescan your launchers</summary>
    public static string RescanYourLaunchers => Get(nameof(RescanYourLaunchers));

    /// <summary>Restart</summary>
    public static string Restart => Get(nameof(Restart));

    /// <summary>Restart this PC?</summary>
    public static string RestartThisPC => Get(nameof(RestartThisPC));

    /// <summary>Results for “{0}” · {1}</summary>
    /// <summary>No games match “{0}” with these filters.</summary>
    public static string NoGamesMatchXWithTheseFilters => Get(nameof(NoGamesMatchXWithTheseFilters));

    /// <summary>Clear search</summary>
    public static string ClearSearch => Get(nameof(ClearSearch));

    /// <summary>Look in Explore</summary>
    public static string LookInExplore => Get(nameof(LookInExplore));

    /// <summary>Show {0} not on this PC</summary>
    public static string ShowXNotOnThisPc => Get(nameof(ShowXNotOnThisPc));

    /// <summary>Hide {0} not on this PC</summary>
    public static string HideXNotOnThisPc => Get(nameof(HideXNotOnThisPc));

    /// <summary>Not on this PC</summary>
    public static string NotOnThisPc => Get(nameof(NotOnThisPc));

    /// <summary>No game launchers found on this PC.</summary>
    public static string NoLaunchersFoundOnThisPc => Get(nameof(NoLaunchersFoundOnThisPc));

    /// <summary>Filters</summary>
    public static string Filters => Get(nameof(Filters));

    /// <summary>Filters · {0}</summary>
    public static string FiltersX => Get(nameof(FiltersX));

    /// <summary>Launcher</summary>
    public static string Launcher => Get(nameof(Launcher));

    /// <summary>Genre</summary>
    public static string Genre => Get(nameof(Genre));

    /// <summary>Clear all</summary>
    public static string ClearAll => Get(nameof(ClearAll));

    /// <summary>Filters, none on</summary>
    public static string FiltersOpenedNoneOn => Get(nameof(FiltersOpenedNoneOn));

    /// <summary>Filters, {0} on</summary>
    public static string FiltersXOn => Get(nameof(FiltersXOn));

    /// <summary>Some games may be missing.</summary>
    public static string SomeGamesMayBeMissing => Get(nameof(SomeGamesMayBeMissing));

    /// <summary>What signing in gives</summary>
    public static string WhatSigningInGives => Get(nameof(WhatSigningInGives));

    /// <summary>Hide details</summary>
    public static string HideDetails => Get(nameof(HideDetails));

    /// <summary>What signing in to {0} gives</summary>
    public static string WhatSigningInToXGives => Get(nameof(WhatSigningInToXGives));

    /// <summary>Sends</summary>
    public static string DataSends => Get(nameof(DataSends));

    /// <summary>To</summary>
    public static string DataTo => Get(nameof(DataTo));

    /// <summary>Why</summary>
    public static string DataWhy => Get(nameof(DataWhy));

    /// <summary>Technical details</summary>
    public static string TechnicalDetails => Get(nameof(TechnicalDetails));

    /// <summary>The launcher and the game's ID, and for some launchers its title</summary>
    public static string CoversSends => Get(nameof(CoversSends));

    /// <summary>Omnishelf's art server, which asks IGDB or the Steam store and doesn't keep your IP address</summary>
    public static string CoversTo => Get(nameof(CoversTo));

    /// <summary>Covers, descriptions, screenshots and genres; each is fetched once and saved here</summary>
    public static string CoversWhy => Get(nameof(CoversWhy));

    /// <summary>Versions, installed launchers with a rough game count, which settings are on, counts of failures</summary>
    public static string SummarySends => Get(nameof(SummarySends));

    /// <summary>Omnishelf's server, which doesn't keep your IP address</summary>
    public static string SummaryTo => Get(nameof(SummaryTo));

    /// <summary>Deciding which launchers and Windows versions to work on</summary>
    public static string SummaryWhy => Get(nameof(SummaryWhy));

    /// <summary>Nothing about you</summary>
    public static string UpdatesSends => Get(nameof(UpdatesSends));

    /// <summary>GitHub</summary>
    public static string UpdatesTo => Get(nameof(UpdatesTo));

    /// <summary>New versions, each checked for Omnishelf's signature before it installs</summary>
    public static string UpdatesWhy => Get(nameof(UpdatesWhy));

    /// <summary>Keeping game detection right when a launcher changes</summary>
    public static string RulesWhy => Get(nameof(RulesWhy));

    /// <summary>Step {0} of 4</summary>
    public static string StepXOf4 => Get(nameof(StepXOf4));

    /// <summary>Next</summary>
    public static string Next => Get(nameof(Next));

    /// <summary>Previous</summary>
    public static string Previous => Get(nameof(Previous));

    /// <summary>STEP</summary>
    public static string StepCaps => Get(nameof(StepCaps));

    public static string ResultsForXX => Get(nameof(ResultsForXX));

    /// <summary>Installed · {0}</summary>
    public static string InstalledDotX => Get(nameof(InstalledDotX));

    /// <summary>Run it</summary>
    public static string RunIt => Get(nameof(RunIt));

    /// <summary>Run {0}?</summary>
    public static string RunX => Get(nameof(RunX));

    /// <summary>Save</summary>
    public static string Save => Get(nameof(Save));

    /// <summary>Saved {0}.</summary>
    public static string SavedX => Get(nameof(SavedX));

    /// <summary>Saves these settings and your favourites, hidden games and titles to a file. Import it …</summary>
    public static string SavesTheseSettingsAndYourFavouritesHidden => Get(nameof(SavesTheseSettingsAndYourFavouritesHidden));

    /// <summary>Screenshots</summary>
    public static string Screenshots => Get(nameof(Screenshots));

    /// <summary>Search</summary>
    public static string Search => Get(nameof(Search));

    /// <summary>Search 1 game</summary>
    public static string Search1Game => Get(nameof(Search1Game));

    /// <summary>SEARCH</summary>
    public static string SearchCaps => Get(nameof(SearchCaps));

    /// <summary>Search games</summary>
    public static string SearchGames => Get(nameof(SearchGames));

    /// <summary>Search {0} games</summary>
    public static string SearchXGames => Get(nameof(SearchXGames));

    /// <summary>Send an anonymous summary once a week</summary>
    public static string SendAnAnonymousSummaryOnceAWeek => Get(nameof(SendAnAnonymousSummaryOnceAWeek));

    /// <summary>Sessions</summary>
    public static string Sessions => Get(nameof(Sessions));

    /// <summary>Settings</summary>
    public static string Settings => Get(nameof(Settings));

    /// <summary>Settings, a launcher has a problem</summary>
    public static string SettingsALauncherHasAProblem => Get(nameof(SettingsALauncherHasAProblem));

    /// <summary>Settings exported.</summary>
    public static string SettingsExported => Get(nameof(SettingsExported));

    /// <summary>Couldn't export: {0} games are marked as favourite, hidden or renamed, but a settings file can hold {1}.</summary>
    public static string SettingsExportTooManyGames => Get(nameof(SettingsExportTooManyGames));

    /// <summary>Couldn't export: the settings file would be over {0} MB, which is too big to import again.</summary>
    public static string SettingsExportTooBig => Get(nameof(SettingsExportTooBig));

    /// <summary>Settings imported.</summary>
    public static string SettingsImported => Get(nameof(SettingsImported));

    /// <summary>Settings imported, with choices for 1 game.</summary>
    public static string SettingsImportedWithChoicesFor1Game => Get(nameof(SettingsImportedWithChoicesFor1Game));

    /// <summary>Settings imported, with choices for {0} games.</summary>
    public static string SettingsImportedWithChoicesForXGames => Get(nameof(SettingsImportedWithChoicesForXGames));

    /// <summary>Set up a console start</summary>
    public static string SetUpAConsoleStart => Get(nameof(SetUpAConsoleStart));

    /// <summary>Show a game once when several launchers have it</summary>
    public static string ShowAGameOnceWhenSeveralLaunchers => Get(nameof(ShowAGameOnceWhenSeveralLaunchers));

    /// <summary>Show exactly what's sent</summary>
    public static string ShowExactlyWhatsSent => Get(nameof(ShowExactlyWhatsSent));

    /// <summary>Show games from</summary>
    public static string ShowGamesFrom => Get(nameof(ShowGamesFrom));

    /// <summary>Show games I own but haven't installed</summary>
    public static string ShowGamesIOwnButHaventInstalled => Get(nameof(ShowGamesIOwnButHaventInstalled));

    /// <summary>Show my library now</summary>
    public static string ShowMyLibraryNow => Get(nameof(ShowMyLibraryNow));

    /// <summary>Show the whole description</summary>
    public static string ShowTheWholeDescription => Get(nameof(ShowTheWholeDescription));

    /// <summary>Shut down</summary>
    public static string ShutDown => Get(nameof(ShutDown));

    /// <summary>Shut down this PC?</summary>
    public static string ShutDownThisPC => Get(nameof(ShutDownThisPC));

    /// <summary>Sign-in options</summary>
    public static string SignInOptions => Get(nameof(SignInOptions));

    /// <summary>Sleep</summary>
    public static string Sleep => Get(nameof(Sleep));

    /// <summary>SORT</summary>
    public static string SORT => Get(nameof(SORT));

    /// <summary>Sort: {0}</summary>
    public static string SortX => Get(nameof(SortX));

    /// <summary>{0} games from {1} launchers</summary>
    public static string SourcesSummary => Get(nameof(SourcesSummary));

    /// <summary>1 game from {0} launchers</summary>
    public static string SourcesSummaryOneGame => Get(nameof(SourcesSummaryOneGame));

    /// <summary>{0} games from 1 launcher</summary>
    public static string SourcesSummaryOneLauncher => Get(nameof(SourcesSummaryOneLauncher));

    /// <summary>1 game from 1 launcher</summary>
    public static string SourcesSummaryOneOne => Get(nameof(SourcesSummaryOneOne));

    /// <summary>{0} · 1 problem</summary>
    public static string SourcesSummaryOneProblem => Get(nameof(SourcesSummaryOneProblem));

    /// <summary>{0} · {1} turned off</summary>
    public static string SourcesSummaryTurnedOff => Get(nameof(SourcesSummaryTurnedOff));

    /// <summary>Starting</summary>
    public static string Starting => Get(nameof(Starting));

    /// <summary>Starting…</summary>
    public static string StartingEllipsis => Get(nameof(StartingEllipsis));

    /// <summary>Starting {0}…</summary>
    public static string StartingX => Get(nameof(StartingX));

    /// <summary>Starting {0} was cancelled.</summary>
    public static string StartingXWasCancelled => Get(nameof(StartingXWasCancelled));

    /// <summary>Start in TV mode, like a console</summary>
    public static string StartInTVModeLikeAConsole => Get(nameof(StartInTVModeLikeAConsole));

    /// <summary>Start Omnishelf when I sign in to Windows</summary>
    public static string StartOmnishelfWhenISignInTo => Get(nameof(StartOmnishelfWhenISignInTo));


    /// <summary>Stopped waiting for {0}.</summary>
    public static string StoppedWaitingForX => Get(nameof(StoppedWaitingForX));

    /// <summary>Stop waiting</summary>
    public static string StopWaiting => Get(nameof(StopWaiting));

    /// <summary>That file isn't an image Omnishelf can use. Pick a PNG, JPEG, WebP or BMP under 20 MB a…</summary>
    public static string ThatFileIsntAnImageOmnishelfCan => Get(nameof(ThatFileIsntAnImageOmnishelfCan));

    /// <summary>That isn't an Omnishelf settings file.</summary>
    public static string ThatIsntAnOmnishelfSettingsFile => Get(nameof(ThatIsntAnOmnishelfSettingsFile));

    /// <summary>The default image comes back when you press Save.</summary>
    public static string TheDefaultImageComesBackWhenYou => Get(nameof(TheDefaultImageComesBackWhenYou));

    /// <summary>The game's file</summary>
    public static string TheGamesFile => Get(nameof(TheGamesFile));

    /// <summary>The game's file could not be found, or it is on a network drive. Remove it and add it a…</summary>
    public static string TheGamesFileCouldNotBeFound => Get(nameof(TheGamesFileCouldNotBeFound));

    /// <summary>The install folder for {0} could not be found. Rescan to update the library.</summary>
    public static string TheInstallFolderForXCouldNot => Get(nameof(TheInstallFolderForXCouldNot));

    /// <summary>The summary that's sent</summary>
    public static string TheSummaryThatsSent => Get(nameof(TheSummaryThatsSent));

    /// <summary>This file was downloaded from the internet. Run it only if you trust where it came from.</summary>
    public static string ThisFileWasDownloadedFromTheInternet => Get(nameof(ThisFileWasDownloadedFromTheInternet));

    /// <summary>This game starts from its own file, not through a launcher. Omnishelf will run this file:</summary>
    public static string ThisGameStartsFromItsOwnFile => Get(nameof(ThisGameStartsFromItsOwnFile));

    /// <summary>Three Windows settings make this PC start like a console. They're in Windows, not in Om…</summary>
    public static string ThreeWindowsSettingsMakeThisPCStart => Get(nameof(ThreeWindowsSettingsMakeThisPCStart));

    /// <summary>Time played</summary>
    public static string TimePlayed => Get(nameof(TimePlayed));

    /// <summary>Time played, from {0}</summary>
    public static string TimePlayedFromX => Get(nameof(TimePlayedFromX));

    /// <summary>Title</summary>
    public static string Title => Get(nameof(Title));

    /// <summary>today</summary>
    public static string Today => Get(nameof(Today));

    /// <summary>today at {0:t}</summary>
    public static string TodayAtX => Get(nameof(TodayAtX));

    /// <summary>Took too long</summary>
    public static string TookTooLong => Get(nameof(TookTooLong));

    /// <summary>It's in the notification area, timing your games. Right-click its icon to quit.</summary>
    public static string TrayNoticeBody => Get(nameof(TrayNoticeBody));

    /// <summary>Omnishelf is still running</summary>
    public static string TrayNoticeTitle => Get(nameof(TrayNoticeTitle));

    /// <summary>Try again</summary>
    public static string TryAgain => Get(nameof(TryAgain));

    /// <summary>Open TV mode</summary>
    public static string OpenTVMode => Get(nameof(OpenTVMode));

    /// <summary>Turn a launcher off and Omnishelf stops reading its files. Its games leave the library;…</summary>
    public static string TurnALauncherOffAndOmnishelfStops => Get(nameof(TurnALauncherOffAndOmnishelfStops));

    /// <summary>Turned off</summary>
    public static string TurnedOff => Get(nameof(TurnedOff));

    /// <summary>TV mode</summary>
    public static string TVMode => Get(nameof(TVMode));

    /// <summary>under a minute</summary>
    public static string UnderAMinute => Get(nameof(UnderAMinute));

    /// <summary>Unhide</summary>
    public static string Unhide => Get(nameof(Unhide));

    /// <summary>Unhide {0}</summary>
    public static string UnhideX => Get(nameof(UnhideX));

    /// <summary>Updates</summary>
    public static string Updates => Get(nameof(Updates));

    /// <summary>Updates are off in this copy because it wasn't installed with Setup.</summary>
    public static string UpdatesAreOffInThisCopyBecause => Get(nameof(UpdatesAreOffInThisCopyBecause));

    /// <summary>Update {0} ready. Installs when you quit Omnishelf.</summary>
    public static string UpdateXReadyInstallsWhenYouQuit => Get(nameof(UpdateXReadyInstallsWhenYouQuit));

    /// <summary>Use the default image</summary>
    public static string UseTheDefaultImage => Get(nameof(UseTheDefaultImage));

    /// <summary>unknown</summary>
    public static string VersionUnknown => Get(nameof(VersionUnknown));

    /// <summary>Version {0}</summary>
    public static string VersionX => Get(nameof(VersionX));

    /// <summary>Version {0} is ready. Installs when you quit Omnishelf.</summary>
    public static string VersionXIsReadyInstallsWhenYou => Get(nameof(VersionXIsReadyInstallsWhenYou));

    /// <summary>VIEW</summary>
    public static string VIEW => Get(nameof(VIEW));

    /// <summary>Waiting</summary>
    public static string Waiting => Get(nameof(Waiting));

    /// <summary>Waiting…</summary>
    public static string WaitingEllipsis => Get(nameof(WaitingEllipsis));

    /// <summary>What each launcher reported</summary>
    public static string WhatEachLauncherReported => Get(nameof(WhatEachLauncherReported));

    /// <summary>Windows couldn't start {0}. Try opening it from the Xbox app.</summary>
    public static string WindowsCouldntStartXTryOpeningIt => Get(nameof(WindowsCouldntStartXTryOpeningIt));

    /// <summary>Windows didn't allow Omnishelf to change its sign-in start.</summary>
    public static string WindowsDidntAllowOmnishelfToChangeIts => Get(nameof(WindowsDidntAllowOmnishelfToChangeIts));

    /// <summary>Windows didn't allow Omnishelf to start {0}.</summary>
    public static string WindowsDidntAllowOmnishelfToStartX => Get(nameof(WindowsDidntAllowOmnishelfToStartX));

    /// <summary>Windows didn't let Omnishelf put the PC to sleep.</summary>
    public static string WindowsDidntLetOmnishelfPutThePC => Get(nameof(WindowsDidntLetOmnishelfPutThePC));

    /// <summary>Windows didn't let Omnishelf restart the PC.</summary>
    public static string WindowsDidntLetOmnishelfRestartThePC => Get(nameof(WindowsDidntLetOmnishelfRestartThePC));

    /// <summary>Windows didn't let Omnishelf shut down the PC.</summary>
    public static string WindowsDidntLetOmnishelfShutDownThe => Get(nameof(WindowsDidntLetOmnishelfShutDownThe));

    /// <summary>Windows Settings didn't open.</summary>
    public static string WindowsSettingsDidntOpen => Get(nameof(WindowsSettingsDidntOpen));

    /// <summary>{0} 1 game in the file isn't on this PC yet, so its choices weren't used.</summary>
    public static string X1GameInTheFileIsnt => Get(nameof(X1GameInTheFileIsnt));

    /// <summary>{0} added to favourites.</summary>
    public static string XAddedToFavourites => Get(nameof(XAddedToFavourites));

    /// <summary>{0} · added {1}</summary>
    public static string XAddedX => Get(nameof(XAddedX));

    /// <summary>{0} and 1 more launcher</summary>
    public static string XAnd1MoreLauncher => Get(nameof(XAnd1MoreLauncher));

    /// <summary>{0} and {1} more launchers</summary>
    public static string XAndXMoreLaunchers => Get(nameof(XAndXMoreLaunchers));

    /// <summary>{0} asks for administrator rights. Start it from {1} instead.</summary>
    public static string XAsksForAdministratorRightsStartIt => Get(nameof(XAsksForAdministratorRightsStartIt));

    /// <summary>{0} asks for administrator rights, which Omnishelf never gives. Start it from its own s…</summary>
    public static string XAsksForAdministratorRightsWhichOmnishelf => Get(nameof(XAsksForAdministratorRightsWhichOmnishelf));

    /// <summary>{0} bytes</summary>
    public static string XBytes => Get(nameof(XBytes));

    /// <summary>{0} can't open an install page for {1}.</summary>
    public static string XCantOpenAnInstallPageFor => Get(nameof(XCantOpenAnInstallPageFor));

    /// <summary>{0} closed after {1}</summary>
    public static string XClosedAfterX => Get(nameof(XClosedAfterX));

    /// <summary>{0} could not be found. It may have been moved or uninstalled. Rescan to update the lib…</summary>
    public static string XCouldNotBeFoundItMay => Get(nameof(XCouldNotBeFoundItMay));

    /// <summary>{0} could not be found. It may have been moved or uninstalled.</summary>
    public static string XCouldNotBeFoundShort => Get(nameof(XCouldNotBeFoundShort));

    /// <summary>{0} couldn't be opened.</summary>
    public static string XCouldntBeOpened => Get(nameof(XCouldntBeOpened));

    /// <summary>{0} couldn't start {1}.</summary>
    public static string XCouldntStartX => Get(nameof(XCouldntStartX));

    /// <summary>{0} days ago</summary>
    public static string XDaysAgo => Get(nameof(XDaysAgo));

    /// <summary>{0} did not start within two minutes.</summary>
    public static string XDidNotStartWithinTwoMinutes => Get(nameof(XDidNotStartWithinTwoMinutes));

    /// <summary>{0} did not start within two minutes</summary>
    public static string XDidNotStartWithinTwoMinutesShort => Get(nameof(XDidNotStartWithinTwoMinutesShort));

    /// <summary>{0} didn't open. Is it installed? Open it and install {1} from there.</summary>
    public static string XDidntOpenIsItInstalledOpen => Get(nameof(XDidntOpenIsItInstalledOpen));

    /// <summary>{0} didn't start</summary>
    public static string XDidntStart => Get(nameof(XDidntStart));

    /// <summary>{0} · Enter</summary>
    public static string XEnter => Get(nameof(XEnter));

    /// <summary>{0} games</summary>
    public static string XGames => Get(nameof(XGames));

    /// <summary>{0} h</summary>
    public static string XH => Get(nameof(XH));

    /// <summary>{0} hours ago</summary>
    public static string XHoursAgo => Get(nameof(XHoursAgo));

    /// <summary>{0} h {1} min</summary>
    public static string XHXMin => Get(nameof(XHXMin));

    /// <summary>{0} is already in your library.</summary>
    public static string XIsAlreadyInYourLibrary => Get(nameof(XIsAlreadyInYourLibrary));

    /// <summary>{0} is back in the library.</summary>
    public static string XIsBackInTheLibrary => Get(nameof(XIsBackInTheLibrary));

    /// <summary>{0} is hidden. Find it under Hidden to bring it back.</summary>
    public static string XIsHiddenFindItUnderHidden => Get(nameof(XIsHiddenFindItUnderHidden));

    /// <summary>{0} is still running. Restart anyway?</summary>
    public static string XIsStillRunningRestartAnyway => Get(nameof(XIsStillRunningRestartAnyway));

    /// <summary>{0} is still running. Shut down anyway?</summary>
    public static string XIsStillRunningShutDownAnyway => Get(nameof(XIsStillRunningShutDownAnyway));

    /// <summary>{0} of {1} launchers checked</summary>
    public static string XLaunchersOfXChecked => Get(nameof(XLaunchersOfXChecked));

    /// <summary>{0} min</summary>
    public static string XMin => Get(nameof(XMin));

    /// <summary>{0} minutes ago</summary>
    public static string XMinutesAgo => Get(nameof(XMinutesAgo));

    /// <summary>{0} · not installed</summary>
    public static string XNotInstalled => Get(nameof(XNotInstalled));

    /// <summary>{0} · not installed · {1}</summary>
    public static string XNotInstalledX => Get(nameof(XNotInstalledX));

    /// <summary>{0}: opens {1} to install {2}</summary>
    public static string XOpensXToInstallX => Get(nameof(XOpensXToInstallX));

    /// <summary>{0} · Owned · not installed</summary>
    public static string XOwnedNotInstalled => Get(nameof(XOwnedNotInstalled));

    /// <summary>{0} played</summary>
    public static string XPlayed => Get(nameof(XPlayed));

    /// <summary>{0} played · {1}</summary>
    public static string XPlayedX => Get(nameof(XPlayedX));

    /// <summary>{0} removed from favourites.</summary>
    public static string XRemovedFromFavourites => Get(nameof(XRemovedFromFavourites));

    /// <summary>{0} took too long to open. Check that it isn't waiting for a sign-in or an update.</summary>
    public static string XTookTooLongToOpenCheck => Get(nameof(XTookTooLongToOpenCheck));

    /// <summary>{0}, {1}, favourite</summary>
    public static string XXFavourite => Get(nameof(XXFavourite));

    /// <summary>{0}, {1}, favourite, not installed</summary>
    public static string XXFavouriteNotInstalled => Get(nameof(XXFavouriteNotInstalled));

    /// <summary>{0}, {1}, favourite, {2}</summary>
    public static string XXFavouriteX => Get(nameof(XXFavouriteX));

    /// <summary>{0} {1} games in the file aren't on this PC yet, so their choices weren't used.</summary>
    public static string XXGamesInTheFileArent => Get(nameof(XXGamesInTheFileArent));

    /// <summary>{0}, {1}, not installed</summary>
    public static string XXNotInstalled => Get(nameof(XXNotInstalled));

    /// <summary>{0} · {1} problems</summary>
    public static string XXProblems => Get(nameof(XXProblems));

    /// <summary>NOT INTERESTED</summary>
    public static string NotInterestedCaps => Get(nameof(NotInterestedCaps));

    /// <summary>X</summary>
    public static string X => Get(nameof(X));

    /// <summary>Y</summary>
    public static string Y => Get(nameof(Y));

    /// <summary>Yesterday</summary>
    public static string Yesterday => Get(nameof(Yesterday));

    /// <summary>yesterday</summary>
    public static string YesterdayLower => Get(nameof(YesterdayLower));

    /// <summary>Your copies</summary>
    public static string YourCopies => Get(nameof(YourCopies));

    /// <summary>YOUR COPIES</summary>
    public static string YourCopiesCaps => Get(nameof(YourCopiesCaps));

    /// <summary>You're up to date. Checked {0}.</summary>
    public static string YoureUpToDateCheckedX => Get(nameof(YoureUpToDateCheckedX));

    /// <summary>Your library was saved by a newer version of Omnishelf, so playtime isn't being saved. …</summary>
    public static string YourLibraryWasSavedByANewer => Get(nameof(YourLibraryWasSavedByANewer));

    /// <summary>Your play</summary>
    public static string YourPlay => Get(nameof(YourPlay));

    /// <summary>YOUR PLAY</summary>
    public static string YourPlayCaps => Get(nameof(YourPlayCaps));

    /// <summary>Your shelf</summary>
    public static string YourShelf => Get(nameof(YourShelf));

    /// <summary>Explore</summary>
    public static string Explore => Get(nameof(Explore));

    /// <summary>NEW TO YOU</summary>
    public static string NewToYou => Get(nameof(NewToYou));

    /// <summary>ALREADY ON YOUR SHELF</summary>
    public static string AlreadyOnYourShelf => Get(nameof(AlreadyOnYourShelf));

    /// <summary>Games you don't own, picked from what you play. Suggestions come from IGDB.</summary>
    public static string GamesYouDontOwnPickedFromWhatYouPlay => Get(nameof(GamesYouDontOwnPickedFromWhatYouPlay));

    /// <summary>Games you own with little or no playtime on record that fit what you play.</summary>
    public static string GamesYouOwnButHaventReallyPlayed => Get(nameof(GamesYouOwnButHaventReallyPlayed));

    /// <summary>Picked on this PC. Only each game's store ID and title are looked up, like covers; play ti…</summary>
    public static string ExplorePrivacyNote => Get(nameof(ExplorePrivacyNote));

    /// <summary>Explore needs Omnishelf's art server, which is turned off on this PC.</summary>
    public static string ExploreNeedsOmnishelfsArtServer => Get(nameof(ExploreNeedsOmnishelfsArtServer));

    /// <summary>Looking at {0} of {1} games…</summary>
    public static string LookingAtXOfXGames => Get(nameof(LookingAtXOfXGames));

    /// <summary>The art server asked Omnishelf to slow down. Looked at {0} of {1} games; trying again in about {2} min.</summary>
    public static string ArtServerBusyTryingAgainInAboutXMin => Get(nameof(ArtServerBusyTryingAgainInAboutXMin));

    /// <summary>The art server asked Omnishelf to slow down. Looked at {0} of {1} games; trying again in under a minute.</summary>
    public static string ArtServerBusyTryingAgainSoon => Get(nameof(ArtServerBusyTryingAgainSoon));

    /// <summary>Use the test art server</summary>
    public static string UseTheTestArtServer => Get(nameof(UseTheTestArtServer));

    /// <summary>Omnishelf's staging server gets new features first, so it may be down now and then. It receives the same details as the normal server.</summary>
    public static string TestArtServerExplain => Get(nameof(TestArtServerExplain));

    /// <summary>Art: test server</summary>
    public static string ArtTestServer => Get(nameof(ArtTestServer));

    /// <summary>Your taste: {0}</summary>
    public static string YourTasteX => Get(nameof(YourTasteX));

    /// <summary> · </summary>
    public static string DotSeparator => Get(nameof(DotSeparator));

    /// <summary> and </summary>
    public static string AndSeparator => Get(nameof(AndSeparator));

    /// <summary>Play a few games first. Explore learns from your play time and favourites.</summary>
    public static string PlaySomeGamesFirstExploreLearnsFrom => Get(nameof(PlaySomeGamesFirstExploreLearnsFrom));

    /// <summary>Turn on art downloads in Settings to get suggestions. Explore uses the same server as cove…</summary>
    public static string TurnOnArtDownloadsInSettingsTo => Get(nameof(TurnOnArtDownloadsInSettingsTo));

    /// <summary>Nothing to suggest yet. IGDB had no similar games for what you play.</summary>
    public static string NothingToSuggestYetIgdbHas => Get(nameof(NothingToSuggestYetIgdbHas));

    /// <summary>{0}. {1}</summary>
    public static string ExploreSuggestionNameX => Get(nameof(ExploreSuggestionNameX));

    /// <summary>{0}. {1}. {2}</summary>
    public static string ExploreSuggestionNameXX => Get(nameof(ExploreSuggestionNameXX));

    /// <summary>View on IGDB</summary>
    public static string ViewOnIgdb => Get(nameof(ViewOnIgdb));

    /// <summary>View {0} on IGDB (opens browser)</summary>
    public static string ViewXOnIgdb => Get(nameof(ViewXOnIgdb));

    /// <summary>Not interested</summary>
    public static string NotInterested => Get(nameof(NotInterested));

    /// <summary>Not interested in {0}</summary>
    public static string NotInterestedInX => Get(nameof(NotInterestedInX));

    /// <summary>Played only {0}</summary>
    public static string PlayedOnlyX => Get(nameof(PlayedOnlyX));

    /// <summary>Installed, never played</summary>
    public static string InstalledNeverPlayed => Get(nameof(InstalledNeverPlayed));

    /// <summary>Installed, no playtime yet</summary>
    public static string InstalledNoPlaytimeYet => Get(nameof(InstalledNoPlaytimeYet));

    /// <summary>Installed, playtime unknown</summary>
    public static string InstalledPlaytimeUnknown => Get(nameof(InstalledPlaytimeUnknown));

    /// <summary>Tracked for {0}</summary>
    public static string TrackedForX => Get(nameof(TrackedForX));

    /// <summary>Like {0}, which you've played for {1}</summary>
    public static string LikeXWhichYouvePlayedForX => Get(nameof(LikeXWhichYouvePlayedForX));

    /// <summary>Like {0}, one of your favourites</summary>
    public static string LikeXOneOfYourFavourites => Get(nameof(LikeXOneOfYourFavourites));

    /// <summary>From {0}, who made {1}</summary>
    public static string FromXWhoMadeX => Get(nameof(FromXWhoMadeX));

    /// <summary>Rated {0} on IGDB ({1} ratings)</summary>
    public static string RatedXOnIgdbXRatings => Get(nameof(RatedXOnIgdbXRatings));

    /// <summary>{0}, like most of what you play</summary>
    public static string XLikeMostOfWhatYouPlay => Get(nameof(XLikeMostOfWhatYouPlay));

    /// <summary>{0}, like some of what you play</summary>
    public static string XLikeSomeOfWhatYouPlay => Get(nameof(XLikeSomeOfWhatYouPlay));

    /// <summary>Similar to games you play</summary>
    public static string SimilarToGamesYouPlay => Get(nameof(SimilarToGamesYouPlay));

    /// <summary>Undo hiding {0}</summary>
    public static string UndoHidingX => Get(nameof(UndoHidingX));

    /// <summary>Mostly picked from {0}, one of your favourites.</summary>
    public static string MostlyPickedFromXOneOfYourFavourites => Get(nameof(MostlyPickedFromXOneOfYourFavourites));

    /// <summary>Mostly picked from {0}, which you've played for {1}.</summary>
    public static string MostlyPickedFromXXPlayed => Get(nameof(MostlyPickedFromXXPlayed));

    /// <summary>{0} game hidden from Explore</summary>
    public static string OneGameHiddenFromExplore => Get(nameof(OneGameHiddenFromExplore));

    /// <summary>{0} games hidden from Explore</summary>
    public static string XGamesHiddenFromExplore => Get(nameof(XGamesHiddenFromExplore));

    /// <summary>Hidden from Explore.</summary>
    public static string HiddenFromExplore => Get(nameof(HiddenFromExplore));

    /// <summary>Undo</summary>
    public static string Undo => Get(nameof(Undo));

    /// <summary>Show them again</summary>
    public static string ShowThemInExploreAgain => Get(nameof(ShowThemInExploreAgain));

    /// <summary>Show them in Explore again ({0})</summary>
    public static string XShowThemInExploreAgain => Get(nameof(XShowThemInExploreAgain));

    /// <summary>EXPLORE</summary>
    public static string ExploreCaps => Get(nameof(ExploreCaps));

    /// <summary>Accounts</summary>
    public static string Accounts => Get(nameof(Accounts));

    /// <summary>Optional. Sign in to a store to add the games your account owns to your library. You sign in on the…</summary>
    public static string OptionalSignInExplain => Get(nameof(OptionalSignInExplain));

    /// <summary>Games found on this PC that weren't in your last {0} scan. Sign in again for a new scan.</summary>
    public static string NewGamesFoundInXSignInAgain => Get(nameof(NewGamesFoundInXSignInAgain));

    /// <summary>Sign in…</summary>
    public static string SignIn => Get(nameof(SignIn));

    /// <summary>Sign in again…</summary>
    public static string SignInAgain => Get(nameof(SignInAgain));

    /// <summary>Sign in to {0}</summary>
    public static string SignInToX => Get(nameof(SignInToX));

    /// <summary>Forget the games imported from {0}</summary>
    public static string ForgetXImport => Get(nameof(ForgetXImport));

    /// <summary>Forget</summary>
    public static string Forget => Get(nameof(Forget));

    /// <summary>Sign-in is switched off for now</summary>
    public static string SignInIsSwitchedOffForNow => Get(nameof(SignInIsSwitchedOffForNow));

    /// <summary>Not signed in</summary>
    public static string NotSignedIn => Get(nameof(NotSignedIn));

    /// <summary>Imported 1 game on {1}</summary>
    public static string Imported1GameOnX => Get(nameof(Imported1GameOnX));

    /// <summary>Imported {0} games on {1}</summary>
    public static string ImportedXGamesOnY => Get(nameof(ImportedXGamesOnY));

    /// <summary>{0} is on this PC but wasn't in your last scan. Sign in again for a new scan.</summary>
    public static string N1NewGameSinceYourLastScan => Get(nameof(N1NewGameSinceYourLastScan));

    /// <summary>{0} games on this PC weren't in your last scan: {1}. Sign in again for a new scan.</summary>
    public static string XNewGamesSinceYourLastScan => Get(nameof(XNewGamesSinceYourLastScan));

    /// <summary>{0} and {1} more</summary>
    public static string XAndNMore => Get(nameof(XAndNMore));

    /// <summary>Imports owned games and playtime.</summary>
    public static string GogImportGives => Get(nameof(GogImportGives));

    /// <summary>Imports every game your Xbox account has played, Game Pass included, with minutes played. Uses the Xbox app's sign-in, which…</summary>
    public static string XboxImportGives => Get(nameof(XboxImportGives));

    /// <summary>Sign in on Microsoft's own page. It names the Xbox app, not Omnishelf: Omnishelf uses its sign-in to read your {0} game history…</summary>
    public static string SignInOnMicrosoftsPageForX => Get(nameof(SignInOnMicrosoftsPageForX));

    /// <summary>Couldn't sign in to {0}. Try again, or cancel.</summary>
    public static string CouldntSignInToX => Get(nameof(CouldntSignInToX));

    /// <summary>Reading your {0} games…</summary>
    public static string ReadingYourXGames => Get(nameof(ReadingYourXGames));

    /// <summary>Imports every game you bought, claimed or got in a bundle on itch.io, with an API key you make there. itch.io keeps no p</summary>
    public static string ItchImportGives => Get(nameof(ItchImportGives));

    /// <summary>Make an API key on {0}'s site, then paste it here. Omnishelf uses it once to read the games you own and doesn't keep it.</summary>
    public static string MakeAnApiKeyOnXThenPasteIt => Get(nameof(MakeAnApiKeyOnXThenPasteIt));

    /// <summary>Open {0}'s API keys page</summary>
    public static string OpenXsApiKeysPage => Get(nameof(OpenXsApiKeysPage));

    /// <summary>API key</summary>
    public static string ApiKey => Get(nameof(ApiKey));

    /// <summary>{0} API key</summary>
    public static string XApiKey => Get(nameof(XApiKey));

    /// <summary>Import games</summary>
    public static string ImportGames => Get(nameof(ImportGames));

    /// <summary>Show key</summary>
    public static string ShowKey => Get(nameof(ShowKey));

    /// <summary>Hide key</summary>
    public static string HideKey => Get(nameof(HideKey));

    /// <summary>That doesn't look like an API key from {0}.</summary>
    public static string ThatDoesntLookLikeAnXApiKey => Get(nameof(ThatDoesntLookLikeAnXApiKey));

    /// <summary>{0} didn't accept that key. Check it and try again.</summary>
    public static string XDidntAcceptThatKey => Get(nameof(XDidntAcceptThatKey));

    /// <summary>Imports owned games and playtime. Uses the Epic Games Launcher's sign-in, which Epic doesn't support for other apps.</summary>
    public static string UbisoftImportGives => Get(nameof(UbisoftImportGives));

    public static string ImportedPlaytimeFor1GameOnX => Get(nameof(ImportedPlaytimeFor1GameOnX));

    public static string ImportedPlaytimeForXGamesOnY => Get(nameof(ImportedPlaytimeForXGamesOnY));

    public static string ImportedPlaytimeForXGamesClosing => Get(nameof(ImportedPlaytimeForXGamesClosing));

    public static string SignInOnXsOwnPageForPlaytime => Get(nameof(SignInOnXsOwnPageForPlaytime));

    public static string ReadingYourXPlaytime => Get(nameof(ReadingYourXPlaytime));

    public static string EpicImportGives => Get(nameof(EpicImportGives));

    /// <summary>Imports owned games. Battle.net keeps no playtime there.</summary>
    public static string BattleNetImportGives => Get(nameof(BattleNetImportGives));

    /// <summary>Couldn't save the imported games: the data folder is busy or read-only.</summary>
    public static string CouldntSaveTheImportedGames => Get(nameof(CouldntSaveTheImportedGames));

    /// <summary>The sign-in window couldn't open. It needs Microsoft Edge WebView2, which comes with Windows 11 and…</summary>
    public static string TheSignInWindowCouldntOpen => Get(nameof(TheSignInWindowCouldntOpen));

    /// <summary>Page address</summary>
    public static string PageAddress => Get(nameof(PageAddress));

    /// <summary>Sign in on {0}'s own page. Omnishelf doesn't read what you type here: it reads your game list once,…</summary>
    public static string SignInOnXsOwnPage => Get(nameof(SignInOnXsOwnPage));

    /// <summary>Imported {0} games.</summary>
    public static string ImportedXGamesClosing => Get(nameof(ImportedXGamesClosing));

    /// <summary>Couldn't read your {0} games. {0} may have changed its sign-in or library pages. Nothing was saved…</summary>
    public static string CouldntReadYourXGames => Get(nameof(CouldntReadYourXGames));

    /// <summary>This isn't {0}'s sign-in page ({1}), so Omnishelf didn't open it.</summary>
    public static string ThisIsntXsSignInPage => Get(nameof(ThisIsntXsSignInPage));
    /// <summary>I own this</summary>
    public static string IOwnThis => Get(nameof(IOwnThis));

    /// <summary>I own {0}</summary>
    public static string IOwnX => Get(nameof(IOwnX));

    /// <summary>Marked as owned. Explore won't suggest it.</summary>
    public static string MarkedAsOwned => Get(nameof(MarkedAsOwned));

    /// <summary>Undo marking {0} as owned</summary>
    public static string UndoMarkingXAsOwned => Get(nameof(UndoMarkingXAsOwned));

    /// <summary>1 game you marked as owned in Explore</summary>
    public static string OneGameMarkedAsOwnedInExplore => Get(nameof(OneGameMarkedAsOwnedInExplore));

    /// <summary>{0} games you marked as owned in Explore</summary>
    public static string XGamesMarkedAsOwnedInExplore => Get(nameof(XGamesMarkedAsOwnedInExplore));

    /// <summary>Unmark them</summary>
    public static string UnmarkThem => Get(nameof(UnmarkThem));

    /// <summary>Unmark them ({0})</summary>
    public static string XUnmarkThem => Get(nameof(XUnmarkThem));

    /// <summary>Found from cloud saves on this PC, not installed</summary>
    public static string FoundFromCloudSavesNotInstalled => Get(nameof(FoundFromCloudSavesNotInstalled));

    /// <summary>Found from cloud saves on this PC, not installed · used by Install</summary>
    public static string FoundFromCloudSavesNotInstalledUsedByInstall => Get(nameof(FoundFromCloudSavesNotInstalledUsedByInstall));

    /// <summary>It may belong to another account on this PC. Install it in {0} to play.</summary>
    public static string NotInstalledFoundFromCloudSavesInstallItInX => Get(nameof(NotInstalledFoundFromCloudSavesInstallItInX));

    /// <summary>Found from cloud saves</summary>
    public static string FoundFromCloudSaves => Get(nameof(FoundFromCloudSaves));

    /// <summary>{0} · Found from cloud saves</summary>
    public static string XFoundFromCloudSaves => Get(nameof(XFoundFromCloudSaves));

    /// <summary>I OWN THIS</summary>
    public static string IOwnThisCaps => Get(nameof(IOwnThisCaps));

    /// <summary>Press Y to undo</summary>
    public static string PressYToUndo => Get(nameof(PressYToUndo));

    /// <summary>Press X to undo</summary>
    public static string PressXToUndo => Get(nameof(PressXToUndo));

    /// <summary>Create detection report…</summary>
    public static string CreateDetectionReportButton => Get(nameof(CreateDetectionReportButton));

    /// <summary>Save detection report</summary>
    public static string CreateDetectionReportTitle => Get(nameof(CreateDetectionReportTitle));

    /// <summary>Looking at every launcher that's turned on…</summary>
    public static string CreatingTheReport => Get(nameof(CreatingTheReport));

    /// <summary>A game missing or listed twice? Save a report of what each launcher showed and why.</summary>
    public static string ListsEachLauncherAndTheGamesFound => Get(nameof(ListsEachLauncherAndTheGamesFound));

    /// <summary>Report saved.</summary>
    public static string ReportSaved => Get(nameof(ReportSaved));


    /// <summary>Show in folder</summary>
    public static string ShowInFolder => Get(nameof(ShowInFolder));

    /// <summary>Launchers and accounts</summary>
    public static string LaunchersAndAccounts => Get(nameof(LaunchersAndAccounts));

    /// <summary>Display and startup</summary>
    public static string DisplayAndStartup => Get(nameof(DisplayAndStartup));

    /// <summary>Updates and about</summary>
    public static string UpdatesAndAbout => Get(nameof(UpdatesAndAbout));

    /// <summary>What shows and how</summary>
    public static string SettingsLibrarySummary => Get(nameof(SettingsLibrarySummary));

    /// <summary>1 found</summary>
    public static string SettingsLaunchersOneFound => Get(nameof(SettingsLaunchersOneFound));

    /// <summary>{0} found</summary>
    public static string SettingsLaunchersXFound => Get(nameof(SettingsLaunchersXFound));

    /// <summary>{0} · {1} imported</summary>
    public static string SettingsXImported => Get(nameof(SettingsXImported));

    /// <summary>Theme, TV mode, sign-in</summary>
    public static string SettingsDisplaySummary => Get(nameof(SettingsDisplaySummary));

    /// <summary>What goes online</summary>
    public static string SettingsPrivacySummary => Get(nameof(SettingsPrivacySummary));

    /// <summary>What the library shows, and how to take it to another PC.</summary>
    public static string SettingsLibraryLead => Get(nameof(SettingsLibraryLead));

    /// <summary>Where Omnishelf finds your games.</summary>
    public static string SettingsLaunchersLead => Get(nameof(SettingsLaunchersLead));

    /// <summary>How Omnishelf looks, and what happens when Windows starts.</summary>
    public static string SettingsDisplayLead => Get(nameof(SettingsDisplayLead));

    /// <summary>What Omnishelf reads, and what it sends.</summary>
    public static string SettingsPrivacyLead => Get(nameof(SettingsPrivacyLead));

    /// <summary>The version you're running, and where it comes from.</summary>
    public static string SettingsAboutLead => Get(nameof(SettingsAboutLead));

    /// <summary>Settings groups</summary>
    public static string SettingsGroupsName => Get(nameof(SettingsGroupsName));

    /// <summary>Settings</summary>
    public static string BackToSettings => Get(nameof(BackToSettings));

    /// <summary>Back to Settings</summary>
    public static string BackToSettingsName => Get(nameof(BackToSettingsName));

    /// <summary>WHAT SHOWS</summary>
    public static string KickerWhatShows => Get(nameof(KickerWhatShows));

    /// <summary>EXPLORE</summary>
    public static string KickerExplore => Get(nameof(KickerExplore));

    /// <summary>BACK UP OR MOVE</summary>
    public static string KickerBackUpOrMove => Get(nameof(KickerBackUpOrMove));

    /// <summary>LAUNCHERS ON THIS PC</summary>
    public static string KickerLaunchersOnThisPc => Get(nameof(KickerLaunchersOnThisPc));

    /// <summary>STORE ACCOUNTS</summary>
    public static string KickerStoreAccounts => Get(nameof(KickerStoreAccounts));

    /// <summary>TROUBLESHOOTING</summary>
    public static string KickerTroubleshooting => Get(nameof(KickerTroubleshooting));

    /// <summary>THEME</summary>
    public static string KickerTheme => Get(nameof(KickerTheme));

    /// <summary>TV MODE</summary>
    public static string KickerTvMode => Get(nameof(KickerTvMode));

    /// <summary>STARTUP AND CLOSING</summary>
    public static string KickerStartupAndClosing => Get(nameof(KickerStartupAndClosing));

    /// <summary>ART AND GAME INFO</summary>
    public static string KickerArtAndGameInfo => Get(nameof(KickerArtAndGameInfo));

    /// <summary>WEEKLY SUMMARY</summary>
    public static string KickerWeeklySummary => Get(nameof(KickerWeeklySummary));

    /// <summary>ALWAYS ON</summary>
    public static string KickerAlwaysOn => Get(nameof(KickerAlwaysOn));

    /// <summary>VERSION</summary>
    public static string KickerVersion => Get(nameof(KickerVersion));

    /// <summary>LICENCE</summary>
    public static string KickerLicence => Get(nameof(KickerLicence));

    /// <summary>Match Windows</summary>
    public static string ThemeMatchWindows => Get(nameof(ThemeMatchWindows));

    /// <summary>Light</summary>
    public static string ThemeLight => Get(nameof(ThemeLight));

    /// <summary>Dark</summary>
    public static string ThemeDark => Get(nameof(ThemeDark));

    /// <summary>Theme</summary>
    public static string ThemeName => Get(nameof(ThemeName));

    /// <summary>TV mode is always dark.</summary>
    public static string ThemeExplain => Get(nameof(ThemeExplain));

    /// <summary>1 game hidden from the library</summary>
    public static string HiddenGamesOne => Get(nameof(HiddenGamesOne));

    /// <summary>{0} games hidden from the library</summary>
    public static string HiddenGamesX => Get(nameof(HiddenGamesX));

    /// <summary>Show them</summary>
    public static string ShowHiddenGames => Get(nameof(ShowHiddenGames));

    /// <summary>Show the {0}</summary>
    public static string XShowHiddenGames => Get(nameof(XShowHiddenGames));

    /// <summary>Turn on start at sign-in to use this.</summary>
    public static string StartInTvNeedsBoth => Get(nameof(StartInTvNeedsBoth));

    /// <summary>Installed · your pick for Play</summary>
    public static string InstalledYourPickForPlay => Get(nameof(InstalledYourPickForPlay));

    /// <summary>Use for Play</summary>
    public static string UseForPlay => Get(nameof(UseForPlay));

    /// <summary>Use the {0} copy for Play</summary>
    public static string UseXCopyForPlay => Get(nameof(UseXCopyForPlay));

    /// <summary>Let Play choose</summary>
    public static string BackToAutomatic => Get(nameof(BackToAutomatic));

    /// <summary>Let Play choose which copy of {0} to use</summary>
    public static string LetPlayChooseXName => Get(nameof(LetPlayChooseXName));

    /// <summary>Play now uses the {0} copy of {1}.</summary>
    public static string PlayNowUsesXCopyOfX => Get(nameof(PlayNowUsesXCopyOfX));

    /// <summary>Play chooses the copy of {0} again: installed first, then the one played last.</summary>
    public static string PlayChoosesCopyOfXAgain => Get(nameof(PlayChoosesCopyOfXAgain));

    /// <summary>Couldn't save which copy of {0} Play uses: the library file couldn't be written.</summary>
    public static string CouldntSaveCopyForX => Get(nameof(CouldntSaveCopyForX));

    public static string NewOnPcCaps => Get(nameof(NewOnPcCaps));

    public static string ComingSoonCaps => Get(nameof(ComingSoonCaps));

    public static string OutInTheLast90DaysMostFollowed => Get(nameof(OutInTheLast90DaysMostFollowed));

    public static string DueInTheNextYearMostFollowed => Get(nameof(DueInTheNextYearMostFollowed));

    public static string CouldntGetThisListFromOmnishelfsArtServer => Get(nameof(CouldntGetThisListFromOmnishelfsArtServer));

    public static string NoNewXGamesRightNow => Get(nameof(NoNewXGamesRightNow));

    public static string NoUpcomingXGamesRightNow => Get(nameof(NoUpcomingXGamesRightNow));

    public static string NoXSuggestionsRightNow => Get(nameof(NoXSuggestionsRightNow));

    public static string NothingNewToShowRightNow => Get(nameof(NothingNewToShowRightNow));

    public static string NothingUpcomingToShowRightNow => Get(nameof(NothingUpcomingToShowRightNow));

    public static string FewerGenres => Get(nameof(FewerGenres));

    public static string MoreGenres => Get(nameof(MoreGenres));

    public static string AllGenres => Get(nameof(AllGenres));

    public static string ShowAllGenres => Get(nameof(ShowAllGenres));

    public static string ShowOnlyXGames => Get(nameof(ShowOnlyXGames));

    public static string ExploreListedNameXXX => Get(nameof(ExploreListedNameXXX));

    public static string DateNotAnnounced => Get(nameof(DateNotAnnounced));

    public static string QuarterXX => Get(nameof(QuarterXX));

    public static string OutX => Get(nameof(OutX));

    public static string ComingX => Get(nameof(ComingX));

    public static string FitsYourTasteX => Get(nameof(FitsYourTasteX));


    public static string XFollowingOnIgdb => Get(nameof(XFollowingOnIgdb));

    public static string ExploreForYou => Get(nameof(ExploreForYou));

    public static string ExploreViewNewLabel => Get(nameof(ExploreViewNewLabel));

    public static string ExploreUpcoming => Get(nameof(ExploreUpcoming));

    public static string ExploreViewName => Get(nameof(ExploreViewName));

    public static string GenreFilterName => Get(nameof(GenreFilterName));

    public static string SelectCaps => Get(nameof(SelectCaps));

    public static string XNoGames => Get(nameof(XNoGames));

    /// <summary>Preview builds always use the test server, which has the newest server features they need.</summary>
    public static string PreviewBuildsUseTestArtServer => Get(nameof(PreviewBuildsUseTestArtServer));

    /// <summary>Some of your games may be missing</summary>
    public static string SomeOfYourGamesMayBeMissing => Get(nameof(SomeOfYourGamesMayBeMissing));

    /// <summary>Sign in to {0} to add every game you own, with playtime. Optional; Omnishelf never stays signed in.</summary>
    public static string SignInToXToAddEveryGame => Get(nameof(SignInToXToAddEveryGame));

    /// <summary>Sign in to stores…</summary>
    public static string SignInToStoresEllipsis => Get(nameof(SignInToStoresEllipsis));

    /// <summary>Hide this tip</summary>
    public static string HideThisTip => Get(nameof(HideThisTip));

    /// <summary>Sign in to your stores from Settings on the desktop to add every game you own. Needs a keyboard and mouse once.</summary>
    public static string TvSignInTipText => Get(nameof(TvSignInTipText));

    /// <summary>HIDE TIP</summary>
    public static string HideTipCaps => Get(nameof(HideTipCaps));

    /// <summary>Only {0} games this PC has seen are listed. Sign in to {0} to add every game you own, with playtime.</summary>
    public static string OnlyXGamesThisPcHasSeen => Get(nameof(OnlyXGamesThisPcHasSeen));

    /// <summary>Sign in to {0}…</summary>
    public static string SignInToXEllipsis => Get(nameof(SignInToXEllipsis));

    /// <summary>No playtime yet. Sign in to {0} to bring yours in.</summary>
    public static string NoPlaytimeYetSignInToX => Get(nameof(NoPlaytimeYetSignInToX));

    /// <summary>{0} or {1}</summary>
    public static string XOrY => Get(nameof(XOrY));

    /// <summary>ACCESSIBILITY</summary>
    public static string KickerAccessibility => Get(nameof(KickerAccessibility));

    /// <summary>Accessibility display mode</summary>
    public static string AccessibleModeCheck => Get(nameof(AccessibleModeCheck));

    /// <summary>Bigger, higher-contrast and calmer, in desktop and TV mode. Change any part of it below.</summary>
    public static string AccessibleModeExplain => Get(nameof(AccessibleModeExplain));

    /// <summary>Size</summary>
    public static string UiSizeLabel => Get(nameof(UiSizeLabel));

    /// <summary>Size of everything</summary>
    public static string UiSizeName => Get(nameof(UiSizeName));

    /// <summary>100%</summary>
    public static string UiSize100 => Get(nameof(UiSize100));

    /// <summary>125%</summary>
    public static string UiSize125 => Get(nameof(UiSize125));

    /// <summary>150%</summary>
    public static string UiSize150 => Get(nameof(UiSize150));

    /// <summary>175%</summary>
    public static string UiSize175 => Get(nameof(UiSize175));

    /// <summary>High contrast</summary>
    public static string HighContrastCheck => Get(nameof(HighContrastCheck));

    /// <summary>Black or white surfaces, solid edges and stronger text.</summary>
    public static string HighContrastExplain => Get(nameof(HighContrastExplain));

    /// <summary>Windows has a contrast theme on, so Omnishelf uses high contrast too.</summary>
    public static string WindowsContrastOn => Get(nameof(WindowsContrastOn));

    /// <summary>Bold focus ring</summary>
    public static string StrongFocusCheck => Get(nameof(StrongFocusCheck));

    /// <summary>A thicker outline around what the keyboard or controller is on.</summary>
    public static string StrongFocusExplain => Get(nameof(StrongFocusExplain));

    /// <summary>Less motion</summary>
    public static string ReduceMotionCheck => Get(nameof(ReduceMotionCheck));

    /// <summary>No fades, zooms or shimmering placeholders.</summary>
    public static string ReduceMotionExplain => Get(nameof(ReduceMotionExplain));

    /// <summary>Windows animation effects are off, so Omnishelf keeps motion off too.</summary>
    public static string WindowsMotionOff => Get(nameof(WindowsMotionOff));

    /// <summary>Size 100 percent</summary>
    public static string UiSize100Name => Get(nameof(UiSize100Name));

    /// <summary>Size 125 percent</summary>
    public static string UiSize125Name => Get(nameof(UiSize125Name));

    /// <summary>Size 150 percent</summary>
    public static string UiSize150Name => Get(nameof(UiSize150Name));

    /// <summary>Size 175 percent</summary>
    public static string UiSize175Name => Get(nameof(UiSize175Name));

    /// <summary>VR</summary>
    public static string Vr => Get(nameof(Vr));

    /// <summary>VR</summary>
    public static string VrCaps => Get(nameof(VrCaps));

    /// <summary>VR ONLY</summary>
    public static string VrOnlyCaps => Get(nameof(VrOnlyCaps));

    /// <summary>VR only</summary>
    public static string VrOnlySpoken => Get(nameof(VrOnlySpoken));

    /// <summary>Play in VR</summary>
    public static string PlayInVr => Get(nameof(PlayInVr));

    /// <summary>Play {0} in VR, starts SteamVR</summary>
    public static string PlayXInVrStartsSteamVr => Get(nameof(PlayXInVrStartsSteamVr));

    /// <summary>Starts SteamVR</summary>
    public static string StartsSteamVr => Get(nameof(StartsSteamVr));

    /// <summary>Start SteamVR</summary>
    public static string StartSteamVr => Get(nameof(StartSteamVr));

    /// <summary>SteamVR</summary>
    public static string SteamVr => Get(nameof(SteamVr));

    /// <summary>Steam Big Picture</summary>
    public static string SteamBigPicture => Get(nameof(SteamBigPicture));

    /// <summary>Apps</summary>
    public static string Apps => Get(nameof(Apps));

    /// <summary>APPS</summary>
    public static string AppsCaps => Get(nameof(AppsCaps));

    /// <summary>Back here when you close it</summary>
    public static string BackHereWhenYouCloseIt => Get(nameof(BackHereWhenYouCloseIt));

    /// <summary>For your headset</summary>
    public static string ForYourHeadset => Get(nameof(ForYourHeadset));

    /// <summary>Games that Steam marks as working with a headset. Play in VR starts SteamVR first.</summary>
    public static string VrGamesNote => Get(nameof(VrGamesNote));

    /// <summary>A VR headset. SteamVR opens first and tells you if it can't find one.</summary>
    public static string AVrHeadsetSteamVrOpensFirst => Get(nameof(AVrHeadsetSteamVrOpensFirst));

    /// <summary>Works with or without a headset. Play starts it on screen; Play in VR starts SteamVR first.</summary>
    public static string WorksWithOrWithoutAHeadset => Get(nameof(WorksWithOrWithoutAHeadset));

    /// <summary>Needs</summary>
    public static string Needs => Get(nameof(Needs));

    /// <summary>VR · {0}</summary>
    public static string VrDotX => Get(nameof(VrDotX));

    /// <summary>VR, {0} games</summary>
    public static string VrXGames => Get(nameof(VrXGames));

    /// <summary>Opening {0}…</summary>
    public static string OpeningX => Get(nameof(OpeningX));

    /// <summary>{0} didn't open. Is Steam installed? Open Steam and try again.</summary>
    public static string XDidntOpenIsSteamInstalled => Get(nameof(XDidntOpenIsSteamInstalled));

    /// <summary>Starting {0} in VR</summary>
    public static string StartingXInVr => Get(nameof(StartingXInVr));

    /// <summary>SteamVR opens first. Put on your headset; if SteamVR can't find it, it says so in its own window.</summary>
    public static string SteamVrOpensFirstPutOnYourHeadset => Get(nameof(SteamVrOpensFirstPutOnYourHeadset));

    /// <summary>No VR games yet. Games Steam marks as working with a headset show here.</summary>
    public static string NoVrGamesYet => Get(nameof(NoVrGamesYet));

    /// <summary>{0} · back here when you close it</summary>
    public static string XBackHereWhenYouCloseIt => Get(nameof(XBackHereWhenYouCloseIt));

    /// <summary>VR ({0})</summary>
    public static string VrX => Get(nameof(VrX));

    /// <summary>PLAY IN VR</summary>
    public static string PlayInVrCaps => Get(nameof(PlayInVrCaps));

    /// <summary>OPEN</summary>
    public static string OpenCaps => Get(nameof(OpenCaps));

    /// <summary>SHIFT</summary>
    public static string ShiftCaps => Get(nameof(ShiftCaps));

    /// <summary>Shift</summary>
    public static string Shift => Get(nameof(Shift));

    /// <summary>ABC</summary>
    public static string LettersKey => Get(nameof(LettersKey));

    /// <summary>&amp;123</summary>
    public static string SymbolsKey => Get(nameof(SymbolsKey));

    /// <summary>Letters</summary>
    public static string Letters => Get(nameof(Letters));

    /// <summary>Symbols</summary>
    public static string Symbols => Get(nameof(Symbols));

    /// <summary>SPACE</summary>
    public static string SpaceCaps => Get(nameof(SpaceCaps));

    /// <summary>Space</summary>
    public static string Space => Get(nameof(Space));

    /// <summary>DELETE</summary>
    public static string DeleteCaps => Get(nameof(DeleteCaps));

    /// <summary>Delete</summary>
    public static string Delete => Get(nameof(Delete));

    /// <summary>DONE</summary>
    public static string DoneCaps => Get(nameof(DoneCaps));

    /// <summary>TYPE</summary>
    public static string TypeCaps => Get(nameof(TypeCaps));

    /// <summary>CLOSE KEYBOARD</summary>
    public static string CloseKeyboardCaps => Get(nameof(CloseKeyboardCaps));

    /// <summary>On-screen keyboard</summary>
    public static string OnScreenKeyboard => Get(nameof(OnScreenKeyboard));

    /// <summary>LT</summary>
    public static string LT => Get(nameof(LT));

    /// <summary>Display {0}</summary>
    public static string DisplayX => Get(nameof(DisplayX));

    /// <summary>{0} × {1}</summary>
    public static string XByY => Get(nameof(XByY));

    /// <summary>{0} Hz</summary>
    public static string XHz => Get(nameof(XHz));

    /// <summary>PC screen only</summary>
    public static string ScreensPcOnly => Get(nameof(ScreensPcOnly));

    /// <summary>Duplicate</summary>
    public static string ScreensDuplicate => Get(nameof(ScreensDuplicate));

    /// <summary>Extend</summary>
    public static string ScreensExtend => Get(nameof(ScreensExtend));

    /// <summary>Second screen only</summary>
    public static string ScreensSecondOnly => Get(nameof(ScreensSecondOnly));

    /// <summary>Leaving TV mode puts the desktop back to {0} × {1} at {2} Hz.</summary>
    public static string LeavingTvPutsBackX => Get(nameof(LeavingTvPutsBackX));

    /// <summary>Leaving TV mode puts the desktop's own screen settings back.</summary>
    public static string LeavingTvPutsBackTheDesktop => Get(nameof(LeavingTvPutsBackTheDesktop));

    /// <summary>Nothing changed: Omnishelf couldn't save a way back first.</summary>
    public static string CouldntSaveAWayBack => Get(nameof(CouldntSaveAWayBack));

    /// <summary>Windows didn't accept that screen setting, so nothing changed.</summary>
    public static string WindowsDidntAcceptThatScreenSetting => Get(nameof(WindowsDidntAcceptThatScreenSetting));

    /// <summary>If you can't see this, wait: it goes back in 1 second.</summary>
    public static string GoesBackInOneSecond => Get(nameof(GoesBackInOneSecond));

    /// <summary>If you can't see this, wait: it goes back in {0} seconds.</summary>
    public static string GoesBackInXSeconds => Get(nameof(GoesBackInXSeconds));

    /// <summary>Muted</summary>
    public static string Muted => Get(nameof(Muted));

    /// <summary>Default sound output</summary>
    public static string DefaultSoundOutput => Get(nameof(DefaultSoundOutput));

    /// <summary>Battery full</summary>
    public static string BatteryFull => Get(nameof(BatteryFull));

    /// <summary>Battery about half</summary>
    public static string BatteryMedium => Get(nameof(BatteryMedium));

    /// <summary>Battery low</summary>
    public static string BatteryLow => Get(nameof(BatteryLow));

    /// <summary>Battery almost empty</summary>
    public static string BatteryEmpty => Get(nameof(BatteryEmpty));

    /// <summary>Connected</summary>
    public static string WiredOrNoBattery => Get(nameof(WiredOrNoBattery));

    /// <summary>No controller found</summary>
    public static string NoControllerFound => Get(nameof(NoControllerFound));

    /// <summary>All settings</summary>
    public static string AllSettings => Get(nameof(AllSettings));

    /// <summary>Bluetooth</summary>
    public static string Bluetooth => Get(nameof(Bluetooth));

    /// <summary>Turn it on or off, and see what's connected</summary>
    public static string BluetoothCaption => Get(nameof(BluetoothCaption));

    /// <summary>CHANGE</summary>
    public static string ChangeCaps => Get(nameof(ChangeCaps));

    /// <summary>Controller</summary>
    public static string Controller => Get(nameof(Controller));

    /// <summary>Game Bar, Game Mode and captures</summary>
    public static string GameBarAndCaptures => Get(nameof(GameBarAndCaptures));

    /// <summary>Go back</summary>
    public static string GoBack => Get(nameof(GoBack));

    /// <summary>HDR</summary>
    public static string Hdr => Get(nameof(Hdr));

    /// <summary>Brighter, richer colour in games that support it</summary>
    public static string HdrCaption => Get(nameof(HdrCaption));

    /// <summary>Keep</summary>
    public static string Keep => Get(nameof(Keep));

    /// <summary>Keep these screen settings?</summary>
    public static string KeepTheseScreenSettings => Get(nameof(KeepTheseScreenSettings));

    /// <summary>Night light</summary>
    public static string NightLight => Get(nameof(NightLight));

    /// <summary>Off</summary>
    public static string Off => Get(nameof(Off));

    /// <summary>On</summary>
    public static string On => Get(nameof(On));

    /// <summary>Only while in TV mode</summary>
    public static string OnlyWhileInTvMode => Get(nameof(OnlyWhileInTvMode));

    /// <summary>Opens Windows Bluetooth settings on this screen</summary>
    public static string OpensWindowsBluetoothSettings => Get(nameof(OpensWindowsBluetoothSettings));

    /// <summary>Opens Windows display settings on this screen</summary>
    public static string OpensWindowsDisplaySettings => Get(nameof(OpensWindowsDisplaySettings));

    /// <summary>Pair a controller or headset</summary>
    public static string PairAControllerOrHeadset => Get(nameof(PairAControllerOrHeadset));

    /// <summary>Playing on {0}. Choose another in Windows Settings.</summary>
    public static string PlayingOnX => Get(nameof(PlayingOnX));

    /// <summary>Quick settings</summary>
    public static string QuickSettings => Get(nameof(QuickSettings));

    /// <summary>Quick settings and power</summary>
    public static string QuickSettingsAndPower => Get(nameof(QuickSettingsAndPower));

    /// <summary>QUICK SETTINGS</summary>
    public static string QuickSettingsCaps => Get(nameof(QuickSettingsCaps));

    /// <summary>Refresh rate</summary>
    public static string RefreshRate => Get(nameof(RefreshRate));

    /// <summary>Higher is smoother in games that can keep up</summary>
    public static string RefreshRateCaption => Get(nameof(RefreshRateCaption));

    /// <summary>Resolution</summary>
    public static string Resolution => Get(nameof(Resolution));

    /// <summary>Games can still choose their own</summary>
    public static string ResolutionCaption => Get(nameof(ResolutionCaption));

    /// <summary>Scale, night light and more</summary>
    public static string ScaleNightLightAndMore => Get(nameof(ScaleNightLightAndMore));

    /// <summary>What Windows needs so this PC starts straight into TV mode</summary>
    public static string SetUpAConsoleStartCaption => Get(nameof(SetUpAConsoleStartCaption));

    /// <summary>SETTINGS</summary>
    public static string SettingsCaps => Get(nameof(SettingsCaps));

    /// <summary>Sleep and power</summary>
    public static string SleepAndPower => Get(nameof(SleepAndPower));

    /// <summary>Sound output</summary>
    public static string SoundOutput => Get(nameof(SoundOutput));

    /// <summary>Controllers</summary>
    public static string TvControllers => Get(nameof(TvControllers));

    /// <summary>Xbox-style controllers on USB, Bluetooth or the Xbox Wireless Adapter.</summary>
    public static string TvControllersLead => Get(nameof(TvControllersLead));

    /// <summary>Display</summary>
    public static string TvDisplay => Get(nameof(TvDisplay));

    /// <summary>TV mode</summary>
    public static string TvModeCategory => Get(nameof(TvModeCategory));

    /// <summary>How TV mode starts and ends.</summary>
    public static string TvModeLead => Get(nameof(TvModeLead));

    /// <summary>These open the Windows Settings page on this screen. Close it to come back.</summary>
    public static string TvMoreLead => Get(nameof(TvMoreLead));

    /// <summary>More Windows settings</summary>
    public static string TvMoreWindowsSettings => Get(nameof(TvMoreWindowsSettings));

    /// <summary>Network and Bluetooth</summary>
    public static string TvNetworkAndBluetooth => Get(nameof(TvNetworkAndBluetooth));

    /// <summary>These open the Windows Settings page on this screen. Close it to come back.</summary>
    public static string TvNetworkLead => Get(nameof(TvNetworkLead));

    /// <summary>Sound</summary>
    public static string TvSound => Get(nameof(TvSound));

    /// <summary>What you hear on this PC.</summary>
    public static string TvSoundLead => Get(nameof(TvSoundLead));

    /// <summary>Volume</summary>
    public static string Volume => Get(nameof(Volume));

    /// <summary>Left and right change it; A mutes</summary>
    public static string VolumeCaption => Get(nameof(VolumeCaption));

    /// <summary>Which screens</summary>
    public static string WhichScreens => Get(nameof(WhichScreens));

    /// <summary>Like Windows + P: show the desktop on one screen or both</summary>
    public static string WhichScreensCaption => Get(nameof(WhichScreensCaption));

    /// <summary>Wi-Fi</summary>
    public static string WiFi => Get(nameof(WiFi));

    /// <summary>Networks and passwords</summary>
    public static string WiFiCaption => Get(nameof(WiFiCaption));

    /// <summary>Windows didn't say which screen this is, so the screen settings can't be changed here.</summary>
    public static string WindowsDidntSayWhichScreen => Get(nameof(WindowsDidntSayWhichScreen));

    /// <summary>Windows + P also switches screens at any time.</summary>
    public static string WindowsPAlsoSwitchesScreens => Get(nameof(WindowsPAlsoSwitchesScreens));

    /// <summary>Windows Settings ↗</summary>
    public static string WindowsSettingsLink => Get(nameof(WindowsSettingsLink));

    /// <summary>Windows Update</summary>
    public static string WindowsUpdate => Get(nameof(WindowsUpdate));

    /// <summary>{0} · {1}</summary>
    public static string XAtY => Get(nameof(XAtY));

    /// <summary>{0} · changes take effect at once, and go back in {1} seconds unless you keep them.</summary>
    public static string XChangesGoBack => Get(nameof(XChangesGoBack));

    /// <summary>CLOSE</summary>
    public static string CloseCaps => Get(nameof(CloseCaps));

    /// <summary>GO BACK</summary>
    public static string GoBackCaps => Get(nameof(GoBackCaps));

    /// <summary>Accessibility</summary>
    public static string TvAccessibility => Get(nameof(TvAccessibility));

    /// <summary>Turns on everything below</summary>
    public static string TvAccessibleModeCaption => Get(nameof(TvAccessibleModeCaption));

    public static string StrongMatch => Get(nameof(StrongMatch));

    public static string GoodMatch => Get(nameof(GoodMatch));

    public static string SomeMatch => Get(nameof(SomeMatch));

    public static string OutsideYourUsual => Get(nameof(OutsideYourUsual));

    public static string XMatchXOf5 => Get(nameof(XMatchXOf5));

    public static string MatchedOnX => Get(nameof(MatchedOnX));

    /// <summary>Matched on</summary>
    public static string MatchedOn => Get(nameof(MatchedOn));

    public static string SentenceBreak => Get(nameof(SentenceBreak));

    public static string CriterionPlaytime => Get(nameof(CriterionPlaytime));

    public static string CriterionGenre => Get(nameof(CriterionGenre));

    public static string CriterionDeveloper => Get(nameof(CriterionDeveloper));

    public static string CriterionTheme => Get(nameof(CriterionTheme));

    public static string CriterionRating => Get(nameof(CriterionRating));

    public static string XWhichYouRarelyPlay => Get(nameof(XWhichYouRarelyPlay));

    public static string NotMuchLikeWhatYouPlay => Get(nameof(NotMuchLikeWhatYouPlay));

    public static string ExploreOrderName => Get(nameof(ExploreOrderName));

    public static string OrderMostFollowed => Get(nameof(OrderMostFollowed));

    public static string OrderBestMatch => Get(nameof(OrderBestMatch));

    public static string OrderCapsBestMatch => Get(nameof(OrderCapsBestMatch));

    public static string OrderCapsMostFollowed => Get(nameof(OrderCapsMostFollowed));

    public static string OutInTheLast90DaysBestMatch => Get(nameof(OutInTheLast90DaysBestMatch));

    public static string DueInTheNextYearBestMatch => Get(nameof(DueInTheNextYearBestMatch));

    public static string OneGameHasNoGenreInfoYet => Get(nameof(OneGameHasNoGenreInfoYet));

    public static string XGamesHaveNoGenreInfoYet => Get(nameof(XGamesHaveNoGenreInfoYet));

    public static string NoXGamesFromX => Get(nameof(NoXGamesFromX));

    public static string NoXGames => Get(nameof(NoXGames));

    public static string ClearFilters => Get(nameof(ClearFilters));

    public static string TurnOnCoverArtToFilterByGenre => Get(nameof(TurnOnCoverArtToFilterByGenre));

    public static string OpenPrivacySettings => Get(nameof(OpenPrivacySettings));

    public static string FilterCaps => Get(nameof(FilterCaps));
    /// <summary>{0}, preview</summary>
    public static string XPreview => Get(nameof(XPreview));

    /// <summary>Epic's new launcher isn't tested on many PCs yet, so some games may be missing.</summary>
    public static string PreviewLauncherExplain => Get(nameof(PreviewLauncherExplain));

    /// <summary>Not tested on many PCs yet. If sign-in fails, nothing is saved and the reason shows here.</summary>
    public static string PreviewSignInExplain => Get(nameof(PreviewSignInExplain));
    /// <summary>Report a problem ↗</summary>
    public static string ReportAProblemButton => Get(nameof(ReportAProblemButton));

    /// <summary>Opens a GitHub issue with your Omnishelf and Windows versions and each launcher's status filled in…</summary>
    public static string ReportAProblemExplain => Get(nameof(ReportAProblemExplain));

    /// <summary>Read the full privacy policy ↗</summary>
    public static string ReadTheFullPrivacyPolicy => Get(nameof(ReadTheFullPrivacyPolicy));

    /// <summary>NOW PLAYING</summary>
    public static string NowPlayingCaps => Get(nameof(NowPlayingCaps));

    /// <summary>This session {0}</summary>
    public static string ThisSessionX => Get(nameof(ThisSessionX));

    /// <summary>Hold View + Menu to come back here.</summary>
    public static string HoldViewMenuToComeBack => Get(nameof(HoldViewMenuToComeBack));

    /// <summary>Controller shortcut to return to Omnishelf</summary>
    public static string ComeBackShortcut => Get(nameof(ComeBackShortcut));

    /// <summary>During a game Omnishelf started, hold View + Menu for 1.5 seconds to come back here. Some anti-cheat software may notice the key Omnishelf sends to do this.</summary>
    public static string ComeBackShortcutCaption => Get(nameof(ComeBackShortcutCaption));

    /// <summary>BACK TO GAME</summary>
    public static string BackToGameCaps => Get(nameof(BackToGameCaps));

    /// <summary>4. Come back from a game</summary>
    public static string N4ComeBackFromAGame => Get(nameof(N4ComeBackFromAGame));

    /// <summary>During a game Omnishelf started, hold View + Menu for 1.5 seconds. Omnishelf comes back with the game still running; A or B goes back to it.</summary>
    public static string HoldViewMenuForASecondAndAHalf => Get(nameof(HoldViewMenuForASecondAndAHalf));

    /// <summary>On sale</summary>
    public static string ExploreOnSale => Get(nameof(ExploreOnSale));

    /// <summary>ON SALE NOW</summary>
    public static string OnSaleNowCaps => Get(nameof(OnSaleNowCaps));

    /// <summary>Games picked for you that are discounted right now, best match first. Prices come from IsThereAnyDeal, for your region.</summary>
    public static string PickedForYouOnSale => Get(nameof(PickedForYouOnSale));

    /// <summary>To check prices, only the suggested games' IGDB IDs and your Windows region are sent; play time never leaves your PC.</summary>
    public static string SalePrivacyNote => Get(nameof(SalePrivacyNote));

    /// <summary>Nothing to check yet. Once For you has suggestions, the ones on sale show here.</summary>
    public static string SaleNeedsSuggestions => Get(nameof(SaleNeedsSuggestions));

    /// <summary>None of your suggested games are on sale right now. Prices are checked again every hour.</summary>
    public static string NoneOnSaleRightNow => Get(nameof(NoneOnSaleRightNow));

    /// <summary>No {0} games on sale right now.</summary>
    public static string NoXGamesOnSaleRightNow => Get(nameof(NoXGamesOnSaleRightNow));

    /// <summary>Sale prices aren't available from Omnishelf's art server yet.</summary>
    public static string SalePricesNotAvailable => Get(nameof(SalePricesNotAvailable));

    /// <summary>Couldn't get sale prices from Omnishelf's art server. It tries again next time you open On sale.</summary>
    public static string CouldntGetSalePrices => Get(nameof(CouldntGetSalePrices));

    /// <summary>Turn on art downloads in Settings to see sale prices. They come through the same server as covers.</summary>
    public static string TurnOnArtDownloadsForSales => Get(nameof(TurnOnArtDownloadsForSales));

    /// <summary>−{0}%</summary>
    public static string SaleCutX => Get(nameof(SaleCutX));

    /// <summary>{0} at {1}</summary>
    public static string SalePriceAtX => Get(nameof(SalePriceAtX));

    /// <summary>was {0}</summary>
    public static string WasX => Get(nameof(WasX));

    /// <summary>Ends {0}</summary>
    public static string EndsX => Get(nameof(EndsX));

    /// <summary>Ends today</summary>
    public static string EndsToday => Get(nameof(EndsToday));

    /// <summary>Lowest price ever</summary>
    public static string LowestPriceEver => Get(nameof(LowestPriceEver));

    /// <summary>View deal</summary>
    public static string ViewDeal => Get(nameof(ViewDeal));

    /// <summary>View the {0} deal at {1} (opens browser)</summary>
    public static string ViewDealForXAtX => Get(nameof(ViewDealForXAtX));

    /// <summary>{0}% off</summary>
    public static string XPercentOff => Get(nameof(XPercentOff));

    /// <summary>lowest price ever</summary>
    public static string LowestPriceEverSpoken => Get(nameof(LowestPriceEverSpoken));

    /// <summary>ends {0}</summary>
    public static string EndsXSpoken => Get(nameof(EndsXSpoken));

    /// <summary>ends today</summary>
    public static string EndsTodaySpoken => Get(nameof(EndsTodaySpoken));

    /// <summary>Open Omnishelf on the desktop to buy</summary>
    public static string OpenOnTheDesktopToBuy => Get(nameof(OpenOnTheDesktopToBuy));
}
