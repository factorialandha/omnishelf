# Omnishelf metadata proxy

A Cloudflare Worker that serves game cover art, and the details and images for each game's page, to the Omnishelf app, and caches them in R2.
The app only sends a store ID and a game title. API keys live here as Worker secrets and are never shipped in the app.

## Routes

`GET /v1/cover/{source}/{id}[?title=Name]` returns a JPEG, PNG or WebP image, or a 404 when the game has no cover.

- **Steam**: Steam's own 600x900 library art from its public CDN. No key needed. Some newer games only have that art at a hashed path, so when the CDN has nothing the proxy asks IGDB by Steam ID, then by title.
- **GOG**: IGDB lookup by GOG product ID, with the title as a fallback.
- **Epic, Ubisoft, Xbox, EA, Battle.net**: IGDB search by title.

IGDB's name match is exact, so a title search tries the name as sent, then without trademark signs (™ ® ©) and with straight apostrophes, then without an edition word such as "Deluxe Edition".

`GET /v1/details/{source}/{id}[?title=Name]` returns the game page's details from IGDB as JSON, or a 404 when IGDB has nothing:

```json
{ "v": 1, "summary": "…", "genres": ["Indie"], "developers": ["…"], "publishers": ["…"],
  "released": "2020-09-17", "artworks": ["ar1"], "screenshots": ["sc1"] }
```

Steam and GOG games are found by store ID, others by title, with the same name fallbacks as covers. Every field is checked and capped (summary 3,000 characters, 6 genres, 3 companies each, 4 artworks, 12 screenshots), and anything else IGDB sends is dropped.

`GET /v1/explore/{source}/{id}[?title=Name]` returns JSON for the app's Explore page: the game's IGDB ID, name, slug, cover image ID, genres, themes, game modes, developers, rating and release date, plus up to 10 of IGDB's similar games with the same fields (see `src/explore.ts`). It is looked up and cached exactly like details. The app does all the scoring on the player's PC; play time is never sent.

