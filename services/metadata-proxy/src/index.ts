import { cleanTitle, isSource, isValidId, type Source } from "./ids";
import { MAX_STATS_BYTES, parseStats, record } from "./stats";
import { findIgdbDetails, imageUrl, isEmpty, isImageId, isImageKind, type ImageKind } from "./details";
import { findIgdbExplore, findIgdbExploreBatch, type BatchGame, type BatchResult } from "./explore";
import { findDiscover, findGenres, type DiscoverKind, type Genre } from "./discover";
import { findSales, parseSaleRequest } from "./sale";
import { findIgdbCover, IgdbBusy, steamCoverUrl, upstream, UpstreamError, type Env, type Fetch } from "./upstream";

export { IgdbBudget } from "./budget";

/**
 * Omnishelf metadata proxy. Nine routes:
 *
 *   GET /v1/cover/{source}/{id}[?title=Name]  ->  200 image/jpeg|png|webp, or 404
 *   GET /v1/details/{source}/{id}[?title=Name]  ->  200 JSON (details.ts), or 404
 *   GET /v1/explore/{source}/{id}[?title=Name]  ->  200 JSON (explore.ts: tags and similar games), or 404
 *   POST /v1/explore  {"games":[{"source","id","title"}]} (up to 20)  ->  200 {"v":1,"games":[info | {"none":true} | {"later":true}]}
 *   GET /v1/discover/{new|upcoming}[?genre=ID]  ->  200 JSON {"v":1,"games":[...]} (discover.ts: the same list for everyone)
 *   GET /v1/genres  ->  200 JSON {"v":1,"genres":[{"id","name"}]}
 *   GET /v1/image/{art|shot|cover}/{igdb image id}  ->  200 image (artwork backdrop or screenshot), or 404
 *   POST /v1/sale  {"country":"GB","games":[IGDB IDs]} (up to 30)  ->  200 {"v":1,"games":[deal | {"none":true} | {"later":true}]} (sale.ts)
 *   POST /v1/stats  (opt-in anonymous weekly summary, see stats.ts)  ->  204
 *
 * Covers are cached in R2 (and at Cloudflare's edge on a custom domain); a miss is remembered for a week
 * so a game without art doesn't hit IGDB on every launch, but only when the upstream really said "none".
 * API keys stay here as Worker secrets, never in the app. Nothing is logged: titles are in the query string.
 */
const MAX_IMAGE_BYTES = 2 * 1024 * 1024;
/** 1080p backdrops are bigger than covers. */
const MAX_WIDE_IMAGE_BYTES = 4 * 1024 * 1024;
const MISS_TTL_MS = 7 * 24 * 3600 * 1000;

/** Where cover, details and Explore misses are remembered. A new version forgets the old misses after a search change. */
const MISS_PREFIX = "none/v4/";
const IMAGE_TYPES = new Set(["image/jpeg", "image/png", "image/webp"]);

export default {
  fetch(request: Request, env: Env, ctx: ExecutionContext): Promise<Response> {
    return handle(request, env, (input, init) => fetch(input, init), edgeCache(request, ctx));
  },
} satisfies ExportedHandler<Env>;

/** Cloudflare's edge cache, which only works on a custom domain (caches.default is a no-op on workers.dev). */
export interface EdgeCache {
  match(request: Request): Promise<Response | undefined>;
  put(request: Request, response: Response): void;
}

function edgeCache(request: Request, ctx: ExecutionContext): EdgeCache | null {
  if (new URL(request.url).hostname.endsWith(".workers.dev") || typeof caches === "undefined") {
    return null;
  }

  const cache = caches.default;
  return {
    match: (r) => cache.match(r),
    put: (r, response) => ctx.waitUntil(cache.put(r, response)),
  };
}

