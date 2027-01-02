import type { Source } from "./ids";

/** The Workers Rate Limiting binding ([[ratelimits]] in wrangler.toml). */
export interface RateLimiter {
  limit(options: { key: string }): Promise<{ success: boolean }>;
}

export interface Env {
  ART: R2Bucket;
  IGDB_CLIENT_ID?: string;
  IGDB_CLIENT_SECRET?: string;
  /** IsThereAnyDeal API key (Worker secret), for Explore's On sale view. Without it the sale route answers 404. */
  ITAD_API_KEY?: string;
  /** Every request, per client IP. */
  ALL_LIMIT?: RateLimiter;
  /** Requests that miss R2 and go upstream (IGDB or Steam), per client IP. */
  UPSTREAM_LIMIT?: RateLimiter;
  /** The shared IGDB budget (budget.ts): one Durable Object per credential set, charged for every IGDB call. */
  IGDB_BUDGET?: BudgetNamespace;
  /** IsThereAnyDeal calls for the whole app (one shared key), under ITAD's 1,000 per 5 minutes. */
  ITAD_LIMIT?: RateLimiter;
  /** "true" on deployed Workers (wrangler.toml [vars]): a missing rate-limit binding then fails closed with 503. */
  REQUIRE_LIMITS?: string;
  /** Usage summaries, per client IP (a summary is weekly, so this is tight). */
  STATS_LIMIT?: RateLimiter;
  /** Workers Analytics Engine dataset for opt-in usage stats (stats.ts). */
  STATS?: import("./stats").StatsSink;
}

/** The part of a Durable Object namespace the budget uses. */
export interface BudgetNamespace {
  idFromName(name: string): unknown;
  get(id: any): { fetch(input: string, init?: RequestInit): Promise<Response> };
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

/** Thrown when an upstream fails (timeout, network error, 5xx, bad token): retry later, never remember a miss. */
export class UpstreamError extends Error {}

/** IGDB's shared budget said no (used up, or the budget couldn't be reached): wait, never remember a miss. */
export class IgdbBusy extends UpstreamError {}

/** How long one IGDB call may wait for a turn before giving up; replaceable in tests (a fake clock). */
export const budgetTiming = {
  maxWaitMs: 1000,
  sleep: (ms: number): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms)),
};

/** The budget's name for a credential set: a hash of the client ID, never the ID itself. */
async function budgetName(clientId: string): Promise<string> {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`igdb-budget\n${clientId}`));
  return `igdb-${[...new Uint8Array(digest).slice(0, 12)].map((b) => b.toString(16).padStart(2, "0")).join("")}`;
}

/**
 * Takes one turn from the shared IGDB budget for the call about to be made, waiting up to budgetTiming.maxWaitMs
 * once if the budget says a turn frees up soon. Throws IgdbBusy when it says no or can't be reached (fail closed).
 * Without a budget binding the call goes ahead, except on a deployed Worker (REQUIRE_LIMITS), which refuses.
 */
export async function chargeIgdb(env: Env): Promise<void> {
  const budget = env.IGDB_BUDGET;
  if (budget === undefined) {
    if (env.REQUIRE_LIMITS === "true") {
      throw new IgdbBusy("The IGDB budget is not configured.");
    }

    return;
  }

  for (let attempt = 0; ; attempt++) {
    let answer: { ok?: unknown; waitMs?: unknown };
    try {
      const stub = budget.get(budget.idFromName(await budgetName(env.IGDB_CLIENT_ID ?? "")));
      const response = await stub.fetch("https://igdb-budget/take", { method: "POST" });
      answer = (await response.json()) as typeof answer;
    } catch {
      throw new IgdbBusy("The IGDB budget is unavailable.");
    }

    if (answer?.ok === true) {
      return;
    }

    const wait = typeof answer?.waitMs === "number" && Number.isFinite(answer.waitMs) ? answer.waitMs : Infinity;
    if (attempt > 0 || wait > budgetTiming.maxWaitMs) {
      throw new IgdbBusy("The IGDB budget is used up.");
    }

    await budgetTiming.sleep(Math.max(0, wait));
  }
}

/** How long any one upstream call may take. */
export const UPSTREAM_TIMEOUT_MS = 8000;

/** fetch with a timeout; a network error or timeout becomes an UpstreamError. */
export async function upstream(fetcher: Fetch, url: string, init: RequestInit = {}): Promise<Response> {
  try {
    return await fetcher(url, { ...init, signal: AbortSignal.timeout(UPSTREAM_TIMEOUT_MS) });
  } catch {
    throw new UpstreamError(`Upstream unavailable: ${new URL(url).host}`);
  }
}

