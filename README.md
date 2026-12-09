<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/mark-on-dark.svg">
  <img src="assets/mark-on-light.svg" alt="" width="64" height="64">
</picture>

# Omnishelf

One shelf for every game on your PC.

- **Every game you have, no sign-in needed.** Omnishelf reads the files Steam, Epic Games, GOG,
  Ubisoft Connect, Xbox, the EA app, Battle.net, Amazon Games, itch.io, the Riot Client and the
  Rockstar Games Launcher already keep on your PC, and starts each game through its own launcher
  (itch.io games, which are DRM-free, start from their own exe), plus the Steam, Epic and GOG games you own but haven't installed.
- **Opens fast.** Your library is on screen straight away, and it keeps itself up
  to date as you install and play.
- **Leaves your accounts alone.** It never reads a launcher's login, password or token files and
  never changes any launcher file. Signing in to a store (Xbox, Epic Games, GOG and Battle.net for now) is optional,
  off until you do it in Settings > Launchers and accounts, and only adds the games that account owns.

Free and open source (MIT). Windows 10 and 11.

**[Download the latest release](../../releases/latest)** (Setup.exe, or the .msi for managed PCs).
Something wrong? Settings > Troubleshooting > Report a problem, or [open an issue](../../issues/new/choose).

<!-- Screenshots: added from a real library before 1.0. -->

## What it does online

Only what Settings > Privacy lists, each one described there and in full in the [privacy policy](PRIVACY.md):

- **Cover art and game info** (a game page's description, screenshots and details) from Omnishelf's
  server, which is told the launcher and game ID (and for some launchers the title), looks them up on
  IGDB or the Steam store, and doesn't keep your IP address. You can turn it off.
- **Updates** from this repository's GitHub releases, each one checked for Omnishelf's signature.
- **Detection updates**: a small signed file from the same releases.
- **A weekly summary** (off unless you turn it on): rough game counts, which features are on,
  and failure and crash counts. It carries no ID, game names or paths, the server doesn't keep
  your IP address, and the app shows you the exact text it sends.

- **Store sign-in** (only if you sign in, in Settings > Launchers and accounts): you sign in on the store's own
  page in a private window, Omnishelf reads your game list once from the store's read-only library
  pages, keeps only that list on your PC and forgets the sign-in. For itch.io you paste an API key
  you made on itch.io instead; it is used once and not kept. Nothing about your account is
  sent to Omnishelf's server.

Play and Install hand off to your launchers, which go online on their own.

> Status: in testing before 1.0.

## Layout

| Path | What it is |
| --- | --- |
| `src/Omnishelf.Core` | Source contract (`ISource`), read guard (`GuardedHost`, `ReadPolicy`, `DenyList`), launch plans and their validator, detection runner. Platform-neutral. |
| `src/Omnishelf.Formats` | Bounded parsers: Valve KeyValues, protobuf (Battle.net `product.db`), Epic and GOG JSON, EA XML, `.GamingRoot`. |
| `src/Omnishelf.Sources` | The seven launchers, one folder each. They only see `IReadOnlyHost`. |
| `src/Omnishelf.Platform.Windows` | Registry, file reads, package API, and the launch executor. |
| `src/Omnishelf.App` | Avalonia desktop app. |
| `tools/Omnishelf.Probe` | Phase 0 probe: runs detection on a real PC and prints what it found. |
| `tests/Omnishelf.Tests` | Source fixtures, hostile inputs, allowlist and launch-plan tests. |
| `rules/` | Detection data (the Xbox known-games list for now). |
| `ci/pipeline.yml` | Outpost CI. There are no GitHub Actions workflows. |

## Security model in one paragraph

A source detects and describes games; it never starts a process, writes a file or opens a
network connection. Every read goes through a `GuardedHost` that canonicalises the path,
refuses anything on the deny list (launcher login, token and credential files, and settings files other than the few it reads for your library; GOG Galaxy's library database is the one exception, read-only), and refuses
anything outside the source's own `ReadPolicy`. A game starts only from a typed `LaunchPlan`
that `LaunchPlanValidator` has checked against a compiled-in list of schemes and launcher
executables, and it runs without a shell and never elevated. See the technical design and
threat model for the full list (threats T1 to T15).

## Build and test

Requires the .NET 10 SDK.

```
dotnet test --project tests/Omnishelf.Tests
dotnet build Omnishelf.slnx
```

The app, the Windows layer and the probe target Windows but build on Linux.

## Phase 0 probe

On a Windows PC with launchers installed:

```
dotnet run --project tools/Omnishelf.Probe -- --json probe-report.json
```

It lists each launcher's status and games, the launch plan for each game, and whether the
validator accepts it. Paths under your profile are shortened to `%USERPROFILE%`. Add
`--launch steam 570` to try one launch. See `docs/phase0.md`.

## Licence

MIT. See `LICENSE` and `THIRD-PARTY-NOTICES.md`.
