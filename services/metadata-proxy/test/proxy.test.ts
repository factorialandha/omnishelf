import { describe, expect, it } from "vitest";
import { handle, sniff, type EdgeCache } from "../src/index";
import { igdbSearches, searchNames, searchSlugs } from "../src/upstream";
import type { Env, Fetch, RateLimiter } from "../src/upstream";
import { fixedBudget } from "./budget-fake";

const JPEG = new Uint8Array([0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4]);

/** Just enough of R2 for the proxy: get, head, put. */
class FakeR2 {
  readonly objects = new Map<string, { data: ArrayBuffer | string; type?: string; uploaded: Date }>();

  async get(key: string) {
    const o = this.objects.get(key);
    if (!o) return null;
    const body = typeof o.data === "string" ? new TextEncoder().encode(o.data).buffer : o.data;
    return { body, uploaded: o.uploaded, httpMetadata: { contentType: o.type }, json: async () => JSON.parse(o.data as string) };
  }

  async head(key: string) {
    const o = this.objects.get(key);
    return o ? { uploaded: o.uploaded } : null;
  }

  async put(key: string, data: ArrayBuffer | string, opts?: { httpMetadata?: { contentType?: string } }) {
    this.objects.set(key, { data, type: opts?.httpMetadata?.contentType, uploaded: new Date() });
  }
}

function setup(withKeys = true) {
  const r2 = new FakeR2();
  const env = { ART: r2 as unknown as R2Bucket, ...(withKeys ? { IGDB_CLIENT_ID: "id", IGDB_CLIENT_SECRET: "secret" } : {}) } as Env;
  const calls: { url: string; body?: string }[] = [];
  const routes = new Map<string, (init?: RequestInit) => Response>();
  const fetcher: Fetch = async (url, init) => {
    calls.push({ url, body: typeof init?.body === "string" ? init.body : undefined });
    for (const [prefix, respond] of routes) {
      if (url.startsWith(prefix)) return respond(init);
    }
    return new Response("nope", { status: 404 });
  };
  return { r2, env, calls, routes, fetcher };
}

const get = (path: string, ip = "203.0.113.1") => new Request(`https://proxy.test${path}`, { headers: { "CF-Connecting-IP": ip } });

/** A limiter that allows `limit` calls per key. */
function limiter(limit: number): RateLimiter & { keys: string[] } {
  const counts = new Map<string, number>();
  const keys: string[] = [];
  return {
    keys,
    async limit({ key }) {
      keys.push(key);
      const n = (counts.get(key) ?? 0) + 1;
      counts.set(key, n);
      return { success: n <= limit };
    },
  };
}

const igdbRoutes = (t: ReturnType<typeof setup>) => {
  t.routes.set("https://id.twitch.tv/", () => Response.json({ access_token: "tok", expires_in: 3600 }));
};
const jpeg = () => new Response(JPEG, { headers: { "Content-Type": "image/jpeg" } });

