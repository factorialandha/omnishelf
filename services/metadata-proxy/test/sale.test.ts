import { describe, expect, it } from "vitest";
import { handle } from "../src/index";
import { checkDeal, parseSaleRequest } from "../src/sale";
import type { Env, Fetch, RateLimiter } from "../src/upstream";

class FakeR2 {
  readonly objects = new Map<string, { data: string; uploaded: Date }>();

  async get(key: string) {
    const o = this.objects.get(key);
    return o ? { body: new TextEncoder().encode(o.data).buffer, uploaded: o.uploaded, json: async () => JSON.parse(o.data) } : null;
  }

  async head(key: string) {
    const o = this.objects.get(key);
    return o ? { uploaded: o.uploaded } : null;
  }

  async put(key: string, data: string) {
    this.objects.set(key, { data, uploaded: new Date() });
  }
}

const A = "018d937f-012f-73b8-ab2c-898516969e6a";
const B = "018d937f-42c6-70a5-a29b-9d8c2e0f7b84";

function limiter(limit: number): RateLimiter {
  const counts = new Map<string, number>();
  return {
    async limit({ key }) {
      const n = (counts.get(key) ?? 0) + 1;
      counts.set(key, n);
      return { success: n <= limit };
    },
  };
}

function deal(shop: string, price: number, regular: number, cut: number, url = "https://itad.link/abc/") {
  return {
    shop: { id: 1, name: shop },
    price: { amount: price, amountInt: price * 100, currency: "GBP" },
    regular: { amount: regular, amountInt: regular * 100, currency: "GBP" },
    cut,
    voucher: null,
    expiry: "2026-12-21T18:00:00+01:00",
    url,
  };
}

/**
 * IGDB: game 100 is Steam app 220, game 200 has no Steam entry and is called "Only Elsewhere", game 300 is
 * unknown everywhere. ITAD knows app/220 as A and "Only Elsewhere" as B; A is on sale at two shops, B isn't.
 */
function setup(keys = true) {
  const r2 = new FakeR2();
  const env = {
    ART: r2 as unknown as R2Bucket,
    ...(keys ? { IGDB_CLIENT_ID: "id", IGDB_CLIENT_SECRET: "secret", ITAD_API_KEY: "itad-key" } : {}),
  } as Env;
  const calls: { url: string; body?: string; headers?: HeadersInit }[] = [];
  const fetcher: Fetch = async (url, init) => {
    calls.push({ url, body: typeof init?.body === "string" ? init.body : undefined, headers: init?.headers });
    if (url.startsWith("https://id.twitch.tv/")) return Response.json({ access_token: "tok", expires_in: 3600 });
    if (url.endsWith("/external_games")) return Response.json([{ game: 100, uid: "220" }]);
    if (url.endsWith("/v4/games")) return Response.json([{ id: 200, name: "Only Elsewhere" }, { id: 300, name: "Nobody Knows" }]);
    if (url.includes("/lookup/id/shop/61/v1")) return Response.json({ "app/220": A });
    if (url.includes("/lookup/id/title/v1")) return Response.json({ "Only Elsewhere": B, "Nobody Knows": null });
    if (url.includes("/games/prices/v3")) {
      return Response.json([
        { id: A, historyLow: { all: { amount: 4.99, currency: "GBP" } }, deals: [deal("Steam", 9.99, 19.99, 50), deal("GOG", 4.99, 19.99, 75)] },
        { id: B, historyLow: null, deals: [] },
      ]);
    }
    return new Response("nope", { status: 404 });
  };
  return { r2, env, calls, fetcher };
}

const post = (body: unknown, ip = "203.0.113.1") => new Request("https://proxy.test/v1/sale", {
  method: "POST",
  headers: { "CF-Connecting-IP": ip, "Content-Type": "application/json" },
  body: typeof body === "string" ? body : JSON.stringify(body),
});

