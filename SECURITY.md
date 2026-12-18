# Security policy

## Reporting a vulnerability

Please report security problems privately through GitHub's private vulnerability reporting:
**[Report a vulnerability](https://github.com/factorialandha/omnishelf/security/advisories/new)** (the Security tab
of this repository, then "Report a vulnerability"). Don't open a public issue for a security problem.

Useful things to include: the Omnishelf version (Settings > Updates and about), what an attacker needs
(for example another local user, a hostile file in a launcher folder, or a network position), and steps to
reproduce. We aim to reply within 7 days. Once a fix ships, we publish the advisory and credit you, unless
you'd rather not be named.

## Supported versions

Only the latest release gets security fixes. Omnishelf updates itself, so a fix reaches installed copies
with the next release.

## What's in scope

- The Omnishelf app: launcher detection, game launch checks, updates and their signature check, detection
  rules and their signature check, store sign-in, settings import.
- The art and game-info server in `services/metadata-proxy`.
- The release pipeline in `ci/`.

Out of scope: the launchers themselves (Steam, Epic Games, the EA app and the others), and problems that
need an attacker who already has administrator rights on the PC, or malicious software already running as
the same Windows user.

## How Omnishelf is built to be safe

- It reads launcher files without changing them, and never opens login, password or token files (a fixed
  deny list in the code).
- It starts games through their own launcher or Windows (Store games), or a checked .exe for DRM-free and
  user-added games, and launcher executables are checked for their publisher's signature before they run.
- Updates are only installed when every file is signed with Omnishelf's code-signing certificate, checked
  by publisher, issuer and certificate use. Detection rules are only used when they carry a signature that
  verifies against a key pinned in the app.
- Store sign-in is optional. Sign-in tokens are kept in memory for one import only and never written to
  disk.
- The privacy policy, [PRIVACY.md](PRIVACY.md), lists everything Omnishelf sends.
