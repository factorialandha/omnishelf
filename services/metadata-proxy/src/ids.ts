/** Store IDs the proxy accepts, mirroring IdPatterns in Omnishelf.Core. Anything else is refused before any upstream call. */
export const SOURCES = ["steam", "epic", "gog", "ubisoft", "xbox", "ea", "battlenet", "amazon", "itch", "riot", "rockstar"] as const;
export type Source = (typeof SOURCES)[number];

const PATTERNS: Record<Source, RegExp> = {
  steam: /^[0-9]{1,10}$/,
  ubisoft: /^[0-9]{1,10}$/,
  gog: /^[0-9]{1,20}$/,
  epic: /^[A-Za-z0-9_-]{1,128}$/,
  xbox: /^[A-Za-z0-9.-]{1,100}_[a-z0-9]{13}$/,
  ea: /^[A-Za-z0-9._-]{1,64}(,[A-Za-z0-9._-]{1,64}){0,19}$/,
  battlenet: /^[A-Za-z0-9]{1,16}$/,
  amazon: /^amzn1\.adg\.product\.[A-Za-z0-9-]{1,64}$/,
  itch: /^[0-9]{1,20}$/,
  riot: /^[a-z0-9_]{1,40}\.[a-z0-9_]{1,20}$/,
  rockstar: /^[a-z0-9_]{1,32}$/,
};

export function isSource(value: string): value is Source {
  return (SOURCES as readonly string[]).includes(value);
}

export function isValidId(source: Source, id: string): boolean {
  return PATTERNS[source].test(id);
}

/** Titles are only used for a name search: printable, no quotes or backslashes (IGDB query syntax), 1-120 chars. */
export function cleanTitle(raw: string | null): string | null {
  if (raw === null) {
    return null;
  }

  const title = raw.normalize("NFC").trim();
  if (title.length === 0 || title.length > 120 || /[\u0000-\u001f\u007f";\\]/u.test(title)) {
    return null;
  }

  return title;
}
