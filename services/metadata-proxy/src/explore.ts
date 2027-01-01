import type { Source } from "./ids";
import { IGDB_EXTERNAL, igdbExternal, igdbRows, igdbAuth, igdbSearches, isRow, UpstreamError, type IgdbAuth, type Env, type Fetch } from "./upstream";

/**
 * What the Explore page needs about one game the player owns: its IGDB tags (to learn what they like) and
 * IGDB's "similar games" for it (the candidates). The app scores everything on the player's PC: the proxy
 * only ever sees one store ID and title at a time, exactly like a cover request, never play time or the
 * whole library. Every field is checked and capped here, and again in the app.
 */
export interface ExploreGame {
  /** IGDB's game ID, so the app can tell which suggestions it already owns. */
  igdb: number;
  name: string;
  /** IGDB URL slug (a-z, 0-9, "-"), for "View on IGDB". */
  slug: string | null;
  /** IGDB cover image ID, served by /v1/image/cover/{id}. */
  cover: string | null;
  genres: string[];
  themes: string[];
  modes: string[];
  developers: string[];
  /** IGDB total rating, 0-100, and how many ratings it averages. */
  rating: number | null;
  ratings: number;
  released: string | null;
}

export interface ExploreInfo extends ExploreGame {
  v: 1;
  similar: ExploreGame[];
}

const MAX_TAGS = 6;
const MAX_DEVELOPERS = 3;
const MAX_SIMILAR = 10;
const IMAGE_ID = /^[a-z0-9]{1,40}$/;
const SLUG = /^[a-z0-9][a-z0-9-]{0,119}$/;

export const GAME_FIELDS = [
  "id",
  "name",
  "slug",
  "cover.image_id",
  "genres.name",
  "themes.name",
  "game_modes.name",
  "involved_companies.developer",
  "involved_companies.company.name",
  "total_rating",
  "total_rating_count",
  "first_release_date",
];

/** The owned game's own fields, then the same fields for each of its similar games. */
export const EXPLORE_FIELDS = [...GAME_FIELDS, ...GAME_FIELDS.map((f) => `similar_games.${f}`)];

/** The game's explore info and whether it was found by title. Null: IGDB has no such game. Throws UpstreamError. */
export async function findIgdbExplore(env: Env, fetcher: Fetch, source: Source, id: string, title: string | null): Promise<{ info: ExploreInfo; byTitle: boolean } | null> {
  const token = await igdbAuth(env, fetcher);

  const external = igdbExternal(source, id);
  if (external !== undefined) {
    const rows = await igdbRows(env, fetcher, token, "external_games",
      `fields ${EXPLORE_FIELDS.map((f) => `game.${f}`).join(", ")}; where uid = "${external.uid}" & external_game_source = ${external.source}; limit 1;`);
    const info = shapeExplore(rows[0]?.game);
    if (info !== null) {
      return { info, byTitle: false };
    }
  }

  for (const where of igdbSearches(source, id, title)) {
    const rows = await igdbRows(env, fetcher, token, "games",
      `fields ${EXPLORE_FIELDS.join(", ")}; where ${where}; sort total_rating_count desc; limit 1;`);
    const info = shapeExplore(rows[0]);
    if (info !== null) {
      return { info, byTitle: true };
    }
  }

  return null;
}

/** Only the fields the app uses, checked and capped; null when it isn't a game with an ID and a name. */
export function shapeExplore(game: any): ExploreInfo | null {
  const own = shapeGame(game);
  if (own === null) {
    return null;
  }

  const similar: ExploreGame[] = [];
  for (const s of Array.isArray(game.similar_games) ? game.similar_games.slice(0, 32) : []) {
    const g = shapeGame(s);
    if (g !== null && g.igdb !== own.igdb && !similar.some((x) => x.igdb === g.igdb)) {
      similar.push(g);
    }

    if (similar.length === MAX_SIMILAR) {
      break;
    }
  }

  return { v: 1, ...own, similar };
}

