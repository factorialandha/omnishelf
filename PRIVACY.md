# Omnishelf privacy policy

Omnishelf is a game launcher that runs on your PC. It reads the files your launchers keep (Steam, Epic
Games, GOG, Xbox, EA, Ubisoft, Battle.net, Amazon, itch.io, Riot and Rockstar) to list your games, and it
keeps your library, playtime and settings in `%LOCALAPPDATA%\Omnishelf` on your PC. It has no account,
no advertising and no tracking. Nothing below is sold or shared with anyone.

This page lists everything Omnishelf sends over the internet. Settings > Privacy in the app describes the
same things and lets you turn off the ones that are optional.

## What goes online

**Cover art and game info** (on unless you turn off "Download cover art and game info").
Omnishelf asks its own server for covers, a game page's description, screenshots and details, and for
Explore suggestions. Each request carries the launcher, the game's store ID and, for some launchers,
the game's title. Explore sends up to 20 games' IDs and titles in one request; this also runs in the
background after a scan, so the library's genre filter fills in without opening Explore. Your playtime, paths,
account names and anything else about you never leave your PC. Explore's New and Upcoming lists send
only which list you're viewing and, if you picked one, a genre number. Explore's On sale view sends the IGDB IDs of up
to 30 games Explore suggested and your Windows region (a two-letter country code, because prices differ by
country); the server asks IsThereAnyDeal for their current prices and keeps those prices, shared by everyone,
for an hour.
The server runs on Cloudflare Workers and looks games up on IGDB (run by Twitch) or the Steam store, and prices on IsThereAnyDeal. It
keeps the covers and game info it finds, stored by game and shared by everyone. It doesn't keep anything
per user. It uses your IP address only to limit how many requests one address can make, and request logging
is off.

**Updates.** Omnishelf checks this repository's GitHub releases for a newer version about every six
hours and downloads it from there. GitHub sees the request as it would from a browser. Every update is
checked for Omnishelf's signature before it's installed.

**Detection updates.** A small signed file from the same GitHub releases that teaches Omnishelf about
launcher changes without a new version. It is checked for Omnishelf's signature before it's used.

**A weekly summary** (off unless you turn it on). Once a week Omnishelf sends its server the Omnishelf and
Windows versions, which launchers are installed with a rough game count, which settings are on, and counts
of failed scans, launchers whose game list couldn't be read, failed launches and crashes. It carries no ID, game names, paths or account names. Settings
shows you the exact text before it's sent. The server keeps only the counts, and not your IP address.

**Store sign-in** (only if you sign in, in Settings > Launchers and accounts). You sign in on the store's
own page in a private window. Omnishelf reads your list of owned games once from the store's read-only
library pages, keeps only that list on your PC, and then forgets the sign-in. For itch.io you paste an API
key you made on itch.io instead; it is used once and not kept. For Ubisoft it reads only the time played for the
Ubisoft games already in your library; it takes the short-lived session Ubisoft's page receives, uses it for that and
forgets it. Nothing about your account is sent to
Omnishelf's server.

**Report a problem** (only when you click it). Opens a new GitHub issue in your browser with your
Omnishelf and Windows versions and each launcher's status filled in. You see everything before you submit
it, and nothing is sent unless you do.

## What Omnishelf never does

- Read launcher passwords, login tokens or account files. These are blocked in the code, and the EA app's
  encrypted files are never decrypted.
- Change any launcher's files or settings. Play and Install hand the game over to its launcher, which goes
  online on its own terms.
- Send your library, playtime or anything identifying you to Omnishelf's server.

## Removing your data

Uninstalling Omnishelf keeps `%LOCALAPPDATA%\Omnishelf` so a reinstall keeps your library. Delete that
folder to remove everything Omnishelf stored. Nothing about you is kept on the server to delete.

## Questions

Open an issue in this repository.
