import { igdbRows, igdbToken, upstream, UpstreamError, type Env, type Fetch } from "./upstream";

/**
 * Explore's "On sale" view: the current best price of games Explore suggested, from IsThereAnyDeal (ITAD).
 * The app sends only IGDB game IDs and a two-letter country code (prices are regional). The proxy maps each
 * IGDB ID to an ITAD game: by the game's Steam app ID from IGDB, else by IGDB's own name for it (never a title
 * from the request, so one caller can't decide another's match). Both lookups and prices are kept in R2 and
 * shared by everyone: the mapping for a month, a price for an hour.
 */
export const ITAD_API = "https://api.isthereanydeal.com";

/** ITAD's shop ID for Steam. */
const ITAD_STEAM = 61;

/** IGDB external game source for Steam. */
const IGDB_STEAM = 1;

/** Games one sale request may ask about (Explore suggests at most 24). */
export const MAX_SALE_GAMES = 30;

/** How long a found ITAD game is remembered, and how long "ITAD doesn't know this game". */
export const MAPPING_TTL_MS = 30 * 24 * 3600 * 1000;
export const NO_MAPPING_TTL_MS = 7 * 24 * 3600 * 1000;

/** How long a price (or "not on sale") is used before ITAD is asked again. */
export const PRICE_TTL_MS = 3600 * 1000;

/** A game's best current deal, as the app gets it. */
export interface SaleDeal {
  shop: string;
  price: number;
  regular: number;
  currency: string;
  /** Percent off, 1-100. */
  cut: number;
  /** ISO 8601, or null when the store doesn't say. */
  expiry: string | null;
  /** ITAD's link to the deal (it redirects to the store). */
  url: string;
  /** The lowest price ITAD has ever seen for this game. */
  low: boolean;
}

export type SaleResult = SaleDeal | "none" | "later";

/** Asks for one upstream call: false when a rate limit says no. */
export type MayCall = (upstream: "igdb" | "itad") => Promise<boolean>;