describe("sale route", () => {
  it("finds each game's best deal by Steam ID or IGDB's name, in the order asked", async () => {
    const t = setup();
    const res = await handle(post({ country: "GB", games: [300, 100, 200] }), t.env, t.fetcher);
    expect(res.status).toBe(200);
    expect(res.headers.get("cache-control")).toBe("no-store");
    const body = (await res.json()) as any;
    expect(body.games[0]).toEqual({ none: true });
    expect(body.games[1]).toEqual({
      shop: "GOG", price: 4.99, regular: 19.99, currency: "GBP", cut: 75, expiry: "2026-12-21T17:00:00.000Z", url: "https://itad.link/abc/", low: true,
    });
    expect(body.games[2]).toEqual({ none: true });

    const prices = t.calls.find((c) => c.url.includes("/games/prices/v3"))!;
    expect(prices.url).toContain("country=GB");
    expect(prices.url).toContain("deals=true");
    expect(JSON.parse(prices.body!).sort()).toEqual([A, B].sort());
    expect((prices.headers as Record<string, string>)["ITAD-API-Key"]).toBe("itad-key");
    // The title lookup uses IGDB's names only for games without a Steam match.
    expect(JSON.parse(t.calls.find((c) => c.url.includes("/lookup/id/title/v1"))!.body!)).toEqual(["Only Elsewhere", "Nobody Knows"]);
  });

  it("keeps mappings and prices in R2, so a second ask makes no upstream call", async () => {
    const t = setup();
    await handle(post({ country: "GB", games: [100, 200] }), t.env, t.fetcher);
    expect(t.r2.objects.get("sale/v1/itad/100")!.data).toBe(JSON.stringify({ id: A }));
    expect(t.r2.objects.has(`sale/v1/price/GB/${A}`)).toBe(true);
    const n = t.calls.length;

    const again = (await (await handle(post({ country: "GB", games: [200, 100] }), t.env, t.fetcher)).json()) as any;
    expect(t.calls.length).toBe(n);
    expect(again.games[1].shop).toBe("GOG");

    // Another country reuses the mapping but asks for its own prices.
    await handle(post({ country: "DE", games: [100] }), t.env, t.fetcher);
    expect(t.calls.slice(n).map((c) => new URL(c.url).pathname)).toEqual(["/games/prices/v3"]);
  });

  it("asks for a price again after an hour", async () => {
    const t = setup();
    await handle(post({ country: "GB", games: [100] }), t.env, t.fetcher);
    t.r2.objects.get(`sale/v1/price/GB/${A}`)!.uploaded = new Date(Date.now() - 61 * 60 * 1000);
    const n = t.calls.length;
    await handle(post({ country: "GB", games: [100] }), t.env, t.fetcher);
    expect(t.calls.length).toBe(n + 1);
  });

  it("answers 404 without the keys, and refuses bad requests before any upstream call", async () => {
    const t = setup(false);
    expect((await handle(post({ country: "GB", games: [1] }), t.env, t.fetcher)).status).toBe(404);
    const u = setup();
    for (const bad of [
      { country: "gb", games: [1] },
      { country: "GBR", games: [1] },
      { country: "GB", games: [] },
      { country: "GB", games: ["1"] },
      { country: "GB", games: [1, 1] },
      { country: "GB", games: [0] },
      { country: "GB", games: Array.from({ length: 31 }, (_, i) => i + 1) },
      "not json",
    ]) {
      expect((await handle(post(bad), u.env, u.fetcher)).status).toBe(400);
    }

    expect((await handle(new Request("https://proxy.test/v1/sale"), u.env, u.fetcher)).status).toBe(405);
    expect(u.calls).toHaveLength(0);
  });

  it("fails closed without the ITAD limit on a deployed Worker", async () => {
    const t = setup();
    t.env.REQUIRE_LIMITS = "true";
    t.env.ALL_LIMIT = limiter(100);
    t.env.UPSTREAM_LIMIT = limiter(100);
    t.env.IGDB_LIMIT = limiter(100);
    expect((await handle(post({ country: "GB", games: [100] }), t.env, t.fetcher)).status).toBe(503);
    expect(t.calls).toHaveLength(0);
  });

  it("says wait when the limits refuse everything, and remembers nothing", async () => {
    const t = setup();
    t.env.UPSTREAM_LIMIT = limiter(0);
    const res = await handle(post({ country: "GB", games: [100, 200] }), t.env, t.fetcher);
    expect(res.status).toBe(429);
    expect([...t.r2.objects.keys()].filter((k) => k.startsWith("sale/"))).toEqual([]);
  });

  it("leaves Steam games 'later' when the ITAD lookup is refused, rather than marking them unknown", async () => {
    const t = setup();
    t.env.ITAD_LIMIT = limiter(0);
    const res = await handle(post({ country: "GB", games: [100, 200] }), t.env, t.fetcher);
    expect(res.status).toBe(503);
    expect(t.r2.objects.has("sale/v1/itad/100")).toBe(false);
    expect(t.r2.objects.has("sale/v1/itad/200")).toBe(false);
  });

  it("remembers nothing about a game when ITAD refuses the lookup, and finds it once ITAD answers", async () => {
    for (const status of [400, 404, 422]) {
      const t = setup();
      const inner = t.fetcher;
      const refused: Fetch = async (url, init) => (url.includes("/lookup/id/") ? new Response("", { status }) : inner(url, init));
      expect((await handle(post({ country: "GB", games: [100, 200] }), t.env, refused)).status).toBe(503);
      expect([...t.r2.objects.keys()].filter((k) => k.startsWith("sale/"))).toEqual([]);

      const after = (await (await handle(post({ country: "GB", games: [100, 200] }), t.env, t.fetcher)).json()) as any;
      expect(after.games[0].shop).toBe("GOG");
      expect(after.games[1]).toEqual({ none: true });
    }
  });

  it("says nothing is on sale, for an hour, in a country ITAD doesn't price in", async () => {
    const t = setup();
    const inner = t.fetcher;
    const refused: Fetch = async (url, init) => (url.includes("/games/prices/") ? new Response("", { status: 400 }) : inner(url, init));
    const res = await handle(post({ country: "ZZ", games: [100] }), t.env, refused);
    expect(((await res.json()) as any).games).toEqual([{ none: true }]);
    expect(t.r2.objects.get(`sale/v1/price/ZZ/${A}`)!.data).toBe(JSON.stringify({ none: true }));
  });

  it("treats an ITAD outage as 'later' and keeps nothing", async () => {
    const t = setup();
    const inner = t.fetcher;
    const down: Fetch = async (url, init) => (url.includes("isthereanydeal") ? new Response("", { status: 502 }) : inner(url, init));
    const res = await handle(post({ country: "GB", games: [100] }), t.env, down);
    expect(res.status).toBe(503);
    expect([...t.r2.objects.keys()].filter((k) => k.startsWith("sale/"))).toEqual([]);
  });
});

