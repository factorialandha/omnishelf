import { IgdbBudget } from "../src/budget";
import type { BudgetNamespace } from "../src/upstream";

/** A fake clock the budget and the waits share. */
export class FakeClock {
  now = 1_000_000;
  sleep = async (ms: number) => {
    this.now += ms;
  };
}

/**
 * A Durable Object namespace in memory: the real IgdbBudget class, one object per name, on a fake clock.
 * `names` records which object each call asked for; `takes` counts turns asked for; `down` makes every call throw.
 */
export function fakeBudget(clock = new FakeClock()) {
  const objects = new Map<string, IgdbBudget>();
  const state = { takes: 0, granted: 0, down: false, names: [] as string[] };
  const ns: BudgetNamespace = {
    idFromName: (name) => name,
    get: (id: string) => ({
      fetch: async () => {
        state.names.push(id);
        if (state.down) throw new Error("Durable Object unavailable");
        state.takes++;
        let obj = objects.get(id);
        if (obj === undefined) {
          obj = new IgdbBudget(null, null, () => clock.now);
          objects.set(id, obj);
        }
        const res = await obj.fetch(new Request("https://igdb-budget/take", { method: "POST" }));
        const json = (await res.clone().json()) as { ok: boolean };
        if (json.ok) state.granted++;
        return res;
      },
    }),
  };
  return { ns, clock, state };
}

/** A budget that gives `turns` turns and then refuses with a long wait (no clock involved). */
export function fixedBudget(turns: number) {
  const state = { takes: 0 };
  const ns: BudgetNamespace = {
    idFromName: (name) => name,
    get: () => ({
      fetch: async () => {
        state.takes++;
        return Response.json(state.takes <= turns ? { ok: true } : { ok: false, waitMs: 60_000 });
      },
    }),
  };
  return { ns, state };
}