/** Where a cover comes from. Only these hosts are ever fetched. */
export const STEAM_CDN = "https://cdn.cloudflare.steamstatic.com/steam/apps";
export const IGDB_API = "https://api.igdb.com/v4";
export const IGDB_IMAGES = "https://images.igdb.com/igdb/image/upload";
export const TWITCH_TOKEN = "https://id.twitch.tv/oauth2/token";

/** IGDB external game sources whose uid is the same ID the launcher gives us (1 Steam, 5 GOG). */
export const IGDB_EXTERNAL: Partial<Record<Source, number>> = { steam: 1, gog: 5 };

/**
 * Battle.net games IGDB can only tell apart by another store's ID. Overwatch 2 dropped the "2" in 2026: its
 * name now finds the 2016 game and its old slug nothing, but its Steam app (2357570) leads to the right entry
 * (checked through the staging proxy, 2026-12-07). Plain literals only: they go into IGDB queries unescaped.
 */
export const BATTLENET_EXTERNAL: Readonly<Record<string, { source: number; uid: string }>> = {
  Pro: { source: 1, uid: "2357570" },
};

/** The IGDB external-game lookup for this store ID (Steam, GOG, and the Battle.net games above), if there is one. */
export function igdbExternal(source: Source, id: string): { source: number; uid: string } | undefined {
  const own = IGDB_EXTERNAL[source];
  if (own !== undefined) {
    return { source: own, uid: id };
  }

  return source === "battlenet" && Object.hasOwn(BATTLENET_EXTERNAL, id) ? BATTLENET_EXTERNAL[id] : undefined;
}

const TOKEN_KEY = "meta/igdb-token.json";

/** Steam's own 600x900 library art, public on its CDN. Some newer games only have it at a hashed path, so this can 404. */
export function steamCoverUrl(id: string): string {
  return `${STEAM_CDN}/${id}/library_600x900_2x.jpg`;
}

/** Edition words a launcher adds to a name that IGDB lists without them. */
const EDITION = /\s*[-:\u2013\u2014]?\s*\(?\b(?:standard|deluxe|digital deluxe|gold|ultimate|premium|complete|special|game of the year|goty)(?: edition)?\)?$/iu;

/**
 * The names to search IGDB with, most exact first. IGDB's name match is exact (case aside), so
 * "EA SPORTS FC\u2122 26" or "Call of Duty\u00ae" find nothing until the trademark signs are gone.
 * Only if those find nothing is an edition suffix ("Deluxe Edition") dropped.
 */
export function searchNames(title: string): string[] {
  const plain = title
    .replace(/[\u2122\u00ae\u00a9\u2120]/gu, " ")
    .replace(/[\u2018\u2019]/gu, "'")
    .replace(/\s+/gu, " ")
    .trim();
  const base = plain.replace(EDITION, "").trim();
  return [...new Set([title, plain, base].filter((n) => n.length > 0))];
}