export async function handle(request: Request, env: Env, fetcher: Fetch, cache: EdgeCache | null = null): Promise<Response> {
  const url = new URL(request.url);
  const isStats = url.pathname === "/v1/stats";
  const isBatch = url.pathname === "/v1/explore";
  const isSale = url.pathname === "/v1/sale";
  const isPost = isStats || isBatch || isSale;
  if (request.method !== (isPost ? "POST" : "GET")) {
    return text(405, isPost ? "Only POST is supported." : "Only GET is supported.");
  }

  // A deployed Worker without its limits would be an open relay to IGDB and Steam: refuse instead.
  if (env.REQUIRE_LIMITS === "true" && (env.ALL_LIMIT === undefined || env.UPSTREAM_LIMIT === undefined)) {
    return text(503, "Rate limits are not configured.", 0, { "Retry-After": "300" });
  }

  const client = clientKey(request.headers.get("CF-Connecting-IP"));
  if (!(await allowed(env.ALL_LIMIT, client))) {
    return tooMany();
  }

  if (isStats) {
    return stats(request, env);
  }

  if (isBatch) {
    return exploreBatch(request, env, fetcher, client);
  }

  if (isSale) {
    return saleRoute(request, env, fetcher, client);
  }

  if (url.pathname === "/v1/genres") {
    return genresRoute(env, fetcher, client);
  }

  const discoverMatch = /^\/v1\/discover\/(new|upcoming)$/.exec(url.pathname);
  if (discoverMatch !== null) {
    return discoverRoute(url, env, fetcher, client, discoverMatch[1] as DiscoverKind);
  }

  const imageMatch = /^\/v1\/image\/([a-z]+)\/([^/]+)$/.exec(url.pathname);
  if (imageMatch !== null) {
    return igdbImage(request, env, fetcher, cache, client, imageMatch[1], imageMatch[2]);
  }

  const match = /^\/v1\/(cover|details|explore)\/([a-z]+)\/([^/]+)$/.exec(url.pathname);
  if (match === null) {
    return text(404, "Not found.");
  }

  const [, route, source, rawId] = match;
  const id = rawId; // No decoding: every valid ID is plain ASCII without "%".
  if (!isSource(source) || !isValidId(source, id)) {
    return text(400, "Unknown source or malformed ID.");
  }

  const title = cleanTitle(url.searchParams.get("title"));
  if (route === "details") {
    return igdbJson(request, env, fetcher, cache, client, source, id, title, "details", async () => {
      const found = await findIgdbDetails(env, fetcher, source, id, title);
      return found === null || isEmpty(found.details) ? null : { body: found.details, byTitle: found.byTitle };
    });
  }

  if (route === "explore") {
    return igdbJson(request, env, fetcher, cache, client, source, id, title, "explore", async () => {
      const found = await findIgdbExplore(env, fetcher, source, id, title);
      return found === null ? null : { body: found.info, byTitle: found.byTitle };
    });
  }

  const edgeHit = cache === null ? undefined : await cache.match(request);
  if (edgeHit !== undefined) {
    return edgeHit;
  }

  // Covers found by ID (Steam, GOG by its product ID) are the same for everyone, so they are keyed by
  // ID. Covers found by title are keyed by ID *and* title, so one caller's title can never decide
  // another caller's cover (cache poisoning, T7).
  const idKey = `cover/${source}/${id}`;
  const titleKey = title === null ? null : `${idKey}/t-${await titleHash(title)}`;

  for (const key of [idKey, titleKey]) {
    const hit = key === null ? null : await env.ART.get(key);
    if (hit !== null) {
      return remember(cache, request, image(hit.body, hit.httpMetadata?.contentType ?? "image/jpeg"));
    }
  }

  const idOnly = source === "steam" || source === "gog";
  if (!idOnly && titleKey === null) {
    // Nothing to search with; not remembered, so a later request with a title still works.
    return text(404, "A title is needed to find this game's cover.");
  }

  // Misses live under their own prefix so an R2 lifecycle rule ("none/", 7 days) can expire them.
  // v2: misses written before the trademark-sign and Steam fallbacks (2026-12) are ignored; v3: before the
  // Battle.net names (BATTLENET_IGDB, 2026-12-07); v4: before the slug search (searchSlugs, 2027-01).
  const missKey = `${MISS_PREFIX}${titleKey ?? idKey}`;
  const miss = await env.ART.head(missKey);
  if (miss !== null && miss.uploaded.getTime() + MISS_TTL_MS > Date.now()) {
    return text(404, "No cover for this game.", 86400);
  }

  const igdb = Boolean(env.IGDB_CLIENT_ID && env.IGDB_CLIENT_SECRET);
  if (source !== "steam" && !igdb) {
    // Not configured yet: say so briefly, and don't remember a miss that adding the keys would fix.
    return text(404, "No cover for this game.", 3600);
  }

  // Only requests that go upstream count against this tighter limit, so a client can't drain the IGDB quota.
  if (!(await allowed(env.UPSTREAM_LIMIT, client))) {
    return tooMany();
  }

  let bytes: { data: ArrayBuffer; type: string } | null = null;
  let byTitle = false;
  try {
    if (source === "steam") {
      bytes = await download(fetcher, steamCoverUrl(id));
    }

    // Steam games whose art isn't at the usual CDN path fall back to IGDB, like every other store.
    if (bytes === null && igdb) {
      const found = await findIgdbCover(env, fetcher, source, id, title);
      bytes = found === null ? null : await download(fetcher, found.url);
      byTitle = found?.byTitle ?? false;
    }
  } catch (e) {
    if (e instanceof IgdbBusy) {
      return tooMany();
    }

    if (e instanceof UpstreamError) {
      // A timeout or outage says nothing about the game, so nothing is remembered; the app tries again later.
      return text(503, "Cover service is busy. Try again later.", 0, { "Retry-After": "300" });
    }

    throw e;
  }

  if (bytes === null) {
    await env.ART.put(missKey, "");
    return text(404, "No cover for this game.", 86400);
  }

  await env.ART.put(byTitle ? titleKey! : idKey, bytes.data, { httpMetadata: { contentType: bytes.type } });
  return remember(cache, request, image(bytes.data, bytes.type));
}

