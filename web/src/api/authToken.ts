import { useSyncExternalStore } from 'react';
import { readString, removeKey, writeString } from '../lib/storage';

// The access token lives in memory only (never in Web Storage). The refresh token is an
// HttpOnly cookie the browser sends to /api/v1/auth/refresh.
let accessToken: string | null = null;
const listeners = new Set<() => void>();

// A non-secret hint that this browser had a session, so a silent refresh on start is worth
// trying. Guests never trigger a refresh call.
const SESSION_HINT_KEY = 'ff.session-hint.v1';

export function getAccessToken(): string | null {
  return accessToken;
}

export function setAccessToken(token: string | null): void {
  if (token === accessToken) return;
  accessToken = token;
  if (token) writeString(SESSION_HINT_KEY, '1');
  else removeKey(SESSION_HINT_KEY);
  for (const listener of listeners) listener();
}

export function hasSessionHint(): boolean {
  return readString(SESSION_HINT_KEY) === '1';
}

export function subscribeAccessToken(listener: () => void): () => void {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

function getIsSignedIn(): boolean {
  return accessToken !== null;
}

/** True while an access token is held in memory. */
export function useIsSignedIn(): boolean {
  return useSyncExternalStore(subscribeAccessToken, getIsSignedIn, getIsSignedIn);
}
