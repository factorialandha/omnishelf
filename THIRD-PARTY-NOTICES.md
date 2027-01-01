# Third-party notices

## Code provenance

No third-party source code is copied in this release. The detection code was written for this
project from the file locations, formats and launch commands described in the project's research
report and the launchers' public file layouts. When code or data is ported from Playnite or
PlayniteExtensions (MIT), its notice goes below and the ported class names its source file in a
comment.

Ported data: the Rockstar Games title list in `rules/omnishelf-rules.json` (title IDs, names and
executables) and the Amazon Games and Rockstar launch commands come from PlayniteExtensions'
`RockstarGamesLibrary/RockstarGames.cs` and `AmazonGamesLibrary` (notice below). The itch.io
database layout follows butler's models (github.com/itchio/butler, MIT); no butler code is used.

Optional store sign-in (Xbox, Epic Games, GOG and Battle.net) uses the library endpoints and the
Battle.net account title IDs that PlayniteExtensions' XboxLibrary, EpicLibrary, GogLibrary and
BattleNetLibrary use (`XboxAccountClient.cs`, `EpicAccountClient.cs`, `GogAccountClient.cs`,
`BattleNetAccountClient.cs`, `BattleNetGames.cs`); the
code is written for this project (notice below). Epic sign-in uses the Epic Games Launcher's public
OAuth client, which the signed rules bundle carries, as EpicLibrary does. Xbox sign-in uses the Xbox
app's public Microsoft account client ID from the same bundle (not Playnite's own). Ubisoft sign-in uses
Ubisoft Connect's public app ID from the same bundle; its code is written for this project.

### PlayniteExtensions (MIT)

Copyright (c) 2020 Josef Nemec

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
associated documentation files (the "Software"), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish, distribute,
sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

GPL-licensed projects (GameFinder, Heroic Games Launcher, Legendary) are never copied.

## Cover art and game data

Cover art comes through Omnishelf's server from IGDB (igdb.com, a Twitch service) and from the
Steam store's public images. The art belongs to the games' publishers and is shown only to
identify each game in your library. Omnishelf isn't affiliated with or endorsed by IGDB, Twitch,
Valve or any launcher, and their names are used only to say which launcher a game comes from.

## Dependencies

| Package | Licence | Used for |
| --- | --- | --- |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | MIT | Desktop UI |
| CommunityToolkit.Mvvm | MIT | View models |
| Avalonia.Controls.WebView 12.1.2 | MIT | Store sign-in window (uses the Microsoft Edge WebView2 runtime that Windows provides; none is shipped) |
| Microsoft.Web.WebView2 1.0.4370.26 (Core API and WebView2Loader) | BSD-3-Clause | Locking the sign-in window down (downloads, permissions, autofill off) |
| Velopack 1.2.161 (and its Update.exe / Setup.exe stubs) | MIT | Installer and auto-update |
| xunit.v3 (tests only) | Apache-2.0 | Tests |
| Microsoft.Data.Sqlite 10.0.15 | MIT | Library database (ADO.NET provider) |
| SQLitePCLRaw.bundle_e_sqlite3, .core, .provider.e_sqlite3, .lib.e_sqlite3 2.1.13 | Apache-2.0 | SQLite bindings and native packaging |
| SQLite (native e_sqlite3, bundled by SQLitePCLRaw.lib.e_sqlite3) | Public domain | Database engine |
| IBM Plex Sans, IBM Plex Sans Condensed (TTF, from github.com/IBM/plex) | SIL OFL 1.1 | UI typefaces |

### SQLitePCLRaw (Apache-2.0)

Copyright 2014-2024 SourceGear, LLC. Licensed under the Apache License, Version 2.0
(https://www.apache.org/licenses/LICENSE-2.0). Distributed on an "AS IS" basis, without
warranties or conditions of any kind. Omnishelf ships its packages unmodified.

### IBM Plex fonts (SIL OFL 1.1)

Copyright © 2017 IBM Corp. with Reserved Font Name "Plex". IBM Plex Sans Regular and SemiBold and
IBM Plex Sans Condensed SemiBold are embedded unmodified in the app. The full licence
ships next to them in src/Omnishelf.App/Assets/Fonts/OFL.txt; the fonts are not sold on their own.

Taken from github.com/IBM/plex at commit 2e90fe366fdc27c12682db13e5aa20ded3d90908
(packages/plex-sans and packages/plex-sans-condensed, fonts/complete/ttf). To check they are unmodified,
compare these SHA-256 hashes with the files at that commit:

| File | Font version | SHA-256 |
| --- | --- | --- |
| Sans/IBMPlexSans-Regular.ttf | 3.006 | b47ebd72b5ce53b60f909033ff84d6fc12358cc147e2981f8c321ad3f36246b6 |
| Sans/IBMPlexSans-SemiBold.ttf | 3.006 | c51119b25f4a296da2b66edf3201b9aa1735091ed7efc1fca0313346f3851a4d |
| Condensed/IBMPlexSansCondensed-SemiBold.ttf | 3.001 | c5d85e6e8075be17966fe8dfc9ad7d735953af73883e3027d89cefe92b4af762 |

### SQLite

The native e_sqlite3 library is built from SQLite, which its authors have dedicated to the public
domain (https://www.sqlite.org/copyright.html).

Keep SQLitePCLRaw and e_sqlite3 on the dependency update list: they carry native SQLite and its fixes.