/**
 * A game's details for its page (details.ts) or its Explore info (explore.ts), cached in R2 like covers,
 * with the same keys and limits. find() returns null when IGDB has nothing worth keeping.
 */
async function igdbJson(request: Request, env: Env, fetcher: Fetch, cache: EdgeCache | null, client: string,
  source: Source, id: string, title: string | null, kind: "details" | "explore",
  find: () => Promise<{ body: object; byTitle: boolean } | null>): Promise<Response> {
  const edgeHit = cache === null ? undefined : await cache.match(request);
  if (edgeHit !== undefined) {
    return edgeHit;
  }

  // Same rule as covers (T7): found by title means keyed by ID and title.
  const idKey = `${kind}/v1/${source}/${id}`;
  const titleKey = title === null ? null : `${idKey}/t-${await titleHash(title)}`;
  for (const key of [idKey, titleKey]) {
    const hit = key === null ? null : await env.ART.get(key);
    if (hit !== null) {
      return remember(cache, request, json(await new Response(hit.body).text()));
    }
  }

  if (IGDB_BY_ID[source] !== true && titleKey === null) {
    return text(404, "A title is needed to find this game.");
  }

  const missKey = `${MISS_PREFIX}${titleKey ?? idKey}`;
  const miss = await env.ART.head(missKey);
  if (miss !== null && miss.uploaded.getTime() + MISS_TTL_MS > Date.now()) {
    return text(404, "No details for this game.", 86400);
  }

  if (!env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
    return text(404, "No details for this game.", 3600);
  }

  if (!(await allowed(env.UPSTREAM_LIMIT, client))) {
    return tooMany();
  }

  let found;
  try {
    found = await find();
  } catch (e) {
    if (e instanceof IgdbBusy) {
      return tooMany();
    }

    if (e instanceof UpstreamError) {
      return text(503, "Details service is busy. Try again later.", 0, { "Retry-After": "300" });
    }

    throw e;
  }

  if (found === null) {
    await env.ART.put(missKey, "");
    return text(404, "No details for this game.", 86400);
  }

  const body = JSON.stringify(found.body);
  await env.ART.put(found.byTitle ? titleKey! : idKey, body, { httpMetadata: { contentType: "application/json" } });
  return remember(cache, request, json(body));
}

/** How long the shared New/Upcoming lists and the genre list are kept before IGDB is asked again. */
const DISCOVER_TTL_MS = 6 * 3600 * 1000;
const GENRES_TTL_MS = 7 * 24 * 3600 * 1000;