const ITAD_ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const SHOP_NAME = /^[\p{L}\p{N} .&'!+:()-]{1,40}$/u;
const CURRENCY = /^[A-Z]{3}$/;
const DEAL_HOSTS = new Set(["itad.link", "isthereanydeal.com", "next.isthereanydeal.com"]);

/** A two-letter country code (ISO 3166-1 alpha-2, upper case); null when it isn't one. */
export function parseCountry(value: unknown): string | null {
  return typeof value === "string" && /^[A-Z]{2}$/.test(value) ? value : null;
}

const mappingKey = (igdb: number) => `sale/v1/itad/${igdb}`;
const priceKey = (country: string, itad: string) => `sale/v1/price/${country}/${itad}`;

/** The best current deal for each game, in the order asked; "later" for games the limits or an outage left out. */
export async function findSales(env: Env, fetcher: Fetch, games: number[], country: string, mayCall: MayCall,
  now = Date.now()): Promise<SaleResult[]> {
  const itadFor = new Map<number, string | null>();
  for (const igdb of games) {
    const saved = await readJson(env, mappingKey(igdb), now, (v) => (v?.id === null ? NO_MAPPING_TTL_MS : MAPPING_TTL_MS));
    if (saved !== undefined && (saved.id === null || (typeof saved.id === "string" && ITAD_ID.test(saved.id)))) {
      itadFor.set(igdb, saved.id);
    }
  }

  const unmapped = games.filter((g) => !itadFor.has(g));
  if (unmapped.length > 0) {
    try {
      const found = await mapToItad(env, fetcher, unmapped, mayCall);
      for (const [igdb, id] of found) {
        itadFor.set(igdb, id);
        await env.ART.put(mappingKey(igdb), JSON.stringify({ id }), { httpMetadata: { contentType: "application/json" } });
      }
    } catch (e) {
      if (!(e instanceof UpstreamError)) {
        throw e;
      }
      // Left unmapped: those games come back "later".
    }
  }

  const deals = new Map<string, SaleDeal | null>();
  const ids = [...new Set([...itadFor.values()].filter((v): v is string => v !== null))];
  for (const id of ids) {
    const saved = await readJson(env, priceKey(country, id), now, () => PRICE_TTL_MS);
    if (saved !== undefined) {
      const deal = saved.none === true ? null : checkDeal(saved);
      if (saved.none === true || deal !== null) {
        deals.set(id, deal);
      }
    }
  }

  const unpriced = ids.filter((id) => !deals.has(id));
  if (unpriced.length > 0 && (await mayCall("itad"))) {
    try {
      for (const [id, deal] of await itadPrices(env, fetcher, unpriced, country)) {
        deals.set(id, deal);
        await env.ART.put(priceKey(country, id), JSON.stringify(deal ?? { none: true }), { httpMetadata: { contentType: "application/json" } });
      }
    } catch (e) {
      if (!(e instanceof UpstreamError)) {
        throw e;
      }
    }
  }

  return games.map((igdb) => {
    if (!itadFor.has(igdb)) {
      return "later";
    }

    const id = itadFor.get(igdb)!;
    if (id === null) {
      return "none";
    }

    return deals.has(id) ? deals.get(id) ?? "none" : "later";
  });
}

/**
 * ITAD game IDs for these IGDB games: by Steam app ID first, then by IGDB's name. A game IGDB or ITAD
 * answered for and that still has no match is mapped to null; a game a refused or failed call left out
 * isn't in the result at all (so nothing is remembered for it).
 */
async function mapToItad(env: Env, fetcher: Fetch, games: number[], mayCall: MayCall): Promise<Map<number, string | null>> {
  const result = new Map<number, string | null>();
  if (!(await mayCall("igdb"))) {
    return result;
  }

  const token = await igdbToken(env, fetcher);
  const list = games.join(",");
  const external = await igdbRows(env, fetcher, token, "external_games",
    `fields game, uid; where game = (${list}) & external_game_source = ${IGDB_STEAM}; limit 500;`);
  const steam = new Map<number, string>();
  for (const row of external) {
    const game = typeof row?.game === "number" ? row.game : row?.game?.id;
    const uid = row?.uid;
    if (games.includes(game) && typeof uid === "string" && /^[1-9][0-9]{0,9}$/.test(uid) && !steam.has(game)) {
      steam.set(game, uid);
    }
  }

  if (steam.size > 0) {
    if (!(await mayCall("itad"))) {
      // Refused: none of these is looked up by name instead, so none gets a wrong "not on ITAD".
      return result;
    }

    const byShop = await itadPost(env, fetcher, `/lookup/id/shop/${ITAD_STEAM}/v1`, [...steam.values()].map((u) => `app/${u}`));
    for (const [game, uid] of steam) {
      const id = byShop?.[`app/${uid}`];
      if (typeof id === "string" && ITAD_ID.test(id)) {
        result.set(game, id);
      }
    }
  }

  // Not on Steam, or Steam's entry unknown to ITAD: IGDB's own name for it, matched exactly by ITAD.
  const rest = games.filter((g) => !result.has(g));
  if (rest.length === 0 || !(await mayCall("igdb"))) {
    return result;
  }

  const named = await igdbRows(env, fetcher, token, "games", `fields id, name; where id = (${rest.join(",")}); limit ${rest.length};`);
  const names = new Map<number, string>();
  for (const row of named) {
    const name = typeof row?.name === "string" ? row.name.normalize("NFC").trim() : "";
    if (rest.includes(row?.id) && name.length > 0 && name.length <= 120) {
      names.set(row.id, name);
    }
  }

  if (names.size > 0) {
    if (!(await mayCall("itad"))) {
      return result;
    }

    const byTitle = await itadPost(env, fetcher, "/lookup/id/title/v1", [...new Set(names.values())]);
    for (const [game, name] of names) {
      const id = byTitle?.[name];
      result.set(game, typeof id === "string" && ITAD_ID.test(id) ? id : null);
    }
  }

  // IGDB knows nothing by these IDs, or ITAD has no such title: remembered as "not on ITAD" for a week.
  for (const g of rest) {
    if (!result.has(g)) {
      result.set(g, null);
    }
  }

  return result;
}

/** Each game's best current deal in this country (lowest price with a cut), or null when none is on sale. */
async function itadPrices(env: Env, fetcher: Fetch, ids: string[], country: string): Promise<Map<string, SaleDeal | null>> {
  const rows = await itadPost(env, fetcher, `/games/prices/v3?country=${country}&deals=true&vouchers=false`, ids, true);
  const result = new Map<string, SaleDeal | null>(ids.map((id) => [id, null]));
  if (!Array.isArray(rows)) {
    // A country ITAD doesn't price in (a 400), or an odd answer: nothing on sale (kept for an hour, like any price).
    return result;
  }

  for (const row of rows.slice(0, ids.length * 2)) {
    const id = row?.id;
    if (typeof id !== "string" || !result.has(id) || !Array.isArray(row.deals)) {
      continue;
    }

    const low = row?.historyLow?.all?.amount;
    let best: SaleDeal | null = null;
    for (const d of row.deals.slice(0, 100)) {
      const deal = checkDeal({
        shop: d?.shop?.name,
        price: d?.price?.amount,
        regular: d?.regular?.amount,
        currency: d?.price?.currency,
        cut: d?.cut,
        expiry: d?.expiry ?? null,
        url: d?.url,
        low: typeof low === "number" && typeof d?.price?.amount === "number" && d.price.amount <= low
          && d?.price?.currency === row?.historyLow?.all?.currency,
      });
      if (deal !== null && d?.regular?.currency === deal.currency && (best === null || deal.price < best.price)) {
        best = deal;
      }
    }

    result.set(id, best);
  }

  return result;
}

/** A deal with every field checked; null when anything is off. Used on ITAD's answer and on saved copies. */
export function checkDeal(d: any): SaleDeal | null {
  if (d === null || typeof d !== "object") {
    return null;
  }

  const shop = typeof d.shop === "string" ? d.shop.normalize("NFC").trim() : "";
  const money = (n: unknown) => typeof n === "number" && Number.isFinite(n) && n >= 0 && n < 100_000;
  const cut = d.cut;
  let expiry: string | null = null;
  if (d.expiry !== null && d.expiry !== undefined) {
    const t = typeof d.expiry === "string" && d.expiry.length <= 40 ? Date.parse(d.expiry) : NaN;
    if (Number.isNaN(t)) {
      return null;
    }

    expiry = new Date(t).toISOString();
  }

  let url: URL;
  try {
    url = new URL(typeof d.url === "string" && d.url.length <= 200 ? d.url : "");
  } catch {
    return null;
  }

  if (!SHOP_NAME.test(shop) || !money(d.price) || !money(d.regular) || d.price >= d.regular
    || typeof d.currency !== "string" || !CURRENCY.test(d.currency)
    || !Number.isInteger(cut) || cut < 1 || cut > 100
    || url.protocol !== "https:" || !DEAL_HOSTS.has(url.hostname) || url.port !== "" || url.username !== "" || url.password !== "") {
    return null;
  }

  return {
    shop,
    price: Math.round(d.price * 100) / 100,
    regular: Math.round(d.regular * 100) / 100,
    currency: d.currency,
    cut,
    expiry,
    url: url.href,
    low: d.low === true,
  };
}

/**
 * POSTs a JSON list to ITAD with the Worker's key. Anything but a success throws, so nothing is remembered from it:
 * ITAD says "no such game" with a 200, never an error. With `refusable`, a 400 is null instead.
 */
async function itadPost(env: Env, fetcher: Fetch, path: string, body: string[], refusable = false): Promise<any> {
  const response = await upstream(fetcher, `${ITAD_API}${path}`, {
    method: "POST",
    headers: { "ITAD-API-Key": env.ITAD_API_KEY!, "Content-Type": "application/json" },
    body: JSON.stringify(body),
    redirect: "manual",
  });
  if (refusable && response.status === 400) {
    return null;
  }

  if (!response.ok) {
    // A bad key, a refused request or an unexpected redirect is a fault on our side, not an answer about the game.
    throw new UpstreamError(`ITAD returned ${response.status}`);
  }

  try {
    return await response.json();
  } catch {
    throw new UpstreamError("ITAD returned malformed JSON");
  }
}

/** A saved JSON value still within its time to live; undefined when there's none, it's damaged or it's too old. */
async function readJson(env: Env, key: string, now: number, ttl: (value: any) => number): Promise<any> {
  const hit = await env.ART.get(key);
  if (hit === null) {
    return undefined;
  }

  let value: any;
  try {
    value = JSON.parse(await new Response(hit.body).text());
  } catch {
    return undefined;
  }

  return now - hit.uploaded.getTime() < ttl(value) ? value : undefined;
}

/** The request's games and country; null when anything is off. */
export function parseSaleRequest(raw: string): { games: number[]; country: string } | null {
  let parsed: any;
  try {
    parsed = JSON.parse(raw);
  } catch {
    return null;
  }

  const country = parseCountry(parsed?.country);
  const list = parsed?.games;
  if (country === null || !Array.isArray(list) || list.length === 0 || list.length > MAX_SALE_GAMES) {
    return null;
  }

  const games: number[] = [];
  for (const g of list) {
    if (typeof g !== "number" || !Number.isSafeInteger(g) || g < 1 || g > 10_000_000) {
      return null;
    }

    games.push(g);
  }

  return new Set(games).size === games.length ? { games, country } : null;
}