describe("cover route", () => {
  it("serves Steam art from the Steam CDN and caches it in R2", async () => {
    const t = setup(false);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/steam/apps/570/", jpeg);

    const first = await handle(get("/v1/cover/steam/570"), t.env, t.fetcher);
    expect(first.status).toBe(200);
    expect(first.headers.get("content-type")).toBe("image/jpeg");
    expect(t.r2.objects.has("cover/steam/570")).toBe(true);

    const second = await handle(get("/v1/cover/steam/570"), t.env, t.fetcher);
    expect(second.status).toBe(200);
    expect(t.calls).toHaveLength(1);
  });

  it("refuses unknown sources and malformed IDs without calling upstream", async () => {
    const t = setup();
    for (const path of ["/v1/cover/origin/1", "/v1/cover/steam/57a", "/v1/cover/steam/..%2F..%2Fx", "/v1/cover/xbox/Game_UPPERCASE1234", "/v1/cover/steam/" + "9".repeat(11)]) {
      expect((await handle(get(path), t.env, t.fetcher)).status, path).toBe(400);
    }
    expect((await handle(new Request("https://proxy.test/v1/cover/steam/570", { method: "POST" }), t.env, t.fetcher)).status).toBe(405);
    expect((await handle(get("/admin"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls).toHaveLength(0);
  });

  it("does not store an upstream response that isn't really an image", async () => {
    const t = setup(false);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", () => new Response("<html>", { headers: { "Content-Type": "image/jpeg" } }));
    const res = await handle(get("/v1/cover/steam/10"), t.env, t.fetcher);
    expect(res.status).toBe(404);
    expect(t.r2.objects.has("cover/steam/10")).toBe(false);
    expect(t.r2.objects.has("none/v4/cover/steam/10")).toBe(true);
  });

  it("remembers a miss so the next request doesn't go upstream", async () => {
    const t = setup(false);
    await handle(get("/v1/cover/steam/20"), t.env, t.fetcher);
    const before = t.calls.length;
    expect((await handle(get("/v1/cover/steam/20"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls.length).toBe(before);
  });

  it("finds a GOG cover through IGDB's external games, reusing the token", async () => {
    const t = setup();
    t.routes.set("https://id.twitch.tv/", () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([{ game: { cover: { image_id: "co1abc" } } }]));
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_cover_big_2x/co1abc.jpg", jpeg);

    expect((await handle(get("/v1/cover/gog/1207658924"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.find((c) => c.url.includes("external_games"))?.body).toContain('uid = "1207658924"');

    await handle(get("/v1/cover/gog/1"), t.env, t.fetcher);
    expect(t.calls.filter((c) => c.url.startsWith("https://id.twitch.tv/"))).toHaveLength(1);
  });

  it("falls back to a title search and refuses titles that could break the query", async () => {
    const t = setup();
    t.routes.set("https://id.twitch.tv/", () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ cover: { image_id: "co2xyz" } }]));
    t.routes.set("https://images.igdb.com/", jpeg);

    expect((await handle(get("/v1/cover/ubisoft/635?title=Far%20Cry%205"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.find((c) => c.url.endsWith("/games"))?.body).toContain('name ~ "Far Cry 5"');

    const evil = await handle(get('/v1/cover/ubisoft/636?title=x%22%3B%20fields%20*%3B'), t.env, t.fetcher);
    expect(evil.status).toBe(404);
    expect(t.calls.filter((c) => c.url.endsWith("/games"))).toHaveLength(1);
  });

  it("without IGDB keys, non-Steam games simply have no cover", async () => {
    const t = setup(false);
    expect((await handle(get("/v1/cover/epic/Fortnite?title=Fortnite"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls).toHaveLength(0);
    expect(t.r2.objects.size).toBe(0);
  });
});

describe("cache keys (T7)", () => {
  it("keys title-found covers by ID and title, so another caller's title can't pin a cover", async () => {
    const t = setup();
    t.routes.set("https://id.twitch.tv/", () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ cover: { image_id: "co2xyz" } }]));
    t.routes.set("https://images.igdb.com/", jpeg);

    await handle(get("/v1/cover/ubisoft/635?title=Wrong%20Game"), t.env, t.fetcher);
    expect(t.r2.objects.has("cover/ubisoft/635")).toBe(false);
    const searches = () => t.calls.filter((c) => c.url.endsWith("/games")).length;

    // The honest client's title is looked up on its own, not served the first caller's pick.
    await handle(get("/v1/cover/ubisoft/635?title=Far%20Cry%205"), t.env, t.fetcher);
    expect(searches()).toBe(2);

    // Same title in another case reuses that entry.
    await handle(get("/v1/cover/ubisoft/635?title=far%20cry%205"), t.env, t.fetcher);
    expect(searches()).toBe(2);
  });

  it("a request without a title neither looks up nor remembers a miss for title-only stores", async () => {
    const t = setup();
    expect((await handle(get("/v1/cover/epic/Fortnite"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls).toHaveLength(0);
    expect(t.r2.objects.size).toBe(0);
  });

  it("does not follow redirects away from the fixed hosts", async () => {
    const t = setup(false);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", () => new Response(null, { status: 302, headers: { Location: "https://evil.test/x.jpg" } }));
    t.routes.set("https://evil.test/", jpeg);
    expect((await handle(get("/v1/cover/steam/30"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls.some((c) => c.url.startsWith("https://evil.test/"))).toBe(false);
  });
});

describe("sniff", () => {
  it("recognises JPEG, PNG and WebP and nothing else", () => {
    expect(sniff(JPEG)).toBe("image/jpeg");
    expect(sniff(new Uint8Array([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]))).toBe("image/png");
    expect(sniff(new TextEncoder().encode("RIFF\0\0\0\0WEBPVP8 "))).toBe("image/webp");
    expect(sniff(new TextEncoder().encode("<svg"))).toBeNull();
  });
});

describe("misses are remembered only when the upstream really has no cover", () => {
  it("IGDB answering with no result writes a miss under none/", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([]));
    expect((await handle(get("/v1/cover/epic/abc?title=Unknown%20Game"), t.env, t.fetcher)).status).toBe(404);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/v4/cover/epic/abc/t-"))).toBe(true);
  });

  it("an IGDB 5xx returns 503 and writes nothing", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => new Response("down", { status: 502 }));
    const res = await handle(get("/v1/cover/epic/abc?title=Some%20Game"), t.env, t.fetcher);
    expect(res.status).toBe(503);
    expect(res.headers.get("retry-after")).toBe("300");
    expect([...t.r2.objects.keys()].filter((k) => k.startsWith("none/") || k.startsWith("cover/"))).toEqual([]);
  });

  it("a timeout or network error returns 503 and writes nothing", async () => {
    const t = setup(false);
    const failing: Fetch = async () => {
      throw new DOMException("The operation timed out.", "TimeoutError");
    };
    const res = await handle(get("/v1/cover/steam/40"), t.env, failing);
    expect(res.status).toBe(503);
    expect(t.r2.objects.size).toBe(0);
  });

  it("a failed Twitch token returns 503 and writes nothing", async () => {
    const t = setup();
    t.routes.set("https://id.twitch.tv/", () => new Response("no", { status: 500 }));
    expect((await handle(get("/v1/cover/gog/1"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.size).toBe(0);
  });

  it("a Steam 404 is a real miss, a Steam 5xx is not", async () => {
    const t = setup(false);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/steam/apps/50/", () => new Response("", { status: 404 }));
    t.routes.set("https://cdn.cloudflare.steamstatic.com/steam/apps/60/", () => new Response("", { status: 503 }));
    expect((await handle(get("/v1/cover/steam/50"), t.env, t.fetcher)).status).toBe(404);
    expect(t.r2.objects.has("none/v4/cover/steam/50")).toBe(true);
    expect((await handle(get("/v1/cover/steam/60"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("none/v4/cover/steam/60")).toBe(false);
  });
});

describe("rate limits", () => {
  it("fails closed when a deployed Worker is missing a limit binding", async () => {
    const t = setup(false);
    t.env.REQUIRE_LIMITS = "true";
    t.env.ALL_LIMIT = limiter(100);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", jpeg);
    const refused = await handle(get("/v1/cover/steam/570"), t.env, t.fetcher);
    expect(refused.status).toBe(503);
    expect(refused.headers.get("retry-after")).toBe("300");
    t.env.UPSTREAM_LIMIT = limiter(100);
    expect((await handle(get("/v1/cover/steam/570"), t.env, t.fetcher)).status).toBe(200);
  });

  it("limits every request per client IP and answers 429 with Retry-After", async () => {
    const t = setup(false);
    const all = limiter(2);
    t.env.ALL_LIMIT = all;
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", jpeg);
    expect((await handle(get("/v1/cover/steam/570"), t.env, t.fetcher)).status).toBe(200);
    expect((await handle(get("/v1/cover/steam/570"), t.env, t.fetcher)).status).toBe(200);
    const third = await handle(get("/v1/cover/steam/570"), t.env, t.fetcher);
    expect(third.status).toBe(429);
    expect(third.headers.get("retry-after")).toBe("60");
    // Another client is unaffected.
    expect((await handle(get("/v1/cover/steam/570", "198.51.100.7"), t.env, t.fetcher)).status).toBe(200);
    expect(all.keys).toContain("203.0.113.1");
  });

  it("the upstream limit counts only requests that miss R2", async () => {
    const t = setup(false);
    const up = limiter(1);
    t.env.UPSTREAM_LIMIT = up;
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", jpeg);
    expect((await handle(get("/v1/cover/steam/1"), t.env, t.fetcher)).status).toBe(200);
    // Cached in R2 now: served without touching the upstream limit.
    expect((await handle(get("/v1/cover/steam/1"), t.env, t.fetcher)).status).toBe(200);
    expect(up.keys).toHaveLength(1);
    // A new game needs upstream, and this client is over its limit.
    expect((await handle(get("/v1/cover/steam/2"), t.env, t.fetcher)).status).toBe(429);
    expect(t.r2.objects.has("none/v4/cover/steam/2")).toBe(false);
  });
});

describe("edge cache", () => {
  it("serves from the edge cache when one is present, and fills it on a miss", async () => {
    const t = setup(false);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", jpeg);
    const stored = new Map<string, Response>();
    const cache: EdgeCache = {
      match: async (r) => stored.get(r.url)?.clone(),
      put: (r, response) => void stored.set(r.url, response),
    };
    expect((await handle(get("/v1/cover/steam/570"), t.env, t.fetcher, cache)).status).toBe(200);
    expect(stored.has("https://proxy.test/v1/cover/steam/570")).toBe(true);

    t.r2.objects.clear();
    const again = await handle(get("/v1/cover/steam/570"), t.env, t.fetcher, cache);
    expect(again.status).toBe(200);
    expect(t.calls).toHaveLength(1);
  });
});

describe("opt-in stats", () => {
  const good = {
    v: 1, app: "0.1.1700", os: "10.0.22631", arch: "x64", launchers: { steam: "10-49", gog: "1-9" }, on: ["owned", "merge"],
    failures: { "scan:ea:timeout": 2, "launch:manual:error": 1 },
    crashes: [{ type: "System.NullReferenceException", at: "Omnishelf.App.ViewModels.LibraryViewModel.ScanOnceAsync", n: 1 }],
  };
  const post = (body: unknown, type = "application/json") =>
    new Request("https://proxy.test/v1/stats", {
      method: "POST",
      headers: { "CF-Connecting-IP": "203.0.113.1", "Content-Type": type },
      body: typeof body === "string" ? body : JSON.stringify(body),
    });

  function sink() {
    const points: { indexes?: string[]; blobs?: string[]; doubles?: number[] }[] = [];
    return { points, writeDataPoint: (p: (typeof points)[number]) => points.push(p) };
  }

  it("stores one fixed-shape point with no IP", async () => {
    const t = setup(false);
    const s = sink();
    t.env.STATS = s;
    const res = await handle(post(good), t.env, t.fetcher);
    expect(res.status).toBe(204);
    expect(s.points).toEqual([
      { indexes: ["v1"], blobs: ["0.1.1700", "10.0.22631", "x64", "gog:1-9,steam:10-49", "merge,owned", "launch:manual:error=1,scan:ea:timeout=2"], doubles: [1] },
      { indexes: ["crash"], blobs: ["0.1.1700", "10.0.22631", "x64", "System.NullReferenceException", "Omnishelf.App.ViewModels.LibraryViewModel.ScanOnceAsync"], doubles: [1] },
    ]);
    expect(JSON.stringify(s.points)).not.toContain("203.0.113.1");
    expect(t.calls).toEqual([]);
  });

  it("takes a launcher's lost list of games that aren't installed", async () => {
    const t = setup(false);
    const s = sink();
    t.env.STATS = s;
    const res = await handle(post({ ...good, failures: { "owned:steam:failed": 1, "owned:gog:empty": 1 } }), t.env, t.fetcher);
    expect(res.status).toBe(204);
    expect(s.points[0].blobs?.[5]).toBe("owned:gog:empty=1,owned:steam:failed=1");
  });

  it.each([
    ["an extra key", { ...good, id: "abc" }],
    ["a title in a launcher name", { ...good, launchers: { "Half-Life": "1-9" } }],
    ["an exact count", { ...good, launchers: { steam: "27" } }],
    ["an unknown feature", { ...good, on: ["owned", "C:\\Users"] }],
    ["a repeated feature", { ...good, on: ["owned", "owned"] }],
    ["a free-form version", { ...good, app: "0.1.1700 my PC" }],
    ["a non-Windows OS", { ...good, os: "Linux 6.1" }],
    ["another format version", { ...good, v: 2 }],
    ["a crash message", { ...good, crashes: [{ type: "System.IO.IOException", at: "C:\\Users\\Robin\\x", n: 1 }] }],
    ["a crash with extra detail", { ...good, crashes: [{ type: "System.Exception", at: "", n: 1, message: "hi" }] }],
    ["six crashes", { ...good, crashes: Array(6).fill({ type: "System.Exception", at: "", n: 1 }) }],
    ["an unknown failure kind", { ...good, failures: { "scan:steam:exploded": 1 } }],
    ["a title in a failure key", { ...good, failures: { "launch:Half-Life:error": 1 } }],
    ["a huge count", { ...good, failures: { "scan:ea:timeout": 100000 } }],
    ["a missing failures object", (({ failures, ...rest }) => rest)(good)],
    ["not JSON", "{oops"],
    ["an array", [good]],
  ])("refuses %s", async (_, body) => {
    const t = setup(false);
    const s = sink();
    t.env.STATS = s;
    expect((await handle(post(body), t.env, t.fetcher)).status).toBe(400);
    expect(s.points).toEqual([]);
  });

  it("answers 503 without the dataset, so the app tries again next week", async () => {
    const t = setup(false);
    expect((await handle(post(good), t.env, t.fetcher)).status).toBe(503);
  });

  it("stops reading a chunked body past 8 KB", async () => {
    const t = setup(false);
    const s = sink();
    t.env.STATS = s;
    let pulled = 0;
    const stream = new ReadableStream<Uint8Array>({
      pull(controller) {
        pulled++;
        if (pulled > 100) {
          controller.close();
          return;
        }
        controller.enqueue(new Uint8Array(4096).fill(0x20));
      },
    });
    const chunked = new Request("https://proxy.test/v1/stats", {
      method: "POST",
      headers: { "CF-Connecting-IP": "203.0.113.1", "Content-Type": "application/json" },
      body: stream,
      duplex: "half",
    } as RequestInit);
    expect(chunked.headers.get("content-length")).toBeNull();
    expect((await handle(chunked, t.env, t.fetcher)).status).toBe(413);
    expect(pulled).toBeLessThan(10);
    expect(s.points).toEqual([]);
  });

  it("has its own tight limit, and fails closed without it on a deployed Worker", async () => {
    const t = setup(false);
    t.env.STATS = sink();
    t.env.STATS_LIMIT = limiter(2);
    expect((await handle(post(good), t.env, t.fetcher)).status).toBe(204);
    expect((await handle(post(good), t.env, t.fetcher)).status).toBe(204);
    expect((await handle(post(good), t.env, t.fetcher)).status).toBe(429);

    const d = setup(false);
    d.env.REQUIRE_LIMITS = "true";
    d.env.ALL_LIMIT = limiter(100);
    d.env.UPSTREAM_LIMIT = limiter(100);
    d.env.STATS = sink();
    expect((await handle(post(good), d.env, d.fetcher)).status).toBe(503);
  });

  it("refuses big bodies, other content types and GET", async () => {
    const t = setup(false);
    const s = sink();
    t.env.STATS = s;
    expect((await handle(post({ ...good, pad: "x".repeat(9000) }), t.env, t.fetcher)).status).toBe(413);
    expect((await handle(post(good, "text/plain"), t.env, t.fetcher)).status).toBe(415);
    expect((await handle(get("/v1/stats"), t.env, t.fetcher)).status).toBe(405);
    expect((await handle(new Request("https://proxy.test/v1/cover/steam/570", { method: "POST" }), t.env, t.fetcher)).status).toBe(405);
    expect(s.points).toEqual([]);
  });
});

describe("missing art fallbacks", () => {
  /** IGDB's games endpoint answering only for these exact names. */
  const gamesByName = (t: ReturnType<typeof setup>, names: Record<string, string>) => {
    t.routes.set("https://api.igdb.com/v4/games", (init) => {
      const name = /name ~ "([^"]*)"/.exec(String(init?.body))?.[1] ?? "";
      return Response.json(names[name] ? [{ cover: { image_id: names[name] } }] : []);
    });
  };

  it("drops trademark signs, curly apostrophes and then edition words from search names", () => {
    expect(searchNames("EA SPORTS FC\u2122 26")).toEqual(["EA SPORTS FC\u2122 26", "EA SPORTS FC 26"]);
    expect(searchNames("Call of Duty\u00ae")).toEqual(["Call of Duty\u00ae", "Call of Duty"]);
    expect(searchNames("Tom Clancy\u2019s The Division\u00ae 2")).toEqual(["Tom Clancy\u2019s The Division\u00ae 2", "Tom Clancy's The Division 2"]);
    expect(searchNames("Far Cry 5 - Gold Edition")).toEqual(["Far Cry 5 - Gold Edition", "Far Cry 5"]);
    expect(searchNames("Hogwarts Legacy Deluxe Edition")).toEqual(["Hogwarts Legacy Deluxe Edition", "Hogwarts Legacy"]);
    expect(searchNames("Mass Effect Legendary Edition")).toEqual(["Mass Effect Legendary Edition"]);
    expect(searchNames("Forza Horizon 5")).toEqual(["Forza Horizon 5"]);
  });

  it("finds a cover for a title with a trademark sign", async () => {
    const t = setup();
    igdbRoutes(t);
    gamesByName(t, { "EA SPORTS FC 26": "co9fc" });
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_cover_big_2x/co9fc.jpg", jpeg);
    const res = await handle(get("/v1/cover/ea/Origin.OFR.50.0001234?title=EA%20SPORTS%20FC%E2%84%A2%2026"), t.env, t.fetcher);
    expect(res.status).toBe(200);
  });

  it("tries the exact name before dropping an edition word", async () => {
    const t = setup();
    igdbRoutes(t);
    gamesByName(t, { "Age of Empires II: Definitive Edition": "coexact", "Age of Empires II": "cowrong" });
    t.routes.set("https://images.igdb.com/", jpeg);
    await handle(get("/v1/cover/xbox/Microsoft.MSPhoenix_8wekyb3d8bbwe?title=Age%20of%20Empires%20II%3A%20Definitive%20Edition"), t.env, t.fetcher);
    expect(t.calls.some((c) => c.url.includes("coexact"))).toBe(true);
    expect(t.calls.some((c) => c.url.includes("cowrong"))).toBe(false);
  });

  it("falls back to IGDB by Steam ID when the Steam CDN has no art at the usual path", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", () => new Response("", { status: 404 }));
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([{ game: { cover: { image_id: "copeak" } } }]));
    t.routes.set("https://images.igdb.com/", jpeg);
    const res = await handle(get("/v1/cover/steam/3527290?title=PEAK"), t.env, t.fetcher);
    expect(res.status).toBe(200);
    expect(t.calls.find((c) => c.url.includes("external_games"))?.body).toContain('uid = "3527290" & external_game_source = 1');
    expect(t.r2.objects.has("cover/steam/3527290")).toBe(true);
  });

  it("falls back to the Steam title when IGDB has no Steam ID match", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", () => new Response("", { status: 404 }));
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([]));
    gamesByName(t, { PEAK: "copeak" });
    t.routes.set("https://images.igdb.com/", jpeg);
    expect((await handle(get("/v1/cover/steam/3527290?title=PEAK"), t.env, t.fetcher)).status).toBe(200);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("cover/steam/3527290/t-"))).toBe(true);
  });

  it("lists the slugs a title could have, for the punctuation and Tom Clancy's a launcher drops", () => {
    expect(searchSlugs("Ghost Recon Breakpoint")).toEqual(
      ["ghost-recon-breakpoint", "tom-clancys-ghost-recon-breakpoint", "tom-clancy-s-ghost-recon-breakpoint"]);
    expect(searchSlugs("Tom Clancy\u2019s Rainbow Six\u00ae Siege")).toContain("rainbow-six-siege");
    expect(searchSlugs("Splinter Cell Blacklist")).toContain("tom-clancy-s-splinter-cell-blacklist");
    expect(searchSlugs("Assassin's Creed\u00ae: Origins")).toEqual(["assassins-creed-origins", "assassin-s-creed-origins"]);
    expect(searchSlugs("Pok\u00e9mon")).toEqual(["pokemon"]);
  });

  it("never offers a sequel's or another entry's slug", () => {
    const forms = (rest: string) => [rest, `tom-clancys-${rest}`, `tom-clancy-s-${rest}`];
    expect(searchSlugs("The Division")).toEqual(forms("the-division"));
    expect(searchSlugs("The Division 2")).toEqual(forms("the-division-2"));
    expect(searchSlugs("Splinter Cell")).toEqual(forms("splinter-cell"));
    expect(searchSlugs("Splinter Cell: Blacklist")).toEqual(forms("splinter-cell-blacklist"));
    expect(searchSlugs("Rainbow Six Siege")).toEqual(forms("rainbow-six-siege"));
    expect(searchSlugs("Rainbow Six Extraction")).toEqual(forms("rainbow-six-extraction"));
  });

  it("gives no slug for a title it can't spell as one", () => {
    expect(searchSlugs("\u30c9\u30e9\u30af\u30a8 2")).toEqual([]);
    expect(searchSlugs("Ratchet & Clank")).toEqual([]);
    expect(searchSlugs("!?")).toEqual([]);
  });

  it("finds Ghost Recon Breakpoint's cover, which IGDB lists under a longer name", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", (init) =>
      Response.json(String(init?.body).includes('"tom-clancys-ghost-recon-breakpoint"') ? [{ cover: { image_id: "cobreak" } }] : []));
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_cover_big_2x/cobreak.jpg", jpeg);
    expect((await handle(get("/v1/cover/ubisoft/11903?title=Ghost%20Recon%20Breakpoint"), t.env, t.fetcher)).status).toBe(200);
  });

  it("ignores misses remembered before these fallbacks existed", async () => {
    const t = setup();
    igdbRoutes(t);
    t.r2.objects.set("none/cover/steam/3527290", { data: "", uploaded: new Date() });
    t.routes.set("https://cdn.cloudflare.steamstatic.com/", jpeg);
    expect((await handle(get("/v1/cover/steam/3527290"), t.env, t.fetcher)).status).toBe(200);
  });
});

describe("Battle.net names IGDB knows", () => {
  it("tries the IGDB name for a Battle.net code before the launcher's title", () => {
    expect(igdbSearches("battlenet", "WoWF", "World of Warcraft (forever)"))
      .toEqual(['name ~ "World of Warcraft"', 'name ~ "World of Warcraft (forever)"', 'slug = ("world-of-warcraft-forever")']);
    expect(igdbSearches("battlenet", "S2", "StarCraft II")).toEqual(['name ~ "StarCraft II: Wings of Liberty"', 'name ~ "StarCraft II"', 'slug = ("starcraft-ii")']);
    expect(igdbSearches("battlenet", "Pro", "Overwatch 2")).toEqual(['name ~ "Overwatch 2"', 'slug = ("overwatch-2")']);
  });

  it("leaves other games and other stores to their title", () => {
    expect(igdbSearches("battlenet", "Fen", "Diablo IV")).toEqual(['name ~ "Diablo IV"', 'slug = ("diablo-iv")']);
    expect(igdbSearches("epic", "S2", "StarCraft II")).toEqual(['name ~ "StarCraft II"', 'slug = ("starcraft-ii")']);
    expect(igdbSearches("battlenet", "toString", "X")).toEqual(['name ~ "X"', 'slug = ("x")']);
    expect(igdbSearches("battlenet", "S1", null)).toEqual(['name ~ "StarCraft: Remastered"']);
  });

  it("finds World of Warcraft (forever)'s cover, keyed by its title", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", (init) =>
      Response.json(String(init?.body).includes('name ~ "World of Warcraft" &') ? [{ cover: { image_id: "cowow" } }] : []));
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_cover_big_2x/cowow.jpg", jpeg);
    const res = await handle(get("/v1/cover/battlenet/WoWF?title=World%20of%20Warcraft%20(forever)"), t.env, t.fetcher);
    expect(res.status).toBe(200);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("cover/battlenet/WoWF/t-"))).toBe(true);
  });

  it("finds Overwatch 2 by its Steam ID, not the 2016 game now of the same name", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/external_games", (init) =>
      Response.json(String(init?.body).includes('uid = "2357570" & external_game_source = 1') ? [{ game: { cover: { image_id: "coow2" } } }] : []));
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ cover: { image_id: "coow1" } }]));
    t.routes.set("https://images.igdb.com/", jpeg);
    expect((await handle(get("/v1/cover/battlenet/Pro?title=Overwatch%202"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.some((c) => c.url.includes("coow2"))).toBe(true);
    expect(t.calls.some((c) => c.url.includes("/v4/games"))).toBe(false);
    expect(t.r2.objects.has("cover/battlenet/Pro")).toBe(true);
  });

  it("shows no cover rather than another game's when Overwatch 2's Steam ID finds nothing", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([]));
    t.routes.set("https://api.igdb.com/v4/games", (init) =>
      Response.json(String(init?.body).includes('name ~ "Overwatch" &') ? [{ cover: { image_id: "coow1" } }] : []));
    t.routes.set("https://images.igdb.com/", jpeg);
    expect((await handle(get("/v1/cover/battlenet/Pro?title=Overwatch%202"), t.env, t.fetcher)).status).toBe(404);
  });

  it("asks IGDB again for a title whose miss was remembered before these names", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ cover: { image_id: "cosc2" } }]));
    t.routes.set("https://images.igdb.com/", jpeg);
    const first = await handle(get("/v1/cover/battlenet/S2?title=StarCraft%20II"), t.env, t.fetcher);
    expect(first.status).toBe(200);
    const key = [...t.r2.objects.keys()].find((k) => k.startsWith("cover/battlenet/S2/t-"))!;
    t.r2.objects.clear();
    t.r2.objects.set(`none/v2/${key}`, { data: "", uploaded: new Date() });
    expect((await handle(get("/v1/cover/battlenet/S2?title=StarCraft%20II"), t.env, t.fetcher)).status).toBe(200);
  });
});

