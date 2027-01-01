import { describe, expect, it } from "vitest";
import { handle, readImage } from "../src/index";
import type { Env, Fetch } from "../src/upstream";

/** R2 with what token renewal needs: etags and conditional puts (onlyIf.etagMatches). */
class FakeR2 {
  readonly objects = new Map<string, { data: ArrayBuffer | string; type?: string; uploaded: Date; etag: string }>();
  private version = 0;
  /** Runs once before the next put: lets a test write in between a read and a conditional write. */
  beforePut: (() => void) | null = null;

  async get(key: string) {
    const o = this.objects.get(key);
    if (!o) return null;
    const text = typeof o.data === "string" ? o.data : new TextDecoder().decode(o.data);
    const body = typeof o.data === "string" ? new TextEncoder().encode(o.data).buffer : o.data;
    return { body, etag: o.etag, uploaded: o.uploaded, httpMetadata: { contentType: o.type }, json: async () => JSON.parse(text) };
  }

  async head(key: string) {
    const o = this.objects.get(key);
    return o ? { uploaded: o.uploaded, etag: o.etag } : null;
  }

  async put(key: string, data: ArrayBuffer | string, opts?: { httpMetadata?: { contentType?: string }; onlyIf?: { etagMatches?: string } }) {
    const hook = this.beforePut;
    this.beforePut = null;
    hook?.();
    const current = this.objects.get(key);
    if (opts?.onlyIf?.etagMatches !== undefined && current?.etag !== opts.onlyIf.etagMatches) {
      return null;
    }

    this.set(key, data, opts?.httpMetadata?.contentType);
    return {};
  }

  set(key: string, data: ArrayBuffer | string, type?: string) {
    this.objects.set(key, { data, type, uploaded: new Date(), etag: `e${++this.version}` });
  }
}

type Respond = (init?: RequestInit) => Response | Promise<Response>;

function setup() {
  const r2 = new FakeR2();
  const env = { ART: r2 as unknown as R2Bucket, IGDB_CLIENT_ID: "id", IGDB_CLIENT_SECRET: "secret" } as Env;
  const calls: { url: string; auth?: string; body?: string }[] = [];
  const routes = new Map<string, Respond>();
  const fetcher: Fetch = async (url, init) => {
    const headers = new Headers(init?.headers);
    calls.push({ url, auth: headers.get("Authorization") ?? undefined, body: typeof init?.body === "string" ? init.body : undefined });
    for (const [prefix, respond] of routes) {
      if (url.startsWith(prefix)) return respond(init);
    }
    return new Response("nope", { status: 404 });
  };
  const count = (prefix: string) => calls.filter((c) => c.url.startsWith(prefix)).length;
  return { r2, env, calls, routes, fetcher, count };
}

const TOKEN_KEY = "meta/igdb-token.json";
const TWITCH = "https://id.twitch.tv/";
const IGDB = "https://api.igdb.com/v4/";
const get = (path: string) => new Request(`https://proxy.test${path}`, { headers: { "CF-Connecting-IP": "203.0.113.1" } });
const post = (path: string, body: unknown) => new Request(`https://proxy.test${path}`, {
  method: "POST", headers: { "CF-Connecting-IP": "203.0.113.1", "Content-Type": "application/json" }, body: JSON.stringify(body),
});
const saveToken = (t: ReturnType<typeof setup>, token: string) =>
  t.r2.set(TOKEN_KEY, JSON.stringify({ token, expires: Date.now() + 3600_000 }));
const savedToken = (t: ReturnType<typeof setup>) => JSON.parse(t.r2.objects.get(TOKEN_KEY)!.data as string).token;
const misses = (t: ReturnType<typeof setup>) => [...t.r2.objects.keys()].filter((k) => k.startsWith("none/"));

/** IGDB that refuses `bad` tokens with 401 and answers the rest with `rows`. */
function igdbAccepting(t: ReturnType<typeof setup>, bad: string[], rows: unknown) {
  t.routes.set(IGDB, (init) => {
    const auth = new Headers(init?.headers).get("Authorization") ?? "";
    return bad.some((b) => auth === `Bearer ${b}`) ? new Response("unauthorized", { status: 401 }) : Response.json(rows);
  });
}

const DETAILS = "/v1/details/gog/1207658924";
const FOUND = [{ game: { name: "A game", summary: "Text" } }];

