import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { IGDB_PER_WINDOW, IGDB_WINDOW_MS, SlidingWindow } from "../src/budget";
import { clientKey, handle } from "../src/index";
import { budgetTiming, type Env, type Fetch, type RateLimiter } from "../src/upstream";
import { FakeClock, fakeBudget, fixedBudget } from "./budget-fake";

class FakeR2 {
  readonly objects = new Map<string, { data: string; uploaded: Date; etag: string }>();
  private n = 0;
  async get(key: string) {
    const o = this.objects.get(key);
    if (!o) return null;
    return { body: new TextEncoder().encode(o.data).buffer, etag: o.etag, uploaded: o.uploaded, httpMetadata: {}, json: async () => JSON.parse(o.data) };
  }
  async head(key: string) {
    const o = this.objects.get(key);
    return o ? { uploaded: o.uploaded } : null;
  }
  async put(key: string, data: ArrayBuffer | string) {
    this.objects.set(key, { data: typeof data === "string" ? data : new TextDecoder().decode(data), uploaded: new Date(), etag: `e${++this.n}` });
    return {};
  }
}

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

const IGDB = "https://api.igdb.com/v4/";
const FOUND = [{ game: { name: "A game", summary: "Text" } }];

/** One Worker location: its own per-client limiters, the shared R2 and the shared budget. */
function location(shared: { r2: FakeR2; budget: Env["IGDB_BUDGET"]; clock: FakeClock; igdbAt: number[] }, rows: unknown = FOUND) {
  const env = {
    ART: shared.r2 as unknown as R2Bucket, IGDB_CLIENT_ID: "id", IGDB_CLIENT_SECRET: "secret", REQUIRE_LIMITS: "true",
    ALL_LIMIT: limiter(1000), UPSTREAM_LIMIT: limiter(1000), IGDB_BUDGET: shared.budget,
  } as Env;
  const fetcher: Fetch = async (url) => {
    if (url.startsWith("https://id.twitch.tv/")) return Response.json({ access_token: "tok", expires_in: 3600 });
    if (url.startsWith(IGDB)) {
      shared.igdbAt.push(shared.clock.now);
      if (url.endsWith("/genres")) return Response.json([{ id: 5, name: "Shooter" }]);
      return Response.json(rows);
    }
    return new Response("nope", { status: 404 });
  };
  return { env, fetcher };
}

const get = (path: string, ip = "203.0.113.1") => new Request(`https://proxy.test${path}`, { headers: { "CF-Connecting-IP": ip } });

/** The most IGDB calls that fall within any one window. */
function busiestWindow(times: number[], windowMs: number): number {
  const sorted = [...times].sort((a, b) => a - b);
  let most = 0;
  for (let i = 0; i < sorted.length; i++) {
    most = Math.max(most, sorted.filter((t) => t >= sorted[i] && t < sorted[i] + windowMs).length);
  }
  return most;
}

const saved = { ...budgetTiming };
let clock: FakeClock;
beforeEach(() => {
  clock = new FakeClock();
  budgetTiming.sleep = clock.sleep;
});
afterEach(() => {
  Object.assign(budgetTiming, saved);
});

describe("M2: the sliding window", () => {
  it("gives four turns a window, then says how long to wait, and refills", () => {
    const w = new SlidingWindow(IGDB_PER_WINDOW, IGDB_WINDOW_MS);
    for (let i = 0; i < IGDB_PER_WINDOW; i++) expect(w.take(1000 + i * 10).ok).toBe(true);
    const refused = w.take(1100);
    expect(refused).toEqual({ ok: false, waitMs: 1000 + IGDB_WINDOW_MS - 1100 });
    expect(w.take(1000 + IGDB_WINDOW_MS - 1).ok).toBe(false);
    expect(w.take(1000 + IGDB_WINDOW_MS).ok).toBe(true);
    expect(w.take(1000 + IGDB_WINDOW_MS).ok).toBe(false);
  });
});

