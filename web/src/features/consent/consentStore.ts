import { readVersioned, removeKey, writeVersioned } from '../../lib/storage';

/**
 * The cookie and analytics choice. One small external store, so every component (the banner, the footer link, and the
 * analytics loader that arrives later) reads the same value. Nothing here touches the browser while rendering on a server.
 */
export type ConsentStatus = 'unset' | 'granted' | 'denied';

/** Bump when the wording or the purposes change: an older stored choice then counts as unset and the banner asks again. */
export const CONSENT_VERSION = 1;
const STORAGE_KEY = 'ff.consent';

type Stored = 'granted' | 'denied';

function isStored(data: unknown): data is Stored {
  return data === 'granted' || data === 'denied';
}

export interface ConsentState {
  status: ConsentStatus;
  /** The banner is open (unset choice, or reopened from the footer). */
  open: boolean;
  hydrated: boolean;
}

const SERVER_STATE: ConsentState = { status: 'unset', open: false, hydrated: false };
let state: ConsentState = SERVER_STATE;
const listeners = new Set<() => void>();

function emit(next: ConsentState): void {
  state = next;
  listeners.forEach((listener) => {
    listener();
  });
}

function read(): ConsentStatus {
  return readVersioned(STORAGE_KEY, CONSENT_VERSION, isStored) ?? 'unset';
}

/** Storage can be blocked (private mode, quota): the choice then lasts until the page closes. */
function write(status: Stored | null): void {
  if (status === null) removeKey(STORAGE_KEY);
  else writeVersioned(STORAGE_KEY, CONSENT_VERSION, status);
}

/** Reads the stored choice once, on the client, after the first render. */
export function hydrateConsent(): void {
  if (state.hydrated) return;
  const status = read();
  emit({ status, open: status === 'unset', hydrated: true });
}

export function subscribeConsent(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export const getConsentState = (): ConsentState => state;
export const getServerConsentState = (): ConsentState => SERVER_STATE;

export function setConsent(status: 'granted' | 'denied'): void {
  write(status);
  emit({ status, open: false, hydrated: true });
}

/** Forget the choice and ask again. */
export function resetConsent(): void {
  write(null);
  emit({ status: 'unset', open: true, hydrated: true });
}

/** Opens the banner without touching the stored choice (the footer "Cookie settings" link). */
export function openConsent(): void {
  emit({ ...state, open: true, hydrated: true });
}

export function closeConsent(): void {
  emit({ ...state, open: false });
}

/** Non-React read, for an analytics loader. */
export function getConsentStatus(): ConsentStatus {
  return state.status;
}