describe("L1: a revoked IGDB token", () => {
  it("renews a cached, unexpired token after a 401 and retries exactly once", async () => {
    const t = setup();
    saveToken(t, "old");
    t.routes.set(TWITCH, () => Response.json({ access_token: "new", expires_in: 3600 }));
    igdbAccepting(t, ["old"], FOUND);

    const res = await handle(get(DETAILS), t.env, t.fetcher);
    expect(res.status).toBe(200);
    expect(t.count(TWITCH)).toBe(1);
    expect(t.calls.filter((c) => c.url.startsWith(IGDB)).map((c) => c.auth)).toEqual(["Bearer old", "Bearer new"]);
    expect(savedToken(t)).toBe("new");
  });

  it("uses the renewed token for the rest of the request", async () => {
    const t = setup();
    saveToken(t, "old");
    t.routes.set(TWITCH, () => Response.json({ access_token: "new", expires_in: 3600 }));
    // The ID lookup finds nothing, so the title searches follow: only the first call may see "old".
    igdbAccepting(t, ["old"], []);

    expect((await handle(get("/v1/details/epic/abc123?title=Some%20Game"), t.env, t.fetcher)).status).toBe(404);
    const auths = t.calls.filter((c) => c.url.startsWith(IGDB)).map((c) => c.auth);
    expect(auths.filter((a) => a === "Bearer old")).toHaveLength(1);
    expect(t.count(TWITCH)).toBe(1);
  });

  it("treats a second 401 as a temporary failure: one retry, no miss, no token in the answer", async () => {
    const t = setup();
    saveToken(t, "old");
    t.routes.set(TWITCH, () => Response.json({ access_token: "also-bad", expires_in: 3600 }));
    igdbAccepting(t, ["old", "also-bad"], FOUND);

    const res = await handle(get(DETAILS), t.env, t.fetcher);
    expect(res.status).toBe(503);
    expect(t.count(IGDB)).toBe(2);
    expect(t.count(TWITCH)).toBe(1);
    expect(misses(t)).toEqual([]);
    const body = await res.text();
    expect(body).not.toContain("old");
    expect(body).not.toContain("also-bad");
  });

  it("never renews on a 429", async () => {
    const t = setup();
    saveToken(t, "good");
    t.routes.set(TWITCH, () => Response.json({ access_token: "new", expires_in: 3600 }));
    t.routes.set(IGDB, () => new Response("slow down", { status: 429 }));

    expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(503);
    expect(t.count(TWITCH)).toBe(0);
    expect(t.count(IGDB)).toBe(1);
    expect(savedToken(t)).toBe("good");
    expect(misses(t)).toEqual([]);
  });

  it("uses a token another request already renewed instead of asking Twitch again", async () => {
    const t = setup();
    saveToken(t, "old");
    t.routes.set(TWITCH, () => Response.json({ access_token: "mine", expires_in: 3600 }));
    // IGDB refuses "old"; by the time this request sees the 401, another request has saved "theirs".
    t.routes.set(IGDB, (init) => {
      const auth = new Headers(init?.headers).get("Authorization");
      if (auth === "Bearer old") {
        saveToken(t, "theirs");
        return new Response("unauthorized", { status: 401 });
      }
      return Response.json(FOUND);
    });

    expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(200);
    expect(t.count(TWITCH)).toBe(0);
    expect(t.calls.filter((c) => c.url.startsWith(IGDB)).map((c) => c.auth)).toEqual(["Bearer old", "Bearer theirs"]);
    expect(savedToken(t)).toBe("theirs");
  });

  it("doesn't overwrite a newer token saved while it was renewing", async () => {
    const t = setup();
    saveToken(t, "old");
    t.routes.set(TWITCH, () => Response.json({ access_token: "mine", expires_in: 3600 }));
    igdbAccepting(t, ["old"], FOUND);
    // Another request saves its token between this one's read and its write.
    t.r2.beforePut = () => saveToken(t, "theirs");

    expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(200);
    expect(savedToken(t)).toBe("theirs");
    expect(t.calls.filter((c) => c.url.startsWith(IGDB)).at(-1)?.auth).toBe("Bearer theirs");
  });
});

