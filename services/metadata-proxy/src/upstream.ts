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
  /** IGDB calls for the whole app (one shared key), under IGDB's own 4 a second. Explore batches only. */
  IGDB_LIMIT?: RateLimiter;
  /** IsThereAnyDeal calls for the whole app (one shared key), under ITAD's 1,000 per 5 minutes. */
  ITAD_LIMIT?: RateLimiter;
  /** "true" on deployed Workers (wrangler.toml [vars]): a missing rate-limit binding then fails closed with 503. */
  REQUIRE_LIMITS?: string;
  /** Usage summaries, per client IP (a summary is weekly, so this is tight). */
  STATS_LIMIT?: RateLimiter;
  /** Workers Analytics Engine dataset for opt-in usage stats (stats.ts). */
  STATS?: import("./stats").StatsSink;
}

export type Fetch = (input: string, init?: RequestInit) => Promise<Response>;

/** Thrown when an upstream fails (timeout, network error, 5xx, bad token): retry later, never remember a miss. */
export class UpstreamError extends Error {}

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
 * title's searchNames. The title is already clean (cleanTitle: no quotes or backslashes); the rest is our own data.
 */
export function igdbSearches(source: Source, id: string, title: string | null): string[] {
  const known = source === "battlenet" && Object.hasOwn(BATTLENET_IGDB, id) ? BATTLENET_IGDB[id] : [];
  const names = title === null ? [] : searchNames(title).map(byName);
  return [...new Set([...known, ...names])];
}

/**
 * The best portrait cover IGDB has for this game, and whether it was found by title (true) or by store ID.
 * Null means IGDB answered and has no cover. Throws UpstreamError when IGDB couldn't answer.
 */
export async function findIgdbCover(env: Env, fetcher: Fetch, source: Source, id: string, title: string | null): Promise<{ url: string; byTitle: boolean } | null> {
  const token = await igdbToken(env, fetcher);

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

async function igdbQuery(env: Env, fetcher: Fetch, token: string, endpoint: string, body: string,
  pick: (row: any) => unknown): Promise<string | null> {
  const rows = await igdbRows(env, fetcher, token, endpoint, body);
  const value = pick(rows[0]);
  return typeof value === "string" ? value : null;
}

/** The rows an IGDB query returns (an empty list when it found nothing). Throws UpstreamError when IGDB couldn't answer. */
export async function igdbRows(env: Env, fetcher: Fetch, token: string, endpoint: string, body: string): Promise<any[]> {
  const response = await upstream(fetcher, `${IGDB_API}/${endpoint}`, {
    method: "POST",
    headers: { "Client-ID": env.IGDB_CLIENT_ID!, Authorization: `Bearer ${token}`, "Content-Type": "text/plain" },
    body,
  });
  if (!response.ok) {
    throw new UpstreamError(`IGDB ${endpoint} returned ${response.status}`);
  }

  let rows: unknown;
  try {
    rows = await response.json();
  } catch {
    throw new UpstreamError(`IGDB ${endpoint} returned malformed JSON`);
  }

  return Array.isArray(rows) ? rows : [];
}

/** A Twitch app token for IGDB, kept in R2 until shortly before it expires. */
export async function igdbToken(env: Env, fetcher: Fetch): Promise<string> {
  if (!env.IGDB_CLIENT_ID || !env.IGDB_CLIENT_SECRET) {
    throw new UpstreamError("IGDB keys are not set.");
  }

  const cached = await env.ART.get(TOKEN_KEY);
  if (cached !== null) {
    const saved = (await cached.json()) as { token: string; expires: number };
    if (saved.expires > Date.now() + 60_000) {
      return saved.token;
    }
  }

  const form = new URLSearchParams({ client_id: env.IGDB_CLIENT_ID, client_secret: env.IGDB_CLIENT_SECRET, grant_type: "client_credentials" });
  const response = await upstream(fetcher, TWITCH_TOKEN, { method: "POST", body: form });
  if (!response.ok) {
    throw new UpstreamError(`Twitch token returned ${response.status}`);
  }

  const json = (await response.json()) as { access_token?: string; expires_in?: number };
  if (typeof json.access_token !== "string" || typeof json.expires_in !== "number") {
    throw new UpstreamError("Twitch token response was malformed.");
  }

  await env.ART.put(TOKEN_KEY, JSON.stringify({ token: json.access_token, expires: Date.now() + json.expires_in * 1000 }));
  return json.access_token;
}
