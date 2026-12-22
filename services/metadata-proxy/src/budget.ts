/**
 * IGDB's limit is 4 requests a second for the whole app (api-docs.igdb.com), and Workers rate-limit bindings
 * count per Cloudflare location, so they can't keep to it. Every IGDB call takes a turn from one Durable Object
 * per credential set instead (chargeIgdb in upstream.ts): all locations share one budget.
 */
export const IGDB_PER_WINDOW = 4;

/** A little over a second, so differences in delay between here and IGDB can't fit a fifth call into one of its seconds. */
export const IGDB_WINDOW_MS = 1100;

/** The answer to one request for a turn: ok, or how long until a turn frees up. */
export type BudgetAnswer = { ok: true } | { ok: false; waitMs: number };

/** At most `limit` turns in any `windowMs`: the times of the turns given in the last window. */
export class SlidingWindow {
  private times: number[] = [];

  constructor(private readonly limit: number, private readonly windowMs: number) {}

  take(now: number): BudgetAnswer {
    this.times = this.times.filter((t) => t > now - this.windowMs && t <= now);
    if (this.times.length < this.limit) {
      this.times.push(now);
      return { ok: true };
    }

    return { ok: false, waitMs: Math.max(1, this.times[0] + this.windowMs - now) };
  }
}

/**
 * The shared IGDB budget (Durable Object class IgdbBudget, binding IGDB_BUDGET). A Durable Object handles one
 * request at a time, so the count needs no lock. It lives in memory: if the object is evicted after a quiet
 * spell, nothing is lost, because the window is only a second long.
 */
export class IgdbBudget {
  private readonly window = new SlidingWindow(IGDB_PER_WINDOW, IGDB_WINDOW_MS);

  constructor(_state: unknown, _env: unknown, private readonly now: () => number = Date.now) {}

  async fetch(_request: Request): Promise<Response> {
    return Response.json(this.window.take(this.now()));
  }
}