/**
 * A shared list kept in R2 (key), fetched from IGDB when missing or older than ttl. An upstream call costs a
 * client token, and each IGDB call a turn from the shared IGDB budget; when IGDB or the limits say no, a stale copy is
 * served rather than nothing.
 */
async function sharedList(env: Env, client: string, key: string, ttl: number, fetchList: () => Promise<object>): Promise<Response> {
  const saved = await env.ART.get(key);
  const savedText = saved === null ? null : await new Response(saved.body).text();
  const fresh = saved !== null && Date.now() - saved.uploaded.getTime() < ttl;
  if (savedText !== null && fresh) {
    return listJson(savedText);
  }

  const staleOr = (status: number, message: string, retry: string) =>
    savedText !== null ? listJson(savedText) : text(status, message, 0, { "Retry-After": retry });
  if (!env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
    return staleOr(404, "Not available.", "3600");
  }

  if (!(await allowed(env.UPSTREAM_LIMIT, client))) {
    return staleOr(429, "Too many requests. Try again in a minute.", "60");
  }

  let body: string;
  try {
    body = JSON.stringify({ v: 1, ...(await fetchList()) });
  } catch (e) {
    if (e instanceof IgdbBusy) {
      return staleOr(429, "Too many requests. Try again in a minute.", "60");
    }

    if (e instanceof UpstreamError) {
      return staleOr(503, "Service is busy. Try again later.", "300");
    }

    throw e;
  }

  await env.ART.put(key, body, { httpMetadata: { contentType: "application/json" } });
  return listJson(body);
}

function listJson(body: string): Response {
  return new Response(body, {
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "public, max-age=3600", "X-Content-Type-Options": "nosniff" },
  });
}

async function genresRoute(env: Env, fetcher: Fetch, client: string): Promise<Response> {
  return sharedList(env, client, "discover/v1/genres", GENRES_TTL_MS, async () => ({ genres: await findGenres(env, fetcher) }));
}

/** The saved genre list (fetching it first when needed); null when there is none. */
async function knownGenres(env: Env, fetcher: Fetch, client: string): Promise<Genre[] | null> {
  const response = await genresRoute(env, fetcher, client);
  if (!response.ok) {
    return null;
  }

  const parsed = (await response.json()) as { genres?: Genre[] };
  return Array.isArray(parsed.genres) ? parsed.genres : null;
}

async function discoverRoute(url: URL, env: Env, fetcher: Fetch, client: string, kind: DiscoverKind): Promise<Response> {
  // A genre must be one IGDB lists, so a caller can't fill R2 with a key per made-up number.
  const raw = url.searchParams.get("genre");
  let genre: number | null = null;
  if (raw !== null) {
    if (!/^[1-9][0-9]{0,5}$/.test(raw)) {
      return text(400, "Unknown genre.");
    }

    const genres = await knownGenres(env, fetcher, client);
    if (genres === null) {
      return text(503, "Service is busy. Try again later.", 0, { "Retry-After": "300" });
    }

    if (!genres.some((g) => g.id === Number(raw))) {
      return text(400, "Unknown genre.");
    }

    genre = Number(raw);
  }

  return sharedList(env, client, `discover/v1/${kind}/${genre ?? "all"}`, DISCOVER_TTL_MS,
    async () => ({ games: await findDiscover(env, fetcher, kind, genre, Date.now()) }));
}

/** Games one Explore batch may ask about, and the most its JSON body may hold. */
export const MAX_BATCH_GAMES = 20;
const MAX_BATCH_BYTES = 8 * 1024;

/**
 * Explore info for many games at once (explore.ts findIgdbExploreBatch): saved answers come from R2 as in
 * the one-game route, with the same keys and miss markers, and the rest share a few IGDB calls. Each IGDB call
 * costs one UPSTREAM_LIMIT token (per client) and one turn of the shared IGDB budget; nothing when everything is saved.
 */
