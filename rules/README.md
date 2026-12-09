# Rules bundle

`omnishelf-rules.json` is the rules bundle: data only, no code and no launch targets. Today it holds the
offline Xbox known-games list (package family names that are games, and Microsoft apps that are not).

- **Built into the app.** The file is embedded in `Omnishelf.Rules` at build time and is trusted as part of
  the signed app.
- **Updates without a release** (next step): a newer bundle is published with a detached signature
  (`rules.json.sig`). The app uses it only if the signature verifies against a key pinned in
  `RulesKeys`, it parses strictly, and its `version` is higher than both the built-in bundle and the last
  one accepted. Until a key is pinned, downloaded bundles are refused.
- **Signature:** ECDSA P-256 with SHA-256, 64-byte r||s, over `"omnishelf-rules-v1\n"` followed by the
  exact file bytes. Up to two pinned keys (current and next) allow rotation.

## Changing it

1. Edit the file and raise `version` by one (and set `issued` to today). Unknown fields are rejected.
2. Check it: `dotnet run --project tools/Omnishelf.RulesTool -- check rules/omnishelf-rules.json`.
3. Open a PR into `preview`; both leads review it like code.

## Keys (maintainer only)

`omnishelf-rules keygen <path>` writes a new private key to a file (never in the repo; `*.pem` and `*.key`
are ignored) and prints the public key to add to `RulesKeys.PinnedBase64`. The private key is stored as the
`OMNISHELF_RULES_KEY` secret in Outpost and used only by the signing job on `main`.
