import type { Source } from "./ids";
import { IGDB_EXTERNAL, igdbExternal, IGDB_IMAGES, igdbRows, igdbToken, igdbSearches, type Env, type Fetch } from "./upstream";

/**
 * What the game page shows about a game, from IGDB. Every field is optional in practice: the app hides a
 * section that has nothing, so an empty list or null is a normal answer, never an error.
 */
export interface GameDetails {
  v: 1;
  summary: string | null;
  genres: string[];
  developers: string[];
  publishers: string[];
  /** First release, as YYYY-MM-DD (UTC). */
  released: string | null;
  /** IGDB image IDs, served by /v1/image/art/{id} and /v1/image/shot/{id}. */
  artworks: string[];
  screenshots: string[];
}

export const MAX_SUMMARY = 3000;
const MAX_GENRES = 6;
const MAX_COMPANIES = 3;
const MAX_ARTWORKS = 4;
const MAX_SCREENSHOTS = 12;
const IMAGE_ID = /^[a-z0-9]{1,40}$/;

/** The image sizes the app asks for: a wide backdrop, a strip thumbnail, and a cover for Explore suggestions. */
export const IMAGE_SIZES = { art: "t_1080p", shot: "t_screenshot_big", cover: "t_cover_big" } as const;
export type ImageKind = keyof typeof IMAGE_SIZES;

export function isImageKind(value: string): value is ImageKind {
  return value === "art" || value === "shot" || value === "cover";
}

export function isImageId(value: string): boolean {
  return IMAGE_ID.test(value);
}

export function imageUrl(kind: ImageKind, id: string): string {
  return `${IGDB_IMAGES}/${IMAGE_SIZES[kind]}/${id}.jpg`;
}

const FIELDS = [
  "summary",
  "genres.name",
  "first_release_date",
  "involved_companies.developer",
  "involved_companies.publisher",
  "involved_companies.company.name",
  "artworks.image_id",
  "screenshots.image_id",
];

/**
 * The game's details and whether it was found by title (true) or by store ID. Null means IGDB answered and
 * has no such game. Throws UpstreamError when IGDB couldn't answer.
 */
export async function findIgdbDetails(env: Env, fetcher: Fetch, source: Source, id: string, title: string | null): Promise<{ details: GameDetails; byTitle: boolean } | null> {
  const token = await igdbToken(env, fetcher);

  const external = igdbExternal(source, id);
  if (external !== undefined) {
    const rows = await igdbRows(env, fetcher, token, "external_games",
      `fields ${FIELDS.map((f) => `game.${f}`).join(", ")}; where uid = "${external.uid}" & external_game_source = ${external.source}; limit 1;`);
    const game = rows[0]?.game;
    if (game !== null && typeof game === "object") {
      return { details: shape(game), byTitle: false };
    }
  }

  for (const where of igdbSearches(source, id, title)) {
    const rows = await igdbRows(env, fetcher, token, "games",
      `fields ${FIELDS.join(", ")}; where ${where}; sort total_rating_count desc; limit 1;`);
    if (rows[0] !== null && typeof rows[0] === "object") {
      return { details: shape(rows[0]), byTitle: true };
    }
  }

  return null;
}

/** Only the fields the app uses, checked and capped, so nothing IGDB sends can reach the app unshaped. */
export function shape(game: any): GameDetails {
  const companies: any[] = Array.isArray(game.involved_companies) ? game.involved_companies : [];
  const names = (role: "developer" | "publisher") =>
    unique(companies.filter((c) => c?.[role] === true).map((c) => line(c?.company?.name, 80)), MAX_COMPANIES);

  return {
    v: 1,
    summary: prose(game.summary),
    genres: unique((Array.isArray(game.genres) ? game.genres : []).map((g: any) => line(g?.name, 40)), MAX_GENRES),
    developers: names("developer"),
    publishers: names("publisher"),
    released: date(game.first_release_date),
    artworks: images(game.artworks, MAX_ARTWORKS),
    screenshots: images(game.screenshots, MAX_SCREENSHOTS),
  };
}

/** True when the game page would have nothing to show from it. */
export function isEmpty(d: GameDetails): boolean {
  return d.summary === null && d.genres.length === 0 && d.developers.length === 0 && d.publishers.length === 0
    && d.released === null && d.artworks.length === 0 && d.screenshots.length === 0;
}

function unique(values: (string | null)[], max: number): string[] {
  return [...new Set(values.filter((v): v is string => v !== null))].slice(0, max);
}

/** One line of plain text: no control characters, collapsed spaces, at most max characters. */
function line(value: unknown, max: number): string | null {
  if (typeof value !== "string") {
    return null;
  }

  const text = value.normalize("NFC").replace(/[\u0000-\u001f\u007f-\u009f​-‏‪-‮⁦-⁩]/gu, " ").replace(/\s+/gu, " ").trim();
  return text.length === 0 ? null : text.length <= max ? text : text.slice(0, max - 1).trimEnd() + "…";
}

/** The summary: paragraphs kept, everything else as in line(), cut at a word near MAX_SUMMARY. */
function prose(value: unknown): string | null {
  if (typeof value !== "string") {
    return null;
  }

  const paragraphs = value.normalize("NFC").split(/\n\s*\n/u).map((p) => line(p, MAX_SUMMARY)).filter((p): p is string => p !== null);
  let text = paragraphs.join("\n\n");
  if (text.length > MAX_SUMMARY) {
    const cut = text.lastIndexOf(" ", MAX_SUMMARY - 1);
    text = text.slice(0, cut > MAX_SUMMARY / 2 ? cut : MAX_SUMMARY - 1).trimEnd() + "…";
  }

  return text.length === 0 ? null : text;
}

function date(value: unknown): string | null {
  // IGDB uses Unix seconds. Anything before 1950 or after 2100 is a placeholder, not a date.
  if (typeof value !== "number" || !Number.isFinite(value) || value < -631152000 || value > 4102444800) {
    return null;
  }

  return new Date(value * 1000).toISOString().slice(0, 10);
}

function images(list: unknown, max: number): string[] {
  const ids = (Array.isArray(list) ? list : []).map((i: any) => (typeof i?.image_id === "string" && IMAGE_ID.test(i.image_id) ? i.image_id : null));
  return unique(ids, max);
}