describe("game details", () => {
  const hades = {
    summary: "Defy the god of the dead.\u0007\n\nHack and slash out of the Underworld.",
    genres: [{ name: "Role-playing (RPG)" }, { name: "Indie" }, { name: "Indie" }],
    first_release_date: 1600300800,
    involved_companies: [
      { developer: true, publisher: true, company: { name: "Supergiant Games" } },
      { developer: false, publisher: true, company: { name: "Private Division" } },
      { developer: true, publisher: false, company: { name: 42 } },
    ],
    artworks: [{ image_id: "ar1" }, { image_id: "../bad" }],
    screenshots: [{ image_id: "sc1" }, { image_id: "sc2" }],
  };

  it("finds a Steam game by ID and returns only checked, capped fields", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([{ game: { ...hades, extra: "x" } }]));

    const res = await handle(get("/v1/details/steam/1145360"), t.env, t.fetcher);
    expect(res.status).toBe(200);
    expect(res.headers.get("content-type")).toContain("application/json");
    expect(await res.json()).toEqual({
      v: 1,
      summary: "Defy the god of the dead.\n\nHack and slash out of the Underworld.",
      genres: ["Role-playing (RPG)", "Indie"],
      developers: ["Supergiant Games"],
      publishers: ["Supergiant Games", "Private Division"],
      released: "2020-09-17",
      artworks: ["ar1"],
      screenshots: ["sc1", "sc2"],
    });
    expect(t.calls.find((c) => c.url.includes("external_games"))?.body).toContain('uid = "1145360" & external_game_source = 1');
    expect(t.r2.objects.has("details/v1/steam/1145360")).toBe(true);

    const before = t.calls.length;
    expect((await handle(get("/v1/details/steam/1145360"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.length).toBe(before);
  });

  it("searches by title for other stores, keyed by ID and title, and refuses unsafe titles", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([hades]));
    expect((await handle(get("/v1/details/epic/Min?title=Hades"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.find((c) => c.url.endsWith("/games"))?.body).toContain('where name ~ "Hades"');
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("details/v1/epic/Min/t-"))).toBe(true);

    expect((await handle(get("/v1/details/epic/Min"), t.env, t.fetcher)).status).toBe(404);
    expect((await handle(get('/v1/details/epic/Min?title=x%22%3B%20fields%20*%3B'), t.env, t.fetcher)).status).toBe(404);
    expect((await handle(get("/v1/details/origin/1?title=Hades"), t.env, t.fetcher)).status).toBe(400);
    expect(t.calls.filter((c) => c.url.endsWith("/games"))).toHaveLength(1);
  });

  it("remembers a game IGDB doesn't know, or knows nothing about, but not an outage", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ summary: "  ", genres: [] }]));
    expect((await handle(get("/v1/details/ubisoft/1?title=Nothing"), t.env, t.fetcher)).status).toBe(404);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/v4/details/v1/ubisoft/1/t-"))).toBe(true);

    const u = setup();
    igdbRoutes(u);
    u.routes.set("https://api.igdb.com/v4/games", () => new Response("", { status: 502 }));
    expect((await handle(get("/v1/details/ubisoft/1?title=Busy"), u.env, u.fetcher)).status).toBe(503);
    expect([...u.r2.objects.keys()].filter((k) => k.startsWith("none/"))).toHaveLength(0);
  });

  it("without IGDB keys there are no details, and nothing is remembered", async () => {
    const t = setup(false);
    expect((await handle(get("/v1/details/steam/570"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls).toHaveLength(0);
    expect(t.r2.objects.size).toBe(0);
  });

  it("caps a long summary at a word, and drops placeholder dates", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([{ game: { summary: "word ".repeat(1000), first_release_date: 0 - 2e9 } }]));
    const body = (await (await handle(get("/v1/details/gog/1"), t.env, t.fetcher)).json()) as { summary: string; released: unknown };
    expect(body.summary.length).toBeLessThanOrEqual(3000);
    expect(body.summary.endsWith("word…")).toBe(true);
    expect(body.released).toBeNull();
  });
});