export function shapeGame(game: any): ExploreGame | null {
  if (game === null || typeof game !== "object") {
    return null;
  }

  const igdb = game.id;
  const name = line(game.name, 120);
  if (typeof igdb !== "number" || !Number.isSafeInteger(igdb) || igdb <= 0 || name === null) {
    return null;
  }

  const companies: any[] = Array.isArray(game.involved_companies) ? game.involved_companies : [];
  const rating = typeof game.total_rating === "number" && Number.isFinite(game.total_rating)
    ? Math.round(Math.min(100, Math.max(0, game.total_rating)) * 10) / 10 : null;
  const count = typeof game.total_rating_count === "number" && Number.isFinite(game.total_rating_count)
    ? Math.min(1_000_000, Math.max(0, Math.floor(game.total_rating_count))) : 0;

  return {
    igdb,
    name,
    slug: typeof game.slug === "string" && SLUG.test(game.slug) ? game.slug : null,
    cover: typeof game.cover?.image_id === "string" && IMAGE_ID.test(game.cover.image_id) ? game.cover.image_id : null,
    genres: names(game.genres, 40, MAX_TAGS),
    themes: names(game.themes, 40, MAX_TAGS),
    modes: names(game.game_modes, 40, MAX_TAGS),
    developers: unique(companies.filter((c) => c?.developer === true).map((c) => line(c?.company?.name, 80)), MAX_DEVELOPERS),
    rating,
    ratings: rating === null ? 0 : count,
    released: date(game.first_release_date),
  };
}

function names(list: unknown, max: number, count: number): string[] {
  return unique((Array.isArray(list) ? list.slice(0, 32) : []).map((g: any) => line(g?.name, max)), count);
}

function unique(values: (string | null)[], max: number): string[] {
  return [...new Set(values.filter((v): v is string => v !== null))].slice(0, max);
}

function line(value: unknown, max: number): string | null {
  if (typeof value !== "string") {
    return null;
  }

  const text = value.normalize("NFC").replace(/[\u0000-\u001f\u007f-\u009f​-‏‪-‮⁦-⁩]/gu, " ").replace(/\s+/gu, " ").trim();
  return text.length === 0 ? null : text.length <= max ? text : text.slice(0, max - 1).trimEnd() + "…";
}

function date(value: unknown): string | null {
  if (typeof value !== "number" || !Number.isFinite(value) || value < -631152000 || value > 4102444800) {
    return null;
  }

  return new Date(value * 1000).toISOString().slice(0, 10);
}

/** One game in a batch: a checked store ID and the cleaned title (null when the app sent none). */
export interface BatchGame {
  source: Source;
  id: string;
  title: string | null;
}

/** What a batch found for one game: its info (and whether by title), "none" (IGDB has no such game) or "later" (not reached). */
export type BatchResult = { info: ExploreInfo; byTitle: boolean } | "none" | "later";

/** IGDB's own limits (api-docs.igdb.com): 4 requests a second for the whole app, at most 10 queries in one multiquery. */
export const IGDB_SPACING_MS = 260;
export const MULTIQUERY_MAX = 10;
/** IGDB calls one batch may make; whatever isn't found by then comes back "later" and the app asks again. */
export const MAX_BATCH_CALLS = 6;

type Query = { kind: "external"; external: number; ids: string[] } | { kind: "title"; game: number; where: string };

/**
 * Explore info for up to 20 games in a few IGDB calls instead of one call per game: one multiquery holds the
 * Steam and GOG ID lookups (one query per store, every ID at once) and up to eight title searches, and each
 * further call holds up to ten more searches (the next name to try for each game still missing). Calls are
 * spaced out to stay under IGDB's 4 a second, and every call must pass mayCall (the rate limits: one token per
 * IGDB call, like the one-game routes). A refused call or an IGDB failure ends the batch: games not reached are "later".
 */