/** Series the launchers list without "Tom Clancy's" (or with it, where IGDB has none), e.g. Ubisoft's "Ghost Recon Breakpoint". */
const TOM_CLANCY = /^(?:tom clancy's )?((?:ghost recon|rainbow six|splinter cell|the division)\b.*)$/iu;

/**
 * The IGDB slugs a title could have. A slug leaves punctuation out, so "Ghost Recon Breakpoint" finds
 * "Tom Clancy's Ghost Recon: Breakpoint" although its name has a colon the launcher drops. IGDB writes an
 * apostrophe either as nothing or as "-" ("tom-clancys-\u2026", "tom-clancy-s-\u2026"), so both are tried.
 * Empty for a title with letters or signs a slug can't be told from ("2" alone must never stand for a Japanese name).
 * Every slug is only a-z, 0-9 and "-", so it is safe inside a query.
 */
export function searchSlugs(title: string): string[] {
  // The name as sent still has its trademark signs (which NFKD would spell out as "TM"); searchNames lists it without them too.
  const names = searchNames(title).filter((name) => !/[\u2122\u00ae\u00a9\u2120\u2018\u2019]/u.test(name));
  const slugs = names.flatMap((name) => {
    const plain = name.normalize("NFKD").replace(/\p{M}/gu, "");
    const series = TOM_CLANCY.exec(plain)?.[1];
    return series === undefined ? [plain] : [series, `Tom Clancy's ${series}`];
  }).filter((name) => /^[a-z0-9 :',!?()\u2013\u2014-]+$/iu.test(name))
    .flatMap((name) => [name.replaceAll("'", ""), name.replaceAll("'", "-")])
    .map((name) => name.toLowerCase().replace(/[^a-z0-9]+/gu, "-").replace(/^-|-$/gu, ""));
  return [...new Set(slugs.filter((slug) => slug.length > 0))];
}

/**
 * Battle.net games whose launcher title IGDB doesn't know (checked through the proxy, 2026-12-07): "World of
 * Warcraft (forever)" is a WoW flavour, IGDB lists StarCraft II and StarCraft Remastered under their full names,
 * and Overwatch 2 is found by its Steam ID (BATTLENET_EXTERNAL).
 * Keyed by product code (BattleNetProducts in Omnishelf.Core) and tried before the title. Never a related
 * game's name (sequel, prequel, remaster) as a fallback: a wrong cover is worse than none.
 * Entries are plain literals only, never anything from a request: they go into IGDB queries unescaped.
 */
export const BATTLENET_IGDB: Readonly<Record<string, readonly string[]>> = {
  WoWF: [byName("World of Warcraft")],
  S2: [byName("StarCraft II: Wings of Liberty")],
  S1: [byName("StarCraft: Remastered")],
};

function byName(name: string): string {
  return `name ~ "${name}"`;
}

/**
 * The IGDB "where" conditions to find a game by, most exact first: any known name for this store ID, then the
 * title's searchNames, then its slugs (all in one search, so a miss costs one more IGDB call). The title is
 * already clean (cleanTitle: no quotes or backslashes); the rest is our own data.
 */
export function igdbSearches(source: Source, id: string, title: string | null): string[] {
  const known = source === "battlenet" && Object.hasOwn(BATTLENET_IGDB, id) ? BATTLENET_IGDB[id] : [];
  const names = title === null ? [] : searchNames(title).map(byName);
  const slugs = title === null ? [] : searchSlugs(title);
  const bySlug = slugs.length === 0 ? [] : [`slug = (${slugs.map((slug) => `"${slug}"`).join(",")})`];
  return [...new Set([...known, ...names, ...bySlug])];
}

/**
 * The best portrait cover IGDB has for this game, and whether it was found by title (true) or by store ID.
 * Null means IGDB answered and has no cover. Throws UpstreamError when IGDB couldn't answer.
 */
export async function findIgdbCover(env: Env, fetcher: Fetch, source: Source, id: string, title: string | null): Promise<{ url: string; byTitle: boolean } | null> {
  const token = await igdbAuth(env, fetcher);

  let imageId: string | null = null;
  let byTitle = false;
  const external = igdbExternal(source, id);
  if (external !== undefined) {
    imageId = await igdbQuery(env, fetcher, token, "external_games",
      `fields game.cover.image_id; where uid = "${external.uid}" & external_game_source = ${external.source}; limit 1;`,
      (row) => row?.game?.cover?.image_id);
  }

  for (const where of igdbSearches(source, id, title)) {
    if (imageId !== null) {
      break;
    }

    byTitle = true;
    imageId = await igdbQuery(env, fetcher, token, "games",
      `fields cover.image_id; where ${where} & cover != null; sort total_rating_count desc; limit 1;`,
      (row) => row?.cover?.image_id);
  }

  return imageId !== null && /^[a-z0-9]{1,40}$/.test(imageId) ? { url: `${IGDB_IMAGES}/t_cover_big_2x/${imageId}.jpg`, byTitle } : null;
}

async function igdbQuery(env: Env, fetcher: Fetch, token: IgdbAuth, endpoint: string, body: string,
  pick: (row: any) => unknown): Promise<string | null> {
  const rows = await igdbRows(env, fetcher, token, endpoint, body);
  const value = pick(rows[0]);
  return typeof value === "string" ? value : null;
}

/** The app token one request uses for its IGDB calls. Shared, so a token renewed after a 401 is used by the calls after it too. */
export interface IgdbAuth {
  token: string;
}

/** The saved app token, ready for one request's IGDB calls. */
export async function igdbAuth(env: Env, fetcher: Fetch): Promise<IgdbAuth> {
  return { token: await igdbToken(env, fetcher) };
}

/**
 * The rows an IGDB query returns (an empty list when it found nothing). Throws UpstreamError when IGDB couldn't
 * answer, or answered with anything but a list of objects: an odd answer says nothing about the game, so no
 * caller may remember it as "not found". A 401 renews the token once (renewIgdbToken) and tries again; a
 * second 401 is a temporary failure. A 429 never renews. Each call is charged to the shared budget
 * first (chargeIgdb), so a refused turn makes no IGDB call and throws IgdbBusy.
 */
export async function igdbRows(env: Env, fetcher: Fetch, auth: IgdbAuth, endpoint: string, body: string): Promise<any[]> {
  // Every IGDB call takes a turn from the shared budget, the retry after a 401 included.
  await chargeIgdb(env);
  let response = await igdbPost(env, fetcher, auth.token, endpoint, body);
  if (response.status === 401) {
    await response.body?.cancel();
    auth.token = await renewIgdbToken(env, fetcher, auth.token);
    await chargeIgdb(env);
    response = await igdbPost(env, fetcher, auth.token, endpoint, body);
  }

  if (!response.ok) {
    await response.body?.cancel();
    throw new UpstreamError(`IGDB ${endpoint} returned ${response.status}`);
  }

  let rows: unknown;
  try {
    rows = await response.json();
  } catch {
    throw new UpstreamError(`IGDB ${endpoint} returned malformed JSON`);
  }

  if (!Array.isArray(rows) || !rows.every(isRow)) {
    throw new UpstreamError(`IGDB ${endpoint} returned an unexpected answer`);
  }

  return rows;
}

/** A JSON object (not null, not a list): the only thing IGDB lists rows as. */
export function isRow(value: unknown): value is Record<string, any> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function igdbPost(env: Env, fetcher: Fetch, token: string, endpoint: string, body: string): Promise<Response> {
  return upstream(fetcher, `${IGDB_API}/${endpoint}`, {
    method: "POST",
    headers: { "Client-ID": env.IGDB_CLIENT_ID!, Authorization: `Bearer ${token}`, "Content-Type": "text/plain" },
    body,
  });
}

interface SavedToken {
  token: string;
  expires: number;
  etag: string;
}

/** The token saved in R2, or null when there is none or it can't be read. */
async function savedToken(env: Env): Promise<SavedToken | null> {
  const saved = await env.ART.get(TOKEN_KEY);
  if (saved === null) {
    return null;
  }

  try {
    const json = (await saved.json()) as { token?: unknown; expires?: unknown };
    return typeof json.token === "string" && typeof json.expires === "number" ? { token: json.token, expires: json.expires, etag: saved.etag } : null;
  } catch {
    return null;
  }
}

const usable = (t: SavedToken | null, now = Date.now()): t is SavedToken => t !== null && t.expires > now + 60_000;

/** A Twitch app token for IGDB, kept in R2 until shortly before it expires. */
export async function igdbToken(env: Env, fetcher: Fetch): Promise<string> {
  if (!env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
    throw new UpstreamError("IGDB keys are not set.");
  }

  const saved = await savedToken(env);
  if (usable(saved)) {
    return saved.token;
  }

  const fresh = await newToken(env, fetcher);
  await env.ART.put(TOKEN_KEY, JSON.stringify(fresh));
  return fresh.token;
}

/**
 * A replacement for a token IGDB refused (revoked, or the secret changed). Another request may have renewed
 * it already: then the saved one is used. Otherwise a new one is saved only if R2 still holds the refused one,
 * so a newer token saved by another request in the meantime is never overwritten.
 */
export async function renewIgdbToken(env: Env, fetcher: Fetch, rejected: string): Promise<string> {
  const saved = await savedToken(env);
  if (usable(saved) && saved.token !== rejected) {
    return saved.token;
  }

  const fresh = await newToken(env, fetcher);
  const written = await env.ART.put(TOKEN_KEY, JSON.stringify(fresh), saved === null ? undefined : { onlyIf: { etagMatches: saved.etag } });
  if (written === null) {
    // Another request saved a token first: use theirs, so every request settles on one.
    const theirs = await savedToken(env);
    if (usable(theirs) && theirs.token !== rejected) {
      return theirs.token;
    }
  }

  return fresh.token;
}

/** A new app token from Twitch. Its value is never put in an error message. */
async function newToken(env: Env, fetcher: Fetch): Promise<{ token: string; expires: number }> {
  const form = new URLSearchParams({ client_id: env.IGDB_CLIENT_ID!, client_secret: env.IGDB_CLIENT_SECRET!, grant_type: "client_credentials" });
  const response = await upstream(fetcher, TWITCH_TOKEN, { method: "POST", body: form });
  if (!response.ok) {
    await response.body?.cancel();
    throw new UpstreamError(`Twitch token returned ${response.status}`);
  }

  let json: { access_token?: unknown; expires_in?: unknown };
  try {
    json = (await response.json()) as typeof json;
  } catch {
    throw new UpstreamError("Twitch token response was malformed.");
  }

  if (typeof json.access_token !== "string" || json.access_token.length === 0 || typeof json.expires_in !== "number") {
    throw new UpstreamError("Twitch token response was malformed.");
  }

  return { token: json.access_token, expires: Date.now() + json.expires_in * 1000 };
}