describe("IGDB images", () => {
  it("serves artworks at 1080p and screenshots at strip size, cached in R2", async () => {
    const t = setup(false);
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_1080p/ar1.jpg", jpeg);
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_screenshot_big/sc1.jpg", jpeg);
    expect((await handle(get("/v1/image/art/ar1"), t.env, t.fetcher)).status).toBe(200);
    expect((await handle(get("/v1/image/shot/sc1"), t.env, t.fetcher)).status).toBe(200);
    expect(t.r2.objects.has("image/art/ar1")).toBe(true);
    expect((await handle(get("/v1/image/art/ar1"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls).toHaveLength(2);
  });

  it("refuses other kinds and malformed IDs without calling upstream, and remembers a missing image", async () => {
    const t = setup(false);
    for (const path of ["/v1/image/poster/ar1", "/v1/image/art/AR1", "/v1/image/art/..%2Fx", "/v1/image/art/" + "a".repeat(41)]) {
      expect((await handle(get(path), t.env, t.fetcher)).status, path).toBe(400);
    }
    expect(t.calls).toHaveLength(0);

    expect((await handle(get("/v1/image/shot/gone"), t.env, t.fetcher)).status).toBe(404);
    expect((await handle(get("/v1/image/shot/gone"), t.env, t.fetcher)).status).toBe(404);
    expect(t.calls).toHaveLength(1);
  });

  it("counts against the upstream limit only on an R2 miss", async () => {
    const t = setup(false);
    t.env.UPSTREAM_LIMIT = limiter(1);
    t.routes.set("https://images.igdb.com/", jpeg);
    expect((await handle(get("/v1/image/art/a1"), t.env, t.fetcher)).status).toBe(200);
    expect((await handle(get("/v1/image/art/a1"), t.env, t.fetcher)).status).toBe(200);
    expect((await handle(get("/v1/image/art/a2"), t.env, t.fetcher)).status).toBe(429);
  });
});

describe("explore info", () => {
  const sim = (id: number, name: string, extra: object = {}) => ({ id, name, slug: name.toLowerCase().replace(/ /g, "-"), cover: { image_id: `co${id}` }, genres: [{ name: "Roguelike" }], ...extra });
  const hades = {
    id: 113112,
    name: "Hades",
    slug: "hades--1",
    cover: { image_id: "co39vc" },
    genres: [{ name: "Role-playing (RPG)" }, { name: "Indie" }],
    themes: [{ name: "Action" }, { name: "Fantasy" }],
    game_modes: [{ name: "Single player" }],
    involved_companies: [{ developer: true, company: { name: "Supergiant Games" } }, { developer: false, company: { name: "Private Division" } }],
    total_rating: 93.456,
    total_rating_count: 812,
    first_release_date: 1600300800,
    similar_games: [
      sim(1, "Dead Cells", { total_rating: 88, total_rating_count: 300 }),
      sim(1, "Dead Cells again"),
      sim(113112, "Hades itself"),
      { id: "2", name: "Bad ID" },
      { id: 3, name: "  " },
      sim(4, "Bad Slug", { slug: "../x", cover: { image_id: "../x" }, total_rating: 900 }),
      ...Array.from({ length: 20 }, (_, i) => sim(100 + i, `Game ${i}`)),
    ],
    extra: "dropped",
  };

  it("finds a Steam game by ID and returns its tags and up to ten checked similar games", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/external_games", () => Response.json([{ game: hades }]));

    const res = await handle(get("/v1/explore/steam/1145360"), t.env, t.fetcher);
    expect(res.status).toBe(200);
    const body = (await res.json()) as any;
    expect(body).toMatchObject({
      v: 1, igdb: 113112, name: "Hades", slug: "hades--1", cover: "co39vc",
      genres: ["Role-playing (RPG)", "Indie"], themes: ["Action", "Fantasy"], modes: ["Single player"],
      developers: ["Supergiant Games"], rating: 93.5, ratings: 812, released: "2020-09-17",
    });
    expect(body.extra).toBeUndefined();
    expect(body.similar).toHaveLength(10);
    expect(body.similar[0]).toMatchObject({ igdb: 1, name: "Dead Cells", rating: 88, ratings: 300 });
    expect(body.similar.map((s: any) => s.igdb)).not.toContain(113112);
    const bad = body.similar.find((s: any) => s.igdb === 4);
    expect(bad).toMatchObject({ slug: null, cover: null, rating: 100 });
    expect(t.calls.find((c) => c.url.includes("external_games"))?.body).toContain("game.similar_games.genres.name");
    expect(t.r2.objects.has("explore/v1/steam/1145360")).toBe(true);

    const before = t.calls.length;
    expect((await handle(get("/v1/explore/steam/1145360"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.length).toBe(before);
  });

  it("searches by title for other stores, keyed by ID and title, and remembers a miss", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json([hades]));
    expect((await handle(get("/v1/explore/epic/Min?title=Hades"), t.env, t.fetcher)).status).toBe(200);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("explore/v1/epic/Min/t-"))).toBe(true);
    expect((await handle(get("/v1/explore/epic/Min"), t.env, t.fetcher)).status).toBe(404);

    const u = setup();
    igdbRoutes(u);
    u.routes.set("https://api.igdb.com/v4/games", () => Response.json([{ name: "No ID" }]));
    expect((await handle(get("/v1/explore/ubisoft/1?title=Nothing"), u.env, u.fetcher)).status).toBe(404);
    expect([...u.r2.objects.keys()].some((k) => k.startsWith("none/v4/explore/v1/ubisoft/1/t-"))).toBe(true);
  });

  it("serves IGDB covers for suggestions through the image route", async () => {
    const t = setup();
    t.routes.set("https://images.igdb.com/igdb/image/upload/t_cover_big/co39vc.jpg", jpeg);
    expect((await handle(get("/v1/image/cover/co39vc"), t.env, t.fetcher)).status).toBe(200);
    expect((await handle(get("/v1/image/poster/co39vc"), t.env, t.fetcher)).status).toBe(400);
  });
});

describe("explore batch", () => {
  const game = (id: number, name: string) => ({ id, name, genres: [{ name: "Shooter" }], similar_games: [{ id: id + 1000, name: `${name} 2` }] });
  const post = (games: unknown, ip = "203.0.113.1") => new Request("https://proxy.test/v1/explore", {
    method: "POST",
    headers: { "CF-Connecting-IP": ip, "Content-Type": "application/json" },
    body: JSON.stringify({ games }),
  });
  /** A fake multiquery: answers each "q<n>" block from its where clause. */
  const multiquery = (t: ReturnType<typeof setup>, titles: Record<string, object>, steam: Record<string, object>) => {
    const answer = (endpoint: string, body: string) => {
      if (endpoint === "external_games") {
        const ids = [...body.matchAll(/"(\d+)"/g)].map((m) => m[1]);
        return ids.filter((id) => steam[id]).map((id) => ({ uid: id, game: steam[id] }));
      }

      const title = /name ~ "([^"]*)"/.exec(body)?.[1];
      return title !== undefined && titles[title] ? [titles[title]] : [];
    };
    t.routes.set("https://api.igdb.com/v4/multiquery", (init) => {
      const blocks = [...String(init?.body).matchAll(/query (\w+) "(q\d+)" \{\n([^\n]*)\n\};/g)];
      return Response.json(blocks.map(([, endpoint, name, body]) => ({ name, result: answer(endpoint, body) })));
    });
    t.routes.set("https://api.igdb.com/v4/external_games", (init) => Response.json(answer("external_games", String(init?.body))));
    t.routes.set("https://api.igdb.com/v4/games", (init) => Response.json(answer("games", String(init?.body))));
  };

  it("answers many games with few IGDB calls, saves each like the one-game route, then costs nothing", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, { Hades: game(3, "Hades") }, { "10": game(1, "Doom"), "20": game(2, "Quake") });
    const games = [
      { source: "steam", id: "10" }, { source: "epic", id: "Min", title: "Hades" }, { source: "steam", id: "20" },
      { source: "ubisoft", id: "5", title: "Nothing At All" }, { source: "epic", id: "x" },
    ];

    const res = await handle(post(games), t.env, t.fetcher);
    expect(res.status).toBe(200);
    const body = (await res.json()) as any;
    expect(body.games.map((g: any) => g.name ?? (g.none ? "none" : "later"))).toEqual(["Doom", "Hades", "Quake", "none", "none"]);
    expect(t.calls.filter((c) => c.url.includes("api.igdb.com"))).toHaveLength(2); // The second is only the slug of the one nothing was found for.
    expect(t.r2.objects.has("explore/v1/steam/10")).toBe(true);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("explore/v1/epic/Min/t-"))).toBe(true);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/v4/explore/v1/ubisoft/5/t-"))).toBe(true);

    const before = t.calls.length;
    const again = (await (await handle(post(games), t.env, t.fetcher)).json()) as any;
    expect(again.games.map((g: any) => g.name ?? (g.none ? "none" : "later"))).toEqual(["Doom", "Hades", "Quake", "none", "none"]);
    expect(t.calls.length).toBe(before);
  });

  it("looks up Overwatch 2 by its Steam ID in the same query as the Steam games", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, { "World of Warcraft": game(7, "World of Warcraft") }, { "10": game(1, "Doom"), "2357570": game(6, "Overwatch") });
    const res = await handle(post([{ source: "steam", id: "10" }, { source: "battlenet", id: "Pro", title: "Overwatch 2" },
      { source: "battlenet", id: "WoWF", title: "World of Warcraft (forever)" }]), t.env, t.fetcher);
    const body = (await res.json()) as any;
    expect(body.games.map((g: any) => g.name)).toEqual(["Doom", "Overwatch", "World of Warcraft"]);
    expect(t.calls.filter((c) => c.url.includes("api.igdb.com"))).toHaveLength(1);
    expect(t.calls.find((c) => c.url.includes("multiquery"))?.body).toContain('uid = ("10","2357570") & external_game_source = 1');
    expect(t.r2.objects.has("explore/v1/battlenet/Pro")).toBe(true);
  });

  it("tries the plain name next, and a Steam game IGDB lacks by ID by its title", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, { "Call of Duty": game(4, "Call of Duty"), Portal: game(5, "Portal") }, {});
    const res = await handle(post([{ source: "epic", id: "c", title: "Call of Duty®" }, { source: "steam", id: "400", title: "Portal" }]), t.env, t.fetcher);
    const body = (await res.json()) as any;
    expect(body.games.map((g: any) => g.name)).toEqual(["Call of Duty", "Portal"]);
    expect(t.calls.filter((c) => c.url.includes("multiquery"))).toHaveLength(2);
  });

  it("charges a token per IGDB call, per client and from the shared budget, and none when everything is saved", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, {}, { "10": game(1, "Doom") });
    const upstream = limiter(100);
    const igdb = fixedBudget(100);
    t.env.UPSTREAM_LIMIT = upstream;
    t.env.IGDB_BUDGET = igdb.ns;
    await handle(post([{ source: "steam", id: "10" }, { source: "steam", id: "11" }]), t.env, t.fetcher);
    expect(upstream.keys).toHaveLength(1);
    expect(igdb.state.takes).toBe(1);
    await handle(post([{ source: "steam", id: "10" }]), t.env, t.fetcher);
    expect(upstream.keys).toHaveLength(1);

    // Three calls (the ID lookup misses, then the title and slug searches): three tokens.
    await handle(post([{ source: "steam", id: "12", title: "Twelve" }]), t.env, t.fetcher);
    expect(upstream.keys).toHaveLength(4);
    expect(igdb.state.takes).toBe(4);

    t.env.UPSTREAM_LIMIT = limiter(0);
    expect((await handle(post([{ source: "steam", id: "13" }]), t.env, t.fetcher)).status).toBe(429);
  });

  it("stops a batch at the first call the limits refuse, leaving the rest for later", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, {}, {});
    t.env.IGDB_BUDGET = fixedBudget(2).ns;
    const res = await handle(post([{ source: "steam", id: "1", title: "One" }, { source: "epic", id: "e", title: "Two" }]), t.env, t.fetcher);
    expect(res.status).toBe(200);
    const body = (await res.json()) as any;
    expect(t.calls.filter((c) => c.url.includes("api.igdb.com"))).toHaveLength(2);
    // Epic's name and slug were searched in two calls; Steam's slug search never got a call.
    expect(body.games.map((g: any) => (g.later ? "later" : g.none ? "none" : g.name))).toEqual(["later", "none"]);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/v4/explore/v1/steam/"))).toBe(false);
  });

  it("makes no IGDB call on a deployed Worker without the shared IGDB budget", async () => {
    const t = setup();
    igdbRoutes(t);
    t.env.REQUIRE_LIMITS = "true";
    t.env.ALL_LIMIT = limiter(100);
    t.env.UPSTREAM_LIMIT = limiter(100);
    const res = await handle(post([{ source: "steam", id: "1" }]), t.env, t.fetcher);
    expect(res.status).toBe(503);
    expect(t.calls.filter((c) => c.url.includes("api.igdb.com"))).toHaveLength(0);
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/"))).toBe(false);
  });

  it("refuses anything that isn't a small, valid batch", async () => {
    const t = setup();
    expect((await handle(get("/v1/explore"), t.env, t.fetcher)).status).toBe(405);
    expect((await handle(post([]), t.env, t.fetcher)).status).toBe(400);
    expect((await handle(post([{ source: "steam", id: "../x" }]), t.env, t.fetcher)).status).toBe(400);
    expect((await handle(post([{ source: "nope", id: "1" }]), t.env, t.fetcher)).status).toBe(400);
    expect((await handle(post(Array.from({ length: 21 }, (_, i) => ({ source: "steam", id: String(i + 1) }))), t.env, t.fetcher)).status).toBe(400);
    const text = new Request("https://proxy.test/v1/explore", { method: "POST", headers: { "Content-Type": "text/plain" }, body: "{}" });
    expect((await handle(text, t.env, t.fetcher)).status).toBe(415);
    const big = new Request("https://proxy.test/v1/explore", { method: "POST", headers: { "Content-Type": "application/json" }, body: "x".repeat(9000) });
    expect((await handle(big, t.env, t.fetcher)).status).toBe(413);
  });

  it("says wait when IGDB fails, remembering no misses", async () => {
    const t = setup();
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/multiquery", () => new Response("busy", { status: 429 }));
    const res = await handle(post([{ source: "steam", id: "10" }, { source: "epic", id: "a", title: "Hades" }]), t.env, t.fetcher);
    expect(res.status).toBe(503);
    expect(res.headers.get("Retry-After")).toBe("60");
    expect([...t.r2.objects.keys()].some((k) => k.startsWith("none/"))).toBe(false);
  });

  it("leaves games it had no calls left for as later, not none", async () => {
    const t = setup();
    igdbRoutes(t);
    multiquery(t, {}, {});
    const games = Array.from({ length: 20 }, (_, i) => ({ source: i < 2 ? "steam" : "epic", id: `${i + 1}`, title: `Edition Game ${i} Deluxe Edition™` }));
    const body = (await (await handle(post(games), t.env, t.fetcher)).json()) as any;
    expect(t.calls.filter((c) => c.url.includes("multiquery")).length).toBeLessThanOrEqual(6);
    expect(body.games.some((g: any) => g.later)).toBe(true);
    expect(body.games.some((g: any) => g.none)).toBe(true);
  });
});