describe("L2: only a confirmed answer is remembered as a miss", () => {
  const routed = (rows: unknown) => {
    const t = setup();
    t.routes.set(TWITCH, () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set(IGDB, () => Response.json(rows));
    return t;
  };

  for (const [name, rows] of [
    ["an error object", { message: "Something went wrong", status: 500 }],
    ["malformed rows", [null, 3, "x"]],
    ["a list inside the list", [[{ game: {} }]]],
  ] as const) {
    it(`answers 503 and stores nothing for ${name}, then asks again`, async () => {
      const t = routed(rows);
      expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(503);
      expect(misses(t)).toEqual([]);

      t.routes.set(IGDB, () => Response.json(FOUND));
      expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(200);
    });
  }

  it("still remembers a miss for a valid empty answer", async () => {
    const t = routed([]);
    expect((await handle(get(DETAILS), t.env, t.fetcher)).status).toBe(404);
    expect(misses(t)).toEqual(["none/v4/details/v1/gog/1207658924"]);
  });

  it("doesn't remember a cover miss from an error object", async () => {
    const t = routed({ message: "bad" });
    expect((await handle(get("/v1/cover/epic/abc?title=Some%20Game"), t.env, t.fetcher)).status).toBe(503);
    expect(misses(t)).toEqual([]);
  });

  it("keeps the answered games of a partial multiquery and asks again for the missing one", async () => {
    const t = setup();
    t.routes.set(TWITCH, () => Response.json({ access_token: "tok", expires_in: 3600 }));
    const found = { id: 1, name: "First", genres: [{ name: "Shooter" }] };
    // q1's part is missing from the answer.
    t.routes.set(`${IGDB}multiquery`, () => Response.json([{ name: "q0", result: [found] }]));
    const games = [{ source: "epic", id: "aaa", title: "First" }, { source: "epic", id: "bbb", title: "Second" }];

    const res = await handle(post("/v1/explore", { games }), t.env, t.fetcher);
    expect(res.status).toBe(200);
    const body = (await res.json()) as { games: Record<string, unknown>[] };
    expect(body.games[0].later).toBeUndefined();
    expect(body.games[0].none).toBeUndefined();
    expect(body.games[1]).toEqual({ later: true });
    expect(misses(t)).toEqual([]);

    // The next batch asks only about the second game.
    t.routes.set(IGDB, () => Response.json([]));
    t.routes.delete(`${IGDB}multiquery`);
    const again = await handle(post("/v1/explore", { games }), t.env, t.fetcher);
    expect(((await again.json()) as { games: unknown[] }).games[1]).toEqual({ none: true });
    expect(t.calls.at(-2)?.body).toContain("Second");
    expect(t.calls.at(-1)?.body).toContain('slug = ("second")');
  });

  it("treats a malformed multiquery part as missing, not as no match", async () => {
    const t = setup();
    t.routes.set(TWITCH, () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set(`${IGDB}multiquery`, () => Response.json([{ name: "q0", result: [] }, { name: "q1", result: { error: true } }]));
    t.routes.set(`${IGDB}games`, () => Response.json([])); // First's slug search, alone in the second call.
    const games = [{ source: "epic", id: "aaa", title: "First" }, { source: "epic", id: "bbb", title: "Second" }];

    const body = (await (await handle(post("/v1/explore", { games }), t.env, t.fetcher)).json()) as { games: unknown[] };
    expect(body.games[1]).toEqual({ later: true });
    expect(misses(t).some((k) => k.includes("epic/bbb"))).toBe(false);
  });

  it("doesn't store an empty genre list from an odd answer", async () => {
    const t = routed({ message: "bad" });
    expect((await handle(get("/v1/genres"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("discover/v1/genres")).toBe(false);

    t.routes.set(IGDB, () => Response.json([]));
    expect((await handle(get("/v1/genres"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("discover/v1/genres")).toBe(false);
  });

  it("doesn't store an empty New list, but keeps a genre's empty list", async () => {
    const t = routed([]);
    expect((await handle(get("/v1/discover/new"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("discover/v1/new/all")).toBe(false);

    t.r2.set("discover/v1/genres", JSON.stringify({ v: 1, genres: [{ id: 5, name: "Shooter" }] }));
    expect((await handle(get("/v1/discover/new?genre=5"), t.env, t.fetcher)).status).toBe(200);
    expect(t.r2.objects.has("discover/v1/new/5")).toBe(true);
  });

  it("doesn't store a list whose rows are all unusable", async () => {
    const t = routed([{ nonsense: true }, { id: "x" }]);
    expect((await handle(get("/v1/discover/upcoming"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("discover/v1/upcoming/all")).toBe(false);
  });
});

describe("L3: image downloads are counted as they stream", () => {
  const MB = 1024 * 1024;
  const jpegStart = [0xff, 0xd8, 0xff, 0xe0];

  /** A body of `total` bytes in `chunk`-sized pieces, recording how much was pulled and whether it was cancelled. */
  function streamed(total: number, chunk: number, opts: { breakAfter?: number; header?: number[] } = {}) {
    const state = { pulled: 0, cancelled: false };
    const stream = new ReadableStream<Uint8Array>({
      pull(controller) {
        if (opts.breakAfter !== undefined && state.pulled >= opts.breakAfter) {
          controller.error(new Error("connection reset"));
          return;
        }
        const size = Math.min(chunk, total - state.pulled);
        if (size <= 0) {
          controller.close();
          return;
        }
        const part = new Uint8Array(size);
        if (state.pulled === 0) part.set(opts.header ?? jpegStart);
        state.pulled += size;
        controller.enqueue(part);
      },
      cancel() {
        state.cancelled = true;
      },
    });
    return { stream, state };
  }

  const imageRoute = (t: ReturnType<typeof setup>, body: ReadableStream<Uint8Array>, length?: number) =>
    t.routes.set("https://images.igdb.com/", () => new Response(body, {
      headers: { "Content-Type": "image/jpeg", ...(length === undefined ? {} : { "Content-Length": String(length) }) },
    }));

  it("stops a download with no Content-Length as soon as it passes the limit", async () => {
    const t = setup();
    const { stream, state } = streamed(20 * MB, MB);
    imageRoute(t, stream);

    expect((await handle(get("/v1/image/art/abc123"), t.env, t.fetcher)).status).toBe(404);
    expect(state.cancelled).toBe(true);
    expect(state.pulled).toBeLessThanOrEqual(6 * MB);
    expect(t.r2.objects.has("image/art/abc123")).toBe(false);
  });

  it("stops a download whose Content-Length understates it", async () => {
    const t = setup();
    const { stream, state } = streamed(10 * MB, MB);
    imageRoute(t, stream, 1000);

    expect((await handle(get("/v1/image/art/abc124"), t.env, t.fetcher)).status).toBe(404);
    expect(state.cancelled).toBe(true);
    expect(t.r2.objects.has("image/art/abc124")).toBe(false);
  });

  it("accepts an image of exactly the limit, and refuses one byte more across chunks", async () => {
    const exact = streamed(4 * MB, 3 * MB);
    expect((await readImage(new Response(exact.stream), 4 * MB))?.byteLength).toBe(4 * MB);

    const over = streamed(4 * MB + 1, 4 * MB);
    expect(await readImage(new Response(over.stream), 4 * MB)).toBeNull();
    expect(over.state.cancelled).toBe(true);

    const t = setup();
    imageRoute(t, streamed(4 * MB, MB).stream);
    expect((await handle(get("/v1/image/art/abc125"), t.env, t.fetcher)).status).toBe(200);
  });

  it("treats a stream cut off part way as a temporary failure: nothing saved, no miss", async () => {
    const t = setup();
    imageRoute(t, streamed(3 * MB, MB, { breakAfter: MB }).stream);

    expect((await handle(get("/v1/image/art/abc126"), t.env, t.fetcher)).status).toBe(503);
    expect(t.r2.objects.has("image/art/abc126")).toBe(false);
    expect(misses(t)).toEqual([]);
  });

  it("never saves bytes that aren't the image type they claim", async () => {
    const t = setup();
    imageRoute(t, streamed(1000, 1000, { header: [0x3c, 0x68, 0x74, 0x6d] }).stream);

    expect((await handle(get("/v1/image/shot/abc127"), t.env, t.fetcher)).status).toBe(404);
    expect(t.r2.objects.has("image/shot/abc127")).toBe(false);
  });

  it("applies the smaller limit to covers", async () => {
    const t = setup();
    t.routes.set(TWITCH, () => Response.json({ access_token: "tok", expires_in: 3600 }));
    t.routes.set(IGDB, () => Response.json([{ game: { cover: { image_id: "co1abc" } } }]));
    const { stream, state } = streamed(3 * MB, 512 * 1024);
    imageRoute(t, stream);

    expect((await handle(get("/v1/cover/gog/1207658924"), t.env, t.fetcher)).status).toBe(404);
    expect(state.cancelled).toBe(true);
    expect(t.r2.objects.has("cover/gog/1207658924")).toBe(false);
  });
});