`POST /v1/explore` with `{"games":[{"source","id","title"}]}` (up to 20 games, 8 KB, `application/json`) answers the same info for many games at once, in request order: the info, `{"none":true}` (IGDB has no such game, remembered like any miss) or `{"later":true}` (not reached this time; ask again). Saved answers come from R2 under the same keys as the one-game route. The rest share a few IGDB calls: one [multiquery](https://api-docs.igdb.com/#multi-query) holds every Steam and GOG ID lookup plus title searches, at most 10 queries a call (IGDB's maximum), at most 6 calls a batch, spaced 260 ms apart to stay under IGDB's 4 requests a second. Every IGDB call costs one upstream token for the client and one turn of the shared IGDB budget (see below), and nothing is charged when everything is saved. A refused call ends the batch early, and the rest come back as `later`. When IGDB answers nothing, it returns 503 with `Retry-After: 60`.

**The shared IGDB budget.** IGDB allows 4 requests a second for the whole app, and Cloudflare's Rate Limiting binding counts per location, so it can't keep to that. Every IGDB call, on every route (covers, details, Explore, batches, Discover, genres, On sale, and the retry after a renewed token), first takes a turn from one Durable Object per IGDB credential set (`IGDB_BUDGET`, class `IgdbBudget` in `src/budget.ts`): at most 4 calls in any 1.1 seconds. A call waits up to a second for a turn; past that, or when the object can't be reached, it is refused: the route serves saved data where it has some (Discover, genres) or answers 429 with `Retry-After: 60`, and nothing is remembered as a miss. A deployed Worker without the binding makes no IGDB calls. The object's name is a hash of the client ID. Per-client limits count an IPv6 client by its /64 network.

`GET /v1/discover/{new|upcoming}[?genre=ID]` returns Explore's New list (PC games released in the last 90 days) or Upcoming list (the next year), up to 40, most followed on IGDB first, with the follower count (`hypes`) and how exact the PC release date is (`precision`: day, month, quarter or year). Only playable kinds (main games, standalone expansions, remakes, remasters, expanded games). `GET /v1/genres` returns IGDB's genre list; a `genre` must be one of its IDs, so R2 holds at most one list per real genre. Both are the same for everyone (nothing about the player is sent), kept in R2 under `discover/v1/` (lists 6 hours, genres 7 days), and an IGDB fetch costs a client token and a turn of the shared IGDB budget; when IGDB or the limits say no, the last list is served.

`GET /v1/image/{art|shot|cover}/{imageId}` returns an IGDB artwork at 1080p (the page backdrop), a screenshot at strip size, or a cover (for Explore suggestions). Only `images.igdb.com` is fetched, and the ID must be 1 to 40 lowercase letters or digits.

Details, images and covers share the same rate limits, R2 bucket and week-long miss markers.

Covers found by title are cached under the ID *and* the title, so one caller's title can't decide another caller's cover. Redirects are never followed. Every response is checked to be a real image of 2 MB or less before it's stored. A game with no cover is remembered for a week.

## One-time setup

Deploys run in Outpost (`ci/pipeline.yml`) after the proxy's tests pass, and only when something in this folder changed: `main` deploys the production Worker (once a maintainer approves it in Outpost), `beta` the staging one. `preview` deploys nothing, so a proxy change reaches staging with the next beta. Preview app builds always use staging, so until then the app must cope with a 404 from a new route (as it does for `/v1/sale`), or the proxy change must reach `beta` first. The Workers aren't connected to the repository in Cloudflare.

1. **R2 buckets.** In the Cloudflare dashboard, under R2, create `omnishelf-art` and `omnishelf-art-staging`.
2. **Workers.** Create both Workers once, from this folder, signed in with `npx wrangler login`: `npx wrangler deploy --env=""` makes `omnishelf-metadata` and `npx wrangler deploy --env staging` makes `omnishelf-metadata-staging`. The deploy tokens below can only update a Worker that already exists.
3. **Deploy tokens.** Under Manage account > Account API tokens, create one token per Worker: scope *Specified Workers*, only that Worker, *Individual Workers: Editor*. Such a token can't change or delete anything else directly, but whoever holds it can replace that Worker's code, and code can read the Worker's keys and any storage it is bound to. Treat it like those keys: revoke it in Cloudflare if it may have leaked.
   - In Outpost, the repository has two environments: `proxy-staging` (branch `beta` only) and `proxy-production` (branch `main` only, with approval), both limited to protected branches. Don't protect `preview` to deploy from it: it could then sign builds too.
   - Give each environment two secrets: `CLOUDFLARE_API_TOKEN` (that Worker's token) and `CLOUDFLARE_ACCOUNT_ID`. Never put either in this repository.
   - Outpost shows a secret named in one step to every step of that job. So the deploy jobs run only `setup-node`, `npm ci --ignore-scripts` (with the secrets blanked) and Wrangler. Keep tests, builds and other repository scripts in jobs without the token.
   - Without them the deploy job is skipped with a reason, and the Worker keeps its last version.
4. **IGDB keys.** Register an app at dev.twitch.tv to get a client ID and secret. On each Worker, under Settings > Variables and Secrets, add `IGDB_CLIENT_ID` and `IGDB_CLIENT_SECRET` as secrets (type *Secret*, not text). Without them, only Steam games get covers.
   - **IsThereAnyDeal key** (Explore's On sale view). Sign in at isthereanydeal.com, register an app under your account's apps page, and copy its API key. Add it on each Worker as the secret `ITAD_API_KEY`. Without it, `/v1/sale` answers 404 and the app says sale prices aren't available. The `ITAD_LIMIT` bindings keep both Workers together under ITAD's 1,000 calls per 5 minutes.
5. **Expire misses and old art.** In R2, on both buckets, add lifecycle rules: prefix `none/`, delete objects 7 days after upload (that's where "none" markers are kept); prefix `image/`, 90 days; prefix `details/`, 180 days; prefix `explore/`, 180 days; prefix `discover/`, 30 days; prefix `sale/`, 60 days. Images and details are fetched again when asked for after that, so R2 can't grow without bound. Rate limits need no setup: the Worker's own Rate Limiting bindings (in `wrangler.toml`) allow 120 requests a minute per IP, and 20 a minute that go upstream. WAF rules don't apply on workers.dev.
6. **workers.dev addresses.** On each Worker, under Settings > Domains & Routes, turn on the workers.dev address. The app uses https://omnishelf-metadata.itstrategy.workers.dev/ (`MetadataProxy.DefaultUrl` in `src/Omnishelf.App/ViewModels/MetadataProxy.cs`), and staging is https://omnishelf-metadata-staging.itstrategy.workers.dev/. To use staging, turn on Settings > Privacy > "Use the test art server" in the app. Only these two fixed addresses are ever used.

## Privacy

The app sends only the launcher (source), the game's store ID and its title (for Explore, up to 20 games' IDs and titles in one request). Explore's New and Upcoming lists send nothing but the list kind and, when a genre is picked, its IGDB genre number; the lists are the same for everyone. Nothing per user is stored: R2 holds covers, details, explore info and images keyed by game, the shared New/Upcoming/genre lists, and "none" markers. The On sale view sends up to 30 IGDB game IDs (games Explore suggested) and a two-letter country code, for regional prices; R2 keeps which IsThereAnyDeal game each IGDB ID is (a month) and each game's price per country (an hour), shared by everyone. Client IPs are used only for rate limiting, and request logging is off, because the title is in the URL.

## Errors

`429` (with `Retry-After: 60`) means over a rate limit. `503` (with `Retry-After: 300`) means IGDB, Twitch or the Steam CDN timed out or failed. Nothing is remembered in that case, so a later request tries again. `404` means the game really has no cover, and that's remembered for a week.

## Develop

When bumping dependencies, pick releases that are at least 7 days old (3 at the very least, and only to clear an
advisory), and pin exact versions. A fresh publish is when a compromised package is most likely to go unnoticed.

```
npm ci
npx tsc --noEmit
npx vitest run
```