describe("discover", () => {
  const genres = [{ id: 12, name: "Role-playing (RPG)" }, { id: 5, name: "Shooter" }, { id: 0, name: "Bad" }, { id: 7, name: "<script>" }];
  const row = (id: number, name: string, extra: object = {}) => ({ id, name, genres: [{ name: "Shooter" }], hypes: 50, ...extra });
  const routes = (t: ReturnType<typeof setup>, games: object[]) => {
    igdbRoutes(t);
    t.routes.set("https://api.igdb.com/v4/genres", () => Response.json(genres));
    t.routes.set("https://api.igdb.com/v4/games", () => Response.json(games));
  };

  it("lists checked IGDB genres and caches them", async () => {
    const t = setup();
    routes(t, []);
    const body = (await (await handle(get("/v1/genres"), t.env, t.fetcher)).json()) as any;
    expect(body).toEqual({ v: 1, genres: [{ id: 12, name: "Role-playing (RPG)" }, { id: 5, name: "Shooter" }] });
    const before = t.calls.length;
    await handle(get("/v1/genres"), t.env, t.fetcher);
    expect(t.calls.length).toBe(before);
  });

  it("lists upcoming PC games with follower counts and date precision, the same for everyone", async () => {
    const t = setup();
    routes(t, [
      row(1, "Big Game", { hypes: 1240, first_release_date: 1800000000, release_dates: [{ platform: 6, date: 1800000000, date_format: 2 }, { platform: 48, date: 1790000000, date_format: 0 }] }),
      row(2, "Exact", { release_dates: [{ platform: 6, date: 1800000000, date_format: 0 }] }),
      row(2, "Duplicate"),
      { id: "x", name: "Bad" },
    ]);
    const res = await handle(get("/v1/discover/upcoming"), t.env, t.fetcher);
    expect(res.status).toBe(200);
    const body = (await res.json()) as any;
    expect(body.games.map((g: any) => [g.name, g.hypes, g.precision])).toEqual([["Big Game", 1240, "year"], ["Exact", 50, "day"]]);
    const query = t.calls.find((c) => c.url.endsWith("/games"))!.body!;
    expect(query).toContain("platforms = (6)");
    expect(query).toContain("game_type = (0,4,8,9,10)");
    expect(query).toContain("sort hypes desc");
    expect(query).toMatch(/first_release_date > \d+/);
    expect(t.r2.objects.has("discover/v1/upcoming/all")).toBe(true);
  });

  it("takes only genres IGDB lists, so R2 holds one list per real genre", async () => {
    const t = setup();
    routes(t, [row(1, "Shooty")]);
    expect((await handle(get("/v1/discover/new?genre=5"), t.env, t.fetcher)).status).toBe(200);
    expect(t.calls.find((c) => c.url.endsWith("/games"))!.body).toContain("genres = (5)");
    expect((await handle(get("/v1/discover/new?genre=999"), t.env, t.fetcher)).status).toBe(400);
    expect((await handle(get("/v1/discover/new?genre=5;"), t.env, t.fetcher)).status).toBe(400);
    expect((await handle(get("/v1/discover/old"), t.env, t.fetcher)).status).toBe(404);
    expect([...t.r2.objects.keys()].filter((k) => k.startsWith("discover/v1/new/"))).toEqual(["discover/v1/new/5"]);
  });

  it("refreshes after six hours, and serves the stale list when IGDB or the limits say no", async () => {
    const t = setup();
    routes(t, [row(1, "Old")]);
    await handle(get("/v1/discover/new"), t.env, t.fetcher);
    t.r2.objects.get("discover/v1/new/all")!.uploaded = new Date(Date.now() - 7 * 3600 * 1000);
    t.routes.set("https://api.igdb.com/v4/games", () => new Response("down", { status: 500 }));
    const stale = (await (await handle(get("/v1/discover/new"), t.env, t.fetcher)).json()) as any;
    expect(stale.games[0].name).toBe("Old");

    t.env.UPSTREAM_LIMIT = limiter(0);
    expect((await handle(get("/v1/discover/new"), t.env, t.fetcher)).status).toBe(200);
    const u = setup();
    routes(u, []);
    u.env.UPSTREAM_LIMIT = limiter(0);
    expect((await handle(get("/v1/discover/new"), u.env, u.fetcher)).status).toBe(429);
  });

  it("charges the shared IGDB budget and fails closed without it on a deployed Worker", async () => {
    const t = setup();
    routes(t, [row(1, "Soon")]);
    const igdb = fixedBudget(100);
    t.env.IGDB_BUDGET = igdb.ns;
    await handle(get("/v1/discover/upcoming"), t.env, t.fetcher);
    expect(igdb.state.takes).toBe(1);

    const u = setup();
    routes(u, [row(1, "Soon")]);
    u.env.REQUIRE_LIMITS = "true";
    u.env.ALL_LIMIT = limiter(100);
    u.env.UPSTREAM_LIMIT = limiter(100);
    expect((await handle(get("/v1/discover/upcoming"), u.env, u.fetcher)).status).toBe(429);
    expect(u.calls.filter((c) => c.url.includes("api.igdb.com"))).toHaveLength(0);
  });
});
