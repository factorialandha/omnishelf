import { SOURCES } from "./ids";

/**
 * Opt-in anonymous usage stats (off by default). The app sends at most one small
 * summary a week, only after the user turns it on:
 *
 *   POST /v1/stats  {"v":1,"app":"0.1.1700","os":"10.0.22631","arch":"x64",
 *                    "launchers":{"steam":"10-49","gog":"1-9"},"on":["merge","owned"],
 *                    "failures":{"scan:ea:timeout":2},
 *                    "crashes":[{"type":"System.NullReferenceException","at":"Omnishelf.App.X.Y","n":1}]}
 *
 * The shape is fixed: every key, value and list entry is checked against a short allow-list, so nothing
 * free-form (a title, a path, a name) can be stored. There is no install ID, and the client IP is used
 * only for the rate limits, never stored. Accepted summaries go to Workers Analytics Engine. With no ID,
 * a determined caller can still send made-up summaries within the limits: treat the numbers as indicative.
 */
export const MAX_STATS_BYTES = 8 * 1024;

export const COUNT_BUCKETS = ["0", "1-9", "10-49", "50-199", "200+"] as const;

export const FEATURES = ["owned", "merge", "tv", "tray", "manual", "covers"] as const;

/** Failure keys are "{area}:{launcher}:{how}". */
const FAILURE_KINDS = ["scan:failed", "scan:timeout", "owned:failed", "owned:empty", "launch:error", "launch:blocked", "launch:notstarted", "install:error"];
const FAILURE_SOURCES = [...SOURCES, "manual"] as readonly string[];
const MAX_COUNT = 99;
const MAX_FAILURE_KINDS = 40;
const MAX_CRASHES = 5;

/** Code names only (an exception type, an Omnishelf method): a message or a path can't pass. */
const CODE_NAME = /^[A-Za-z0-9_.`]{1,160}$/;

export interface StatsSummary {
  app: string;
  os: string;
  arch: "x64" | "arm64";
  launchers: [string, string][];
  on: string[];
  failures: [string, number][];
  crashes: { type: string; at: string; n: number }[];
}

/** Analytics Engine, as much of it as the Worker uses. */
export interface StatsSink {
  writeDataPoint(point: { indexes?: string[]; blobs?: string[]; doubles?: number[] }): void;
}

/** The summary, or null when anything about it is off. */
export function parseStats(body: string): StatsSummary | null {
  let value: unknown;
  try {
    value = JSON.parse(body);
  } catch {
    return null;
  }

  if (!isObject(value) || !onlyKeys(value, ["v", "app", "os", "arch", "launchers", "on", "failures", "crashes"]) || value.v !== 1) {
    return null;
  }

  const { app, os, arch, launchers, on, failures, crashes } = value;
  if (typeof app !== "string" || !/^[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,6}$/.test(app)) return null;
  if (typeof os !== "string" || !/^10\.0\.[0-9]{5}$/.test(os)) return null;
  if (arch !== "x64" && arch !== "arm64") return null;
  if (!isObject(launchers)) return null;

  const pairs: [string, string][] = [];
  for (const [source, bucket] of Object.entries(launchers)) {
    if (!(SOURCES as readonly string[]).includes(source) || !(COUNT_BUCKETS as readonly unknown[]).includes(bucket)) {
      return null;
    }

    pairs.push([source, bucket as string]);
  }

  if (!Array.isArray(on) || on.length > FEATURES.length || new Set(on).size !== on.length
    || !on.every((f) => (FEATURES as readonly unknown[]).includes(f))) {
    return null;
  }

  if (!isObject(failures) || Object.keys(failures).length > MAX_FAILURE_KINDS) return null;
  const failed: [string, number][] = [];
  for (const [key, n] of Object.entries(failures)) {
    const parts = key.split(":");
    if (parts.length !== 3 || !FAILURE_SOURCES.includes(parts[1]) || !FAILURE_KINDS.includes(`${parts[0]}:${parts[2]}`) || !isCount(n)) {
      return null;
    }

    failed.push([key, n]);
  }

  if (!Array.isArray(crashes) || crashes.length > MAX_CRASHES) return null;
  const crashed: StatsSummary["crashes"] = [];
  for (const c of crashes) {
    if (!isObject(c) || !onlyKeys(c, ["type", "at", "n"]) || typeof c.type !== "string" || !CODE_NAME.test(c.type)
      || typeof c.at !== "string" || (c.at !== "" && !CODE_NAME.test(c.at)) || !isCount(c.n)) {
      return null;
    }

    crashed.push({ type: c.type, at: c.at, n: c.n });
  }

  pairs.sort(([a], [b]) => a.localeCompare(b));
  failed.sort(([a], [b]) => a.localeCompare(b));
  return { app, os, arch, launchers: pairs, on: [...on].sort(), failures: failed, crashes: crashed };
}

/**
 * One "summary" point (app, Windows build, architecture, launchers with their buckets, features on, and
 * the failure counts), then one "crash" point per crash kind (at most five).
 */
export function record(sink: StatsSink, s: StatsSummary): void {
  sink.writeDataPoint({
    indexes: ["v1"],
    blobs: [s.app, s.os, s.arch, s.launchers.map(([k, v]) => `${k}:${v}`).join(","), s.on.join(","), s.failures.map(([k, n]) => `${k}=${n}`).join(",")],
    doubles: [1],
  });
  for (const c of s.crashes) {
    sink.writeDataPoint({ indexes: ["crash"], blobs: [s.app, s.os, s.arch, c.type, c.at], doubles: [c.n] });
  }
}

function isCount(n: unknown): n is number {
  return typeof n === "number" && Number.isInteger(n) && n >= 1 && n <= MAX_COUNT;
}

function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === "object" && v !== null && !Array.isArray(v);
}

function onlyKeys(o: Record<string, unknown>, keys: string[]): boolean {
  const present = Object.keys(o);
  return present.length === keys.length && present.every((k) => keys.includes(k));
}
