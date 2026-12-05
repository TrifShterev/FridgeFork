// The only module that touches Web Storage (ESLint enforces it).
// Every access is wrapped in try/catch: storage can be disabled, full, or blocked in private mode.

function store(): Storage | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

export function readString(key: string): string | null {
  try {
    return store()?.getItem(key) ?? null;
  } catch {
    return null;
  }
}

export function writeString(key: string, value: string): boolean {
  try {
    const s = store();
    if (!s) return false;
    s.setItem(key, value);
    return true;
  } catch {
    return false;
  }
}

export function removeKey(key: string): void {
  try {
    store()?.removeItem(key);
  } catch {
    // Storage unavailable: nothing to remove.
  }
}

interface Envelope {
  v: number;
  data: unknown;
}

function isEnvelope(value: unknown): value is Envelope {
  return typeof value === 'object' && value !== null && 'v' in value && 'data' in value;
}

/**
 * Reads a schema-versioned JSON value. Returns null (and drops the entry) when the stored
 * version differs, the JSON is corrupt, or the payload fails validation.
 */
export function readVersioned<T>(key: string, version: number, validate: (data: unknown) => data is T): T | null {
  const raw = readString(key);
  if (raw === null) return null;
  try {
    const parsed: unknown = JSON.parse(raw);
    if (isEnvelope(parsed) && parsed.v === version && validate(parsed.data)) return parsed.data;
  } catch {
    // Corrupt JSON falls through to removal.
  }
  removeKey(key);
  return null;
}

export function writeVersioned(key: string, version: number, data: unknown): boolean {
  try {
    return writeString(key, JSON.stringify({ v: version, data } satisfies Envelope));
  } catch {
    return false;
  }
}

function sessionStore(): Storage | null {
  try {
    return window.sessionStorage;
  } catch {
    return null;
  }
}

/** sessionStorage read (per browser tab); null when missing or unavailable. */
export function readSessionString(key: string): string | null {
  try {
    return sessionStore()?.getItem(key) ?? null;
  } catch {
    return null;
  }
}

export function writeSessionString(key: string, value: string): boolean {
  try {
    const s = sessionStore();
    if (!s) return false;
    s.setItem(key, value);
    return true;
  } catch {
    return false;
  }
}
