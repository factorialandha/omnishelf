import { GAME_FIELDS, shapeGame, type ExploreGame } from "./explore";
import { igdbRows, igdbAuth, UpstreamError, type Env, type Fetch } from "./upstream";

/**
 * Explore's "New" and "Upcoming" lists and its genre filters: the same lists for everyone, so nothing about
 * the player is sent (no ID, no title, no library). Only PC games (IGDB platform 6) of a playable kind:
 * main games, standalone expansions, remakes, remasters and expanded games, never DLC, bundles or mods.
 */
export type DiscoverKind = "new" | "upcoming";

/** A listed game: the Explore fields, plus IGDB follower count and how exact its PC release date is. */
export interface DiscoverGame extends ExploreGame {
  hypes: number;
  /** "day", "month", "quarter" or "year": "Coming 2027" when only the year is known. */
  precision: "day" | "month" | "quarter" | "year";
}

export interface Genre {
  id: number;
  name: string;
}

/** How many games one list holds. */
export const DISCOVER_LIMIT = 40;
/** "New": released in the last 90 days. "Upcoming": the next year. */
const NEW_DAYS = 90;
const UPCOMING_DAYS = 365;
const PC = 6;
const PLAYABLE_TYPES = "0,4,8,9,10";
const GENRE_NAME = /^[\p{L}\p{N} &'/(),.+-]{1,40}$/u;

/** IGDB's genres, by name; checked and capped. Throws UpstreamError when IGDB can't answer. */
export async function findGenres(env: Env, fetcher: Fetch): Promise<Genre[]> {
  const token = await igdbAuth(env, fetcher);
  const rows = await igdbRows(env, fetcher, token, "genres", "fields id, name; sort name asc; limit 100;");
  const genres: Genre[] = [];
  for (const row of rows) {
    const id = row?.id;
    const name = typeof row?.name === "string" ? row.name.normalize("NFC").trim() : "";
    if (typeof id === "number" && Number.isSafeInteger(id) && id > 0 && GENRE_NAME.test(name) && !genres.some((g) => g.id === id)) {
      genres.push({ id, name });
    }
  }

  // IGDB always lists genres: none (or none usable) is a bad answer, not a fact worth keeping for a week.
  if (genres.length === 0) {
    throw new UpstreamError("IGDB listed no usable genres");
  }

  return genres.slice(0, 60);
}

/** The newest or most awaited PC games, optionally of one genre (an ID from findGenres), most hyped first. */
export async function findDiscover(env: Env, fetcher: Fetch, kind: DiscoverKind, genre: number | null, nowMs: number): Promise<DiscoverGame[]> {
  const now = Math.floor(nowMs / 1000);
  const day = 24 * 3600;
  const when = kind === "new"
    ? `first_release_date >= ${now - NEW_DAYS * day} & first_release_date <= ${now}`
    : `first_release_date > ${now} & first_release_date <= ${now + UPCOMING_DAYS * day}`;
  const byGenre = genre === null ? "" : ` & genres = (${genre})`;
  const token = await igdbAuth(env, fetcher);
  const rows = await igdbRows(env, fetcher, token, "games",
    `fields ${[...GAME_FIELDS, "hypes", "release_dates.platform", "release_dates.date", "release_dates.date_format"].join(", ")}; where platforms = (${PC}) & game_type = (${PLAYABLE_TYPES}) & ${when}${byGenre}; sort hypes desc; limit ${DISCOVER_LIMIT};`);
  const games: DiscoverGame[] = [];
  for (const row of rows) {
    const g = shapeGame(row);
    if (g !== null && !games.some((x) => x.igdb === g.igdb)) {
      const hypes = typeof row.hypes === "number" && Number.isFinite(row.hypes) ? Math.min(10_000_000, Math.max(0, Math.floor(row.hypes))) : 0;
      games.push({ ...g, hypes, precision: precision(row) });
    }
  }

  // Rows that all fail to shape are a bad answer, and so is an empty list without a genre (there are always new
  // and upcoming PC games): stored, either would blank the list for everyone for hours.
  if ((rows.length > 0 && games.length === 0) || (genre === null && rows.length === 0)) {
    throw new UpstreamError("IGDB returned no usable games");
  }

  return games;
}

/**
 * How exact the PC release date is (IGDB date formats: 0 day, 1 month, 2 year, 3-6 a quarter, 7 TBD). The
 * earliest PC release decides; anything unexpected counts as a whole year, so no date is shown more exact than it is.
 */
function precision(row: any): DiscoverGame["precision"] {
  const dates: any[] = Array.isArray(row?.release_dates) ? row.release_dates.slice(0, 40) : [];
  const pc = dates
    .filter((d) => (typeof d?.platform === "number" ? d.platform : d?.platform?.id) === PC && typeof d?.date === "number")
    .sort((a, b) => a.date - b.date)[0];
  const format = typeof pc?.date_format === "number" ? pc.date_format : pc?.date_format?.id;
  return format === 0 ? "day" : format === 1 ? "month" : format >= 3 && format <= 6 ? "quarter" : "year";
}