async function exploreBatch(request: Request, env: Env, fetcher: Fetch, client: string,
  sleep?: (ms: number) => Promise<void>): Promise<Response> {
  if ((request.headers.get("content-type") ?? "").split(";")[0].trim().toLowerCase() !== "application/json") {
    return text(415, "Send JSON.");
  }

  if (Number(request.headers.get("content-length") ?? "0") > MAX_BATCH_BYTES) {
    return text(413, "Too large.");
  }

  const raw = await readCapped(request, MAX_BATCH_BYTES);
  if (raw === null) {
    return text(413, "Too large.");
  }

  const games = parseBatch(raw);
  if (games === null) {
    return text(400, "Not an Explore batch.");
  }

  const results: (BatchResult | null)[] = games.map(() => null);
  const keys: { idKey: string; titleKey: string | null; missKey: string }[] = [];
  for (const [i, g] of games.entries()) {
    const idKey = `explore/v1/${g.source}/${g.id}`;
    const titleKey = g.title === null ? null : `${idKey}/t-${await titleHash(g.title)}`;
    keys.push({ idKey, titleKey, missKey: `${MISS_PREFIX}${titleKey ?? idKey}` });
    for (const key of [idKey, titleKey]) {
      const hit = key === null || results[i] !== null ? null : await env.ART.get(key);
      if (hit !== null) {
        try {
          results[i] = { info: JSON.parse(await new Response(hit.body).text()), byTitle: false };
        } catch {
          // A damaged copy is looked up again.
        }
      }
    }

    if (results[i] === null && IGDB_BY_ID[g.source] !== true && titleKey === null) {
      results[i] = "none";
    }

    if (results[i] === null) {
      const miss = await env.ART.head(keys[i].missKey);
      if (miss !== null && miss.uploaded.getTime() + MISS_TTL_MS > Date.now()) {
        results[i] = "none";
      }
    }
  }

  const open = games.flatMap((g, i) => (results[i] === null ? [i] : []));
  if (open.length > 0) {
    if (!env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
      open.forEach((i) => (results[i] = "later"));
    } else {
      // One client token per IGDB call, so a batch is never cheaper for a client than the same lookups one game
      // at a time; each call also takes a turn from the shared IGDB budget (chargeIgdb). The first call refused
      // means "wait"; a later one ends the batch early.
      const mayCall = async () => allowed(env.UPSTREAM_LIMIT, client);
      if (!(await mayCall())) {
        return tooMany();
      }

      let first = true;
      const found = await findIgdbExploreBatch(env, fetcher, open.map((i) => games[i]),
        async () => (first ? ((first = false), true) : mayCall()), sleep);
      for (const [n, i] of open.entries()) {
        const r = found[n];
        results[i] = r;
        if (r === "none") {
          await env.ART.put(keys[i].missKey, "");
        } else if (r !== "later") {
          await env.ART.put(r.byTitle ? keys[i].titleKey! : keys[i].idKey, JSON.stringify(r.info),
            { httpMetadata: { contentType: "application/json" } });
        }
      }

      // IGDB answered nothing at all: say "wait" the way every other route does, so the app slows down.
      if (open.every((i) => results[i] === "later") && open.length === games.length) {
        return text(503, "Details service is busy. Try again later.", 0, { "Retry-After": "60" });
      }
    }
  }

  const body = JSON.stringify({
    v: 1,
    games: results.map((r) => (r === null || r === "later" ? { later: true } : r === "none" ? { none: true } : r.info)),
  });
  return new Response(body, {
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" },
  });
}

/** The batch's games, every one checked like a one-game request; null when anything is off. */
export function parseBatch(raw: string): BatchGame[] | null {
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    return null;
  }

  const list = (parsed as { games?: unknown } | null)?.games;
  if (!Array.isArray(list) || list.length === 0 || list.length > MAX_BATCH_GAMES) {
    return null;
  }

  const games: BatchGame[] = [];
  for (const item of list) {
    const { source, id, title } = (item ?? {}) as Record<string, unknown>;
    if (typeof source !== "string" || typeof id !== "string" || !isSource(source) || !isValidId(source, id)
      || (title !== undefined && title !== null && typeof title !== "string")) {
      return null;
    }

    games.push({ source, id, title: typeof title === "string" ? cleanTitle(title) : null });
  }

  return games;
}

const MAX_SALE_BYTES = 1024;