describe("deal checks", () => {
  const good = { shop: "GOG", price: 4.99, regular: 19.99, currency: "GBP", cut: 75, expiry: null, url: "https://itad.link/x/", low: false };

  it("keeps a good deal and rounds money to cents", () => {
    expect(checkDeal({ ...good, price: 4.994 })).toEqual({ ...good, price: 4.99 });
  });

  it("refuses links off ITAD, odd shops, currencies, cuts and prices", () => {
    for (const bad of [
      { url: "http://itad.link/x/" },
      { url: "https://evil.example/x/" },
      { url: "https://itad.link.evil.example/x/" },
      { url: "https://user@itad.link/x/" },
      { url: "javascript:alert(1)" },
      { shop: "<b>Shop</b>" },
      { shop: "" },
      { currency: "gbp" },
      { cut: 0 },
      { cut: 101 },
      { cut: 12.5 },
      { price: -1 },
      { price: 30 },
      { price: Number.NaN },
      { expiry: "soon" },
    ]) {
      expect(checkDeal({ ...good, ...bad })).toBeNull();
    }
  });

  it("parses requests strictly", () => {
    expect(parseSaleRequest(JSON.stringify({ country: "US", games: [1, 2] }))).toEqual({ country: "US", games: [1, 2] });
    expect(parseSaleRequest(JSON.stringify({ country: "US", games: [1.5] }))).toBeNull();
  });
});

describe("sale lookups that redirect", () => {
  it("treats a 3xx from ITAD as an outage, not 'not on ITAD'", async () => {
    const t = setup();
    const inner = t.fetcher;
    const moved: Fetch = async (url, init) => (url.includes("/lookup/id/title/v1")
      ? new Response("", { status: 302, headers: { Location: "https://elsewhere.example/" } })
      : inner(url, init));
    await handle(post({ country: "GB", games: [200] }), t.env, moved);
    expect(t.r2.objects.has("sale/v1/itad/200")).toBe(false);
  });
});