export async function findIgdbExploreBatch(env: Env, fetcher: Fetch, games: BatchGame[], mayCall: () => Promise<boolean>,
  sleep: (ms: number) => Promise<void> = (ms) => new Promise((r) => setTimeout(r, ms))): Promise<BatchResult[]> {
  const results: BatchResult[] = games.map(() => "later");
  const names = games.map((g) => igdbSearches(g.source, g.id, g.title));
  const nextName = games.map(() => 0);
  const queue: Query[] = [];

  // Games IGDB knows by a store ID go first, one query per IGDB external source; the rest start with their first title.
  const lookups = games.map((g) => igdbExternal(g.source, g.id));
  for (const external of new Set(lookups.flatMap((l) => (l === undefined ? [] : [l.source])))) {
    const ids = [...new Set(lookups.flatMap((l) => (l?.source === external ? [l.uid] : [])))];
    queue.push({ kind: "external", external, ids });
  }

  const tryNextName = (i: number) => {
    const where = names[i][nextName[i]++];
    if (where === undefined) {
      results[i] = "none";
    } else {
      // A game's next search goes ahead of games not started yet, so even a batch nothing is found for
      // finishes some of them (remembered as misses) instead of answering "later" for all, every time.
      const query: Query = { kind: "title", game: i, where };
      if (nextName[i] > 1) {
        queue.unshift(query);
      } else {
        queue.push(query);
      }
    }
  };

  games.forEach((_, i) => {
    if (lookups[i] === undefined) {
      tryNextName(i);
    }
  });

  let token: IgdbAuth;
  try {
    token = await igdbAuth(env, fetcher);
  } catch (e) {
    if (e instanceof UpstreamError) {
      return results;
    }

    throw e;
  }

  for (let call = 0; call < MAX_BATCH_CALLS && queue.length > 0; call++) {
    if (call > 0) {
      await sleep(IGDB_SPACING_MS);
    }

    if (!(await mayCall())) {
      break;
    }

    // A title with a brace could end a multiquery block early, so such a search goes on its own.
    const braced = (q: Query) => q.kind === "title" && /[{}]/u.test(q.where);
    const cut = braced(queue[0]) ? 1 : queue.slice(0, MULTIQUERY_MAX).findIndex(braced);
    const round = queue.splice(0, cut === -1 ? MULTIQUERY_MAX : cut);
    let answers: (any[] | null)[];
    try {
      answers = await runQueries(env, fetcher, token, round);
    } catch (e) {
      if (e instanceof UpstreamError) {
        break;
      }

      throw e;
    }

    round.forEach((q, n) => {
      const rows = answers[n];
      if (rows === null) {
        // IGDB's answer to this query was missing or malformed: these games stay "later" (asked again), never "none".
        return;
      }

      if (q.kind === "external") {
        const byUid = new Map<string, ExploreInfo>();
        for (const row of rows) {
          const info = shapeExplore(row?.game);
          if (typeof row?.uid === "string" && info !== null && !byUid.has(row.uid)) {
            byUid.set(row.uid, info);
          }
        }

        games.forEach((_, i) => {
          const lookup = lookups[i];
          if (lookup?.source !== q.external) {
            return;
          }

          const info = byUid.get(lookup.uid);
          if (info !== undefined) {
            results[i] = { info, byTitle: false };
          } else {
            tryNextName(i);
          }
        });
      } else {
        const info = shapeExplore(rows[0]);
        if (info !== null) {
          results[q.game] = { info, byTitle: true };
        } else {
          tryNextName(q.game);
        }
      }
    });
  }

  // Searches still queued were never sent: those games are "later", not "none".
  for (const q of queue) {
    if (q.kind === "title") {
      results[q.game] = "later";
    }
  }

  return results;
}

/**
 * The rows of each query, in order: one plain request for a single query, else one multiquery. A query whose
 * part of a multiquery answer is missing or malformed gets null, so only its games are asked again later.
 */
async function runQueries(env: Env, fetcher: Fetch, token: IgdbAuth, round: Query[]): Promise<(any[] | null)[]> {
  const body = (q: Query) => q.kind === "external"
    ? `fields uid, ${EXPLORE_FIELDS.map((f) => `game.${f}`).join(", ")}; where uid = (${q.ids.map((id) => `"${id}"`).join(",")}) & external_game_source = ${q.external}; limit ${Math.min(500, q.ids.length * 4)};`
    : `fields ${EXPLORE_FIELDS.join(", ")}; where ${q.where}; sort total_rating_count desc; limit 1;`;
  const endpoint = (q: Query) => (q.kind === "external" ? "external_games" : "games");

  if (round.length === 1) {
    return [await igdbRows(env, fetcher, token, endpoint(round[0]), body(round[0]))];
  }

  const rows = await igdbRows(env, fetcher, token, "multiquery",
    round.map((q, n) => `query ${endpoint(q)} "q${n}" {\n${body(q)}\n};`).join("\n"));
  return round.map((_, n) => {
    const parts = rows.filter((r) => r.name === `q${n}`);
    const result = parts.length === 1 ? parts[0].result : undefined;
    return Array.isArray(result) && result.every(isRow) ? result : null;
  });
}
