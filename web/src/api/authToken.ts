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

// Admin sessions end after N idle minutes (30); users have no idle limit (null).
let idleTimeoutMinutes: number | null = null;
// True from start-up until the silent refresh settles, so route guards do not redirect too early.
let bootstrapping = hasSessionHint();

function notify(): void {
  for (const listener of listeners) listener();
}

export function setIdleTimeoutMinutes(minutes: number | null): void {
  if (minutes === idleTimeoutMinutes) return;
  idleTimeoutMinutes = minutes;
  notify();
}

export function finishBootstrap(): void {
  if (!bootstrapping) return;
  bootstrapping = false;
  notify();
}

/** Drops the in-memory session (token and idle limit). */
export function clearSession(): void {
  setIdleTimeoutMinutes(null);
  setAccessToken(null);
}

function getBootstrapping(): boolean {
  return bootstrapping;
}

function getIdleTimeout(): number | null {
  return idleTimeoutMinutes;
}

/** True while the start-up silent refresh is still running. */
export function useIsBootstrapping(): boolean {
  return useSyncExternalStore(subscribeAccessToken, getBootstrapping, getBootstrapping);
}

/** The signed-in session's idle timeout in minutes, or null. */
export function useIdleTimeoutMinutes(): number | null {
  return useSyncExternalStore(subscribeAccessToken, getIdleTimeout, getIdleTimeout);
}