describe("M2: one IGDB budget for every location and route", () => {
  it("keeps concurrent requests from several locations and routes under the ceiling", async () => {
    const budget = fakeBudget(clock);
    const shared = { r2: new FakeR2(), budget: budget.ns, clock, igdbAt: [] as number[] };
    const locations = [location(shared), location(shared), location(shared)];
    const paths = [
      ...Array.from({ length: 6 }, (_, i) => `/v1/details/epic/d${i}?title=Game%20${i}`),
      ...Array.from({ length: 6 }, (_, i) => `/v1/explore/gog/${100 + i}`),
      ...Array.from({ length: 4 }, (_, i) => `/v1/cover/epic/c${i}?title=Cover%20${i}`),
      "/v1/genres",
    ];

    const statuses = await Promise.all(paths.map((p, i) => {
      const at = locations[i % locations.length];
      return handle(get(p, `203.0.113.${i}`), at.env, at.fetcher).then((r) => r.status);
    }));

    expect(busiestWindow(shared.igdbAt, IGDB_WINDOW_MS)).toBeLessThanOrEqual(IGDB_PER_WINDOW);
    expect(shared.igdbAt.length).toBe(budget.state.granted);
    // Whatever didn't get a turn was told to wait, never "not found".
    expect(statuses.every((s) => s === 200 || s === 404 || s === 429)).toBe(true);
    expect(statuses.filter((s) => s === 429).length).toBeGreaterThan(0);
    // A miss is remembered only for a request IGDB really answered, never for one the budget refused.
    const refused = paths.filter((_, i) => statuses[i] === 429);
    for (const key of [...shared.r2.objects.keys()].filter((k) => k.startsWith("none/"))) {
      expect(refused.some((p) => key.includes(p.split("?")[0].split("/").slice(-2).join("/")))).toBe(false);
    }
    // One object for the credential set, named without the client ID.
    expect(new Set(budget.state.names).size).toBe(1);
    expect(budget.state.names[0]).not.toContain("id");
  });

  it("charges every IGDB call of a request, title fallbacks included, and nothing for a saved answer", async () => {
    const budget = fakeBudget(clock);
    const shared = { r2: new FakeR2(), budget: budget.ns, clock, igdbAt: [] as number[] };
    const at = location(shared, []);
    budgetTiming.maxWaitMs = 5000;

    // "Name™ Deluxe Edition": the exact title, the title without ™, then without the edition, then by slug: four searches.
    expect((await handle(get("/v1/details/epic/abc?title=Name%E2%84%A2%20Deluxe%20Edition"), at.env, at.fetcher)).status).toBe(404);
    expect(shared.igdbAt).toHaveLength(4);
    expect(budget.state.granted).toBe(4);

    const takes = budget.state.takes;
    expect((await handle(get("/v1/details/epic/abc?title=Name%E2%84%A2%20Deluxe%20Edition"), at.env, at.fetcher)).status).toBe(404);
    expect(budget.state.takes).toBe(takes);
  });

  it("waits briefly for a turn that frees up soon, on the budget's clock", async () => {
    const budget = fakeBudget(clock);
    const shared = { r2: new FakeR2(), budget: budget.ns, clock, igdbAt: [] as number[] };
    const at = location(shared);
    for (let i = 0; i < IGDB_PER_WINDOW; i++) {
      expect((await handle(get(`/v1/details/gog/${i + 1}`), at.env, at.fetcher)).status).toBe(200);
    }
    // 200 ms later, the oldest turn frees up in 900 ms: within the wait allowed, so the call waits instead of failing.
    clock.now += 200;
    const before = clock.now;
    expect((await handle(get("/v1/details/gog/99"), at.env, at.fetcher)).status).toBe(200);
    expect(clock.now - before).toBeGreaterThan(0);
    expect(clock.now - before).toBe(IGDB_WINDOW_MS - 200);

    // A wait longer than allowed is a refusal ("wait"), not a long-held request.
    for (let i = 0; i < 3; i++) await handle(get(`/v1/details/gog/${200 + i}`), at.env, at.fetcher);
    expect((await handle(get("/v1/details/gog/300"), at.env, at.fetcher)).status).toBe(429);
  });

  it("counts the retry after a 401 as a second call", async () => {
    const budget = fixedBudget(100);
    const r2 = new FakeR2();
    await r2.put("meta/igdb-token.json", JSON.stringify({ token: "old", expires: Date.now() + 3600_000 }));
    const env = { ART: r2 as unknown as R2Bucket, IGDB_CLIENT_ID: "id", IGDB_CLIENT_SECRET: "secret", IGDB_BUDGET: budget.ns } as Env;
    const fetcher: Fetch = async (url, init) => {
      if (url.startsWith("https://id.twitch.tv/")) return Response.json({ access_token: "new", expires_in: 3600 });
      const auth = new Headers(init?.headers).get("Authorization");
      return auth === "Bearer old" ? new Response("no", { status: 401 }) : Response.json(FOUND);
    };
    expect((await handle(get("/v1/details/gog/1207658924"), env, fetcher)).status).toBe(200);
    expect(budget.state.takes).toBe(2);
  });

  it("makes no IGDB call and remembers nothing when the budget is used up", async () => {
    const shared = { r2: new FakeR2(), budget: fixedBudget(0).ns, clock, igdbAt: [] as number[] };
    const at = location(shared, []);
    for (const path of ["/v1/details/gog/1", "/v1/explore/gog/2", "/v1/cover/epic/x?title=Some%20Game", "/v1/genres"]) {
      expect((await handle(get(path), at.env, at.fetcher)).status, path).toBe(429);
    }
    expect(shared.igdbAt).toHaveLength(0);
    expect([...shared.r2.objects.keys()].filter((k) => k.startsWith("none/") || k.startsWith("discover/"))).toEqual([]);
  });

  it("fails closed when the budget can't be reached, but still serves saved lists", async () => {
    const budget = fakeBudget(clock);
    budget.state.down = true;
    const shared = { r2: new FakeR2(), budget: budget.ns, clock, igdbAt: [] as number[] };
    const at = location(shared, []);
    expect((await handle(get("/v1/details/gog/1"), at.env, at.fetcher)).status).toBe(429);
    expect(shared.igdbAt).toHaveLength(0);
    expect([...shared.r2.objects.keys()].filter((k) => k.startsWith("none/"))).toEqual([]);

    // A stale genre list is served rather than nothing.
    await shared.r2.put("discover/v1/genres", JSON.stringify({ v: 1, genres: [{ id: 5, name: "Shooter" }] }));
    shared.r2.objects.get("discover/v1/genres")!.uploaded = new Date(Date.now() - 30 * 24 * 3600 * 1000);
    const res = await handle(get("/v1/genres"), at.env, at.fetcher);
    expect(res.status).toBe(200);
    expect(shared.igdbAt).toHaveLength(0);
  });

  it("gives each credential set its own budget", async () => {
    const budget = fakeBudget(clock);
    const r2 = new FakeR2();
    const a = location({ r2, budget: budget.ns, clock, igdbAt: [] });
    const b = location({ r2, budget: budget.ns, clock, igdbAt: [] });
    b.env.IGDB_CLIENT_ID = "other";
    await handle(get("/v1/explore/gog/1"), a.env, a.fetcher);
    await handle(get("/v1/explore/gog/2"), b.env, b.fetcher);
    expect(new Set(budget.state.names).size).toBe(2);
  });
});