/**
 * Explore's On sale view (sale.ts): the best current deal for each suggested game. Saved mappings and prices
 * come from R2; each upstream call (IGDB or IsThereAnyDeal) costs one UPSTREAM_LIMIT token for the client, and
 * an IGDB call a turn of the shared IGDB budget, an IsThereAnyDeal call an app-wide ITAD_LIMIT token. The answer is per country and changes hourly, so it's never cached at the edge.
 */
async function saleRoute(request: Request, env: Env, fetcher: Fetch, client: string): Promise<Response> {
  if ((request.headers.get("content-type") ?? "").split(";")[0].trim().toLowerCase() !== "application/json") {
    return text(415, "Send JSON.");
  }

  if (Number(request.headers.get("content-length") ?? "0") > MAX_SALE_BYTES) {
    return text(413, "Too large.");
  }

  const raw = await readCapped(request, MAX_SALE_BYTES);
  if (raw === null) {
    return text(413, "Too large.");
  }

  const ask = parseSaleRequest(raw);
  if (ask === null) {
    return text(400, "Not a sale request.");
  }

  if (!env.ITAD_API_KEY || !env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
    // Not configured: the app hides prices and asks again later.
    return text(404, "Sale prices are not available.", 3600);
  }

  if (env.REQUIRE_LIMITS === "true" && env.ITAD_LIMIT === undefined) {
    return text(503, "Rate limits are not configured.", 0, { "Retry-After": "300" });
  }

  let calls = 0;
  let refused = false;
  const results = await findSales(env, fetcher, ask.games, ask.country, async (which) => {
    // IGDB calls also take a turn from the shared IGDB budget, where they are made (chargeIgdb).
    const ok = !refused && (await allowed(env.UPSTREAM_LIMIT, client))
      && (which === "igdb" || (await allowed(env.ITAD_LIMIT, which)));
    refused ||= !ok;
    calls += ok ? 1 : 0;
    return ok;
  });

  // Nothing at all could be answered because a limit said no: "wait", like every other route.
  if (refused && calls === 0 && results.every((r) => r === "later")) {
    return tooMany();
  }

  if (results.every((r) => r === "later")) {
    return text(503, "Sale service is busy. Try again later.", 0, { "Retry-After": "300" });
  }

  const body = JSON.stringify({ v: 1, games: results.map((r) => (r === "later" ? { later: true } : r === "none" ? { none: true } : r)) });
  return new Response(body, {
    headers: { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" },
  });
}

/** Stores whose ID IGDB knows directly (external games), so no title is needed. */
const IGDB_BY_ID: Partial<Record<Source, boolean>> = { steam: true, gog: true };

/** An IGDB artwork or screenshot by its image ID, cached in R2. Only images.igdb.com is ever fetched. */
async function igdbImage(request: Request, env: Env, fetcher: Fetch, cache: EdgeCache | null, client: string,
  kind: string, id: string): Promise<Response> {
  if (!isImageKind(kind) || !isImageId(id)) {
    return text(400, "Unknown image kind or malformed ID.");
  }

  const edgeHit = cache === null ? undefined : await cache.match(request);
  if (edgeHit !== undefined) {
    return edgeHit;
  }

  const key = `image/${kind satisfies ImageKind}/${id}`;
  const hit = await env.ART.get(key);
  if (hit !== null) {
    return remember(cache, request, image(hit.body, hit.httpMetadata?.contentType ?? "image/jpeg"));
  }

  const missKey = `none/v2/${key}`;
  const miss = await env.ART.head(missKey);
  if (miss !== null && miss.uploaded.getTime() + MISS_TTL_MS > Date.now()) {
    return text(404, "No such image.", 86400);
  }

  if (!(await allowed(env.UPSTREAM_LIMIT, client))) {
    return tooMany();
  }

  let bytes;
  try {
    bytes = await download(fetcher, imageUrl(kind, id), MAX_WIDE_IMAGE_BYTES);
  } catch (e) {
    if (e instanceof UpstreamError) {
      return text(503, "Image service is busy. Try again later.", 0, { "Retry-After": "300" });
    }

    throw e;
  }

  if (bytes === null) {
    await env.ART.put(missKey, "");
    return text(404, "No such image.", 86400);
  }

  await env.ART.put(key, bytes.data, { httpMetadata: { contentType: bytes.type } });
  return remember(cache, request, image(bytes.data, bytes.type));
}

function json(body: string): Response {
  return new Response(body, {
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "public, max-age=604800",
      "X-Content-Type-Options": "nosniff",
    },
  });
}

