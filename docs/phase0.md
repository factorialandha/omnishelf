# Phase 0: detection on a real PC

Goal: confirm every source's paths and launch plan on a real Windows install, and collect
fixtures for the tests.

## Run

1. `dotnet run --project tools/Omnishelf.Probe -c Release -- --json probe-report.json`
2. For each launcher, check the listed games match what the launcher shows as installed.
3. Launch one game per launcher: `... -- --launch <source> <id>`.
4. Optionally capture fixtures: `... -- --capture fixtures`. Review the files before sharing.

## What to confirm per launcher

| Launcher | Check |
| --- | --- |
| Steam | All libraries found; tools and soundtracks not listed; Last played matches Steam. |
| Epic | No Unreal Engine, plugins or add-ons; launch URI starts the game. |
| GOG | DLC not listed; Galaxy launch arguments start the game; DRM-free fallback when Galaxy is absent. |
| Ubisoft | `uplay://launch/<id>` starts the game; titles from folder names are acceptable or need the name cache. |
| Xbox | `.GamingRoot` layout matches the parser; which packages each rule catches; activation starts the game. |
| EA app | Uninstall entries plus `installerdata.xml` find every installed game; `EALauncher.exe` with `origin2://` starts it. |
| Battle.net | `--uid=` values map to the product table; launch works when Battle.net is closed and when it is open. |

## Known gaps to close after Phase 0

- Ubisoft titles from the launcher's name cache.
- Signed, updatable rules bundle for the Xbox known-games list.
- Metadata proxy client, Velopack packaging and signing.

## Results, 2026-11-21 (one Windows 11 desktop)

| Launcher | Detection | Launch |
| --- | --- | --- |
| Steam | 3 libraries found, missing drive skipped. 8 tools (Proton, Steam Linux Runtime, SteamVR) were listed as games: fixed by a name filter. | Works. |
| Epic | Installed, no games. Filters not exercised. | Not tested. |
| GOG | Correct, DLC filtered. | Galaxy accepted the arguments, but its own service failed on that PC. The launcher inherited our console: fixed (`CreateNoWindow`). |
| Ubisoft | Correct. | Connect opened with the right URI; the game did not start within 5 minutes (cause not seen). |
| Xbox | 0 of 3 found: the package API reports the WindowsApps junction, never the gaming-root folder. Fixed by matching `<root>\<game>\Content\appxmanifest.xml` identity to the package family name. | Not tested until detection works. |
| EA app | Not installed; stale entry on a missing drive ignored. | Not tested. |
| Battle.net | A stale uninstall entry gave a ghost game and WoW `_forever_` had none: product.db now decides. | `--exec` failed both cold and warm; follow-up spike with a logged-in client. |

Restore failed on a machine-wide NuGet source that no longer existed (NU1301): the repo now has its own `nuget.config`.