describe("M2: per-client keys", () => {
  it("counts an IPv6 client by its /64 network", () => {
    expect(clientKey("2001:db8:1:2:aaaa::1")).toBe("2001:db8:1:2::/64");
    expect(clientKey("2001:0db8:0001:0002:ffff:eeee:dddd:cccc")).toBe("2001:db8:1:2::/64");
    expect(clientKey("2001:db8::1")).toBe("2001:db8:0:0::/64");
    expect(clientKey("2001:db8:1:3::1")).not.toBe(clientKey("2001:db8:1:2::1"));
    expect(clientKey("::ffff:198.51.100.7")).toBe("198.51.100.7");
    expect(clientKey("198.51.100.7")).toBe("198.51.100.7");
    expect(clientKey(null)).toBe("unknown");
  });

  it("puts every address of one /64 under one limit", async () => {
    const r2 = new FakeR2();
    const all = limiter(2);
    const env = { ART: r2 as unknown as R2Bucket, ALL_LIMIT: all } as Env;
    const fetcher: Fetch = async () => new Response("nope", { status: 404 });
    const statuses = [];
    for (let i = 1; i <= 3; i++) {
      statuses.push((await handle(get("/v1/genres", `2001:db8:1:2::${i}`), env, fetcher)).status);
    }
    expect(statuses[2]).toBe(429);
    expect(new Set(all.keys)).toEqual(new Set(["2001:db8:1:2::/64"]));
  });
});