/** Opt-in usage stats: a small, fixed-shape summary, stored without the IP. */
async function stats(request: Request, env: Env): Promise<Response> {
  if ((request.headers.get("content-type") ?? "").split(";")[0].trim().toLowerCase() !== "application/json") {
    return text(415, "Send JSON.");
  }

  // Its own tight limit: a summary is weekly, so a few a minute per IP is already generous.
  if (env.REQUIRE_LIMITS === "true" && env.STATS_LIMIT === undefined) {
    return text(503, "Rate limits are not configured.", 0, { "Retry-After": "300" });
  }

  if (!(await allowed(env.STATS_LIMIT, clientKey(request.headers.get("CF-Connecting-IP"))))) {
    return tooMany();
  }

  const declared = Number(request.headers.get("content-length") ?? "0");
  if (declared > MAX_STATS_BYTES) {
    return text(413, "Too large.");
  }

  const body = await readCapped(request, MAX_STATS_BYTES);
  if (body === null) {
    return text(413, "Too large.");
  }

  const summary = parseStats(body);
  if (summary === null) {
    return text(400, "Not a stats summary.");
  }

  if (env.STATS === undefined) {
    // Covers keep working without the dataset; summaries are simply not taken.
    return text(503, "Stats are not collected here.", 0, { "Retry-After": "86400" });
  }

  record(env.STATS, summary);
  return new Response(null, { status: 204, headers: { "Cache-Control": "no-store" } });
}

/** The body as UTF-8 text, read only up to cap bytes (chunked bodies included); null past the cap. */
async function readCapped(request: Request, cap: number): Promise<string | null> {
  if (request.body === null) {
    return "";
  }

  const reader = request.body.getReader();
  const parts: Uint8Array[] = [];
  let total = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) {
      break;
    }

    total += value.byteLength;
    if (total > cap) {
      await reader.cancel();
      return null;
    }

    parts.push(value);
  }

  const bytes = new Uint8Array(total);
  let at = 0;
  for (const p of parts) {
    bytes.set(p, at);
    at += p.byteLength;
  }

  try {
    return new TextDecoder("utf-8", { fatal: true, ignoreBOM: false }).decode(bytes);
  } catch {
    return "";
  }
}

/**
 * Who the per-client limits count: an IPv4 address as it is, an IPv6 address by its /64 network, because one
 * connection usually holds a whole /64 and could otherwise step through addresses to dodge the limits.
 */
export function clientKey(ip: string | null): string {
  const raw = (ip ?? "").trim().toLowerCase();
  if (raw === "") {
    return "unknown";
  }

  if (!raw.includes(":")) {
    return raw;
  }

  const mapped = /^::ffff:(\d{1,3}(?:\.\d{1,3}){3})$/.exec(raw);
  if (mapped !== null) {
    return mapped[1];
  }

  const halves = raw.split("::");
  if (halves.length > 2) {
    return raw;
  }

  const groups = (part: string) => (part === "" ? [] : part.split(":"));
  const head = groups(halves[0]);
  const tail = halves.length === 2 ? groups(halves[1]) : [];
  // A dotted IPv4 tail (like ::1.2.3.4) fills the last two groups, so it never reaches the first four.
  const tailLength = tail.reduce((n, g) => n + (g.includes(".") ? 2 : 1), 0);
  const all = halves.length === 2 ? [...head, ...Array<string>(Math.max(0, 8 - head.length - tailLength)).fill("0"), ...tail] : head;
  const prefix = all.slice(0, 4);
  if (prefix.length < 4 || !prefix.every((g) => /^[0-9a-f]{1,4}$/.test(g))) {
    return raw;
  }

  return `${prefix.map((g) => parseInt(g, 16).toString(16)).join(":")}::/64`;
}

async function allowed(limiter: Env["ALL_LIMIT"], client: string): Promise<boolean> {
  return limiter === undefined || (await limiter.limit({ key: client })).success;
}

function tooMany(): Response {
  return text(429, "Too many requests. Try again in a minute.", 0, { "Retry-After": "60" });
}

/** Store a copy at the edge (when there is an edge cache) and return the response. */
function remember(cache: EdgeCache | null, request: Request, response: Response): Response {
  if (cache !== null) {
    cache.put(request, response.clone());
  }

  return response;
}

/** A short, stable hash of the cleaned title, case-folded so "Far Cry 5" and "far cry 5" share a cover. */
async function titleHash(title: string): Promise<string> {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(title.toLowerCase()));
  return [...new Uint8Array(digest).slice(0, 8)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

/**
 * Fetch an image from an allowed upstream, refusing anything that isn't a small JPEG, PNG or WebP (null:
 * remembered as a miss). A 5xx, 429, timeout or network error throws UpstreamError instead.
 */
async function download(fetcher: Fetch, url: string, max = MAX_IMAGE_BYTES): Promise<{ data: ArrayBuffer; type: string } | null> {
  // No redirects: only the fixed hosts in upstream.ts are ever read.
  const response = await upstream(fetcher, url, { redirect: "manual" });
  if (response.status >= 500 || response.status === 429) {
    throw new UpstreamError(`Image host returned ${response.status}`);
  }

  const type = (response.headers.get("content-type") ?? "").split(";")[0].trim().toLowerCase();
  const length = Number(response.headers.get("content-length") ?? "0");
  if (response.status !== 200 || !IMAGE_TYPES.has(type) || length > max) {
    return null;
  }

  // Counted as it arrives: a missing or understated Content-Length can't make the Worker hold more than max.
  const data = await readImage(response, max);
  return data !== null && data.byteLength > 0 && sniff(data) === type ? { data: data.buffer as ArrayBuffer, type } : null;
}

/**
 * The body, read in chunks and counted against max; null as soon as it passes max (the download is cancelled
 * then, and nothing is kept). A stream cut off part way throws UpstreamError, so it is never remembered as a miss.
 */
export async function readImage(response: Response, max: number): Promise<Uint8Array | null> {
  if (response.body === null) {
    return new Uint8Array(0);
  }

  const reader = response.body.getReader();
  const parts: Uint8Array[] = [];
  let total = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read();
      if (done) {
        break;
      }

      total += value.byteLength;
      if (total > max) {
        await reader.cancel().catch(() => undefined);
        return null;
      }

      parts.push(value);
    }
  } catch {
    await reader.cancel().catch(() => undefined);
    throw new UpstreamError("Image download was cut off.");
  }

  const bytes = new Uint8Array(total);
  let at = 0;
  for (const p of parts) {
    bytes.set(p, at);
    at += p.byteLength;
  }

  return bytes;
}

/** The type the bytes actually are, so a mislabelled response is never stored or served as an image. */
export function sniff(b: Uint8Array): string | null {
  if (b.length >= 3 && b[0] === 0xff && b[1] === 0xd8 && b[2] === 0xff) return "image/jpeg";
  if (b.length >= 8 && b[0] === 0x89 && b[1] === 0x50 && b[2] === 0x4e && b[3] === 0x47) return "image/png";
  if (b.length >= 12 && b[0] === 0x52 && b[1] === 0x49 && b[2] === 0x46 && b[3] === 0x46 && b[8] === 0x57 && b[9] === 0x45 && b[10] === 0x42 && b[11] === 0x50) return "image/webp";
  return null;
}

function image(body: ReadableStream | ArrayBuffer, type: string): Response {
  return new Response(body, {
    headers: {
      "Content-Type": type,
      "Cache-Control": "public, max-age=2592000, immutable",
      "X-Content-Type-Options": "nosniff",
    },
  });
}

function text(status: number, message: string, maxAge = 0, extra: Record<string, string> = {}): Response {
  return new Response(message, {
    status,
    headers: {
      "Content-Type": "text/plain; charset=utf-8",
      "Cache-Control": maxAge > 0 ? `public, max-age=${maxAge}` : "no-store",
      "X-Content-Type-Options": "nosniff",
      ...extra,
    },
  });
}
