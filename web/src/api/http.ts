// Orval custom mutator: the ONLY module in the app that calls fetch (ESLint enforces it).
// Every generated endpoint function goes through apiFetch.
import { currentLanguage } from '../i18n/i18n';
import { getAccessToken, hasSessionHint, setAccessToken } from './authToken';
import { ApiError, toProblemDetails } from './problem';

/** Empty in development (the Vite proxy forwards /api); the API origin in deployed builds. */
const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/+$/, '');

export const REFRESH_PATH = '/api/v1/auth/refresh';

/** Error type Orval uses for every generated hook (`TError`). */
export type ErrorType<TProblem> = ApiError<TProblem>;
/** Request body type Orval uses for generated mutations. */
export type BodyType<TBody> = TBody;

function resolveUrl(url: string): string {
  return /^https?:\/\//i.test(url) ? url : `${API_BASE_URL}${url}`;
}

function buildHeaders(init: HeadersInit | undefined, withToken: boolean): Headers {
  const headers = new Headers(init);
  if (!headers.has('Accept')) headers.set('Accept', 'application/json, application/problem+json');
  headers.set('Accept-Language', currentLanguage());
  const token = withToken ? getAccessToken() : null;
  if (token) headers.set('Authorization', `Bearer ${token}`);
  else headers.delete('Authorization');
  return headers;
}

function isAbort(error: unknown): boolean {
  return error instanceof DOMException && error.name === 'AbortError';
}

async function send(url: string, options: RequestInit): Promise<Response> {
  try {
    return await fetch(resolveUrl(url), {
      ...options,
      headers: buildHeaders(options.headers, true),
      credentials: 'include',
    });
  } catch (error) {
    if (isAbort(error)) throw error; // TanStack Query handles cancellation itself
    throw new ApiError(0, { status: 0, title: 'Network error' }, 'Network error');
  }
}

function parseRetryAfter(response: Response): number | null {
  const header = response.headers.get('Retry-After');
  if (!header) return null;
  const seconds = Number(header);
  if (Number.isFinite(seconds)) return Math.max(0, seconds);
  const date = Date.parse(header);
  return Number.isNaN(date) ? null : Math.max(0, Math.round((date - Date.now()) / 1000));
}

async function readJson(response: Response): Promise<unknown> {
  const type = response.headers.get('Content-Type') ?? '';
  if (!type.includes('json')) return undefined;
  try {
    return (await response.json()) as unknown;
  } catch {
    return undefined;
  }
}

async function toApiError(response: Response): Promise<ApiError> {
  const problem = toProblemDetails(await readJson(response), response.status);
  const message = problem.title ?? `HTTP ${response.status}`;
  return new ApiError(response.status, problem, message, parseRetryAfter(response));
}

async function parseBody<T>(response: Response): Promise<T> {
  if (response.status === 204 || response.status === 205 || response.headers.get('Content-Length') === '0') {
    return undefined as T;
  }
  const type = response.headers.get('Content-Type') ?? '';
  if (type.includes('json')) return (await response.json()) as T;
  return (await response.text()) as T;
}

let refreshInFlight: Promise<string | null> | null = null;

function readAccessToken(body: unknown): string | null {
  if (typeof body !== 'object' || body === null) return null;
  const token = (body as Record<string, unknown>).accessToken;
  return typeof token === 'string' && token.length > 0 ? token : null;
}

/**
 * Exchanges the HttpOnly refresh cookie for a new access token. Concurrent callers share one
 * request. Resolves to null (and clears the session) when the refresh is rejected.
 */
export function refreshAccessToken(): Promise<string | null> {
  refreshInFlight ??= (async () => {
    try {
      const response = await fetch(resolveUrl(REFRESH_PATH), {
        method: 'POST',
        headers: buildHeaders(undefined, false),
        credentials: 'include',
      });
      const token = response.ok ? readAccessToken(await readJson(response)) : null;
      setAccessToken(token);
      return token;
    } catch {
      return null; // network failure: keep the current state, the caller sees the original error
    } finally {
      refreshInFlight = null;
    }
  })();
  return refreshInFlight;
}

/** Silent refresh on app start, only when this browser previously had a session. */
export async function bootstrapSession(): Promise<void> {
  if (getAccessToken() !== null || !hasSessionHint()) return;
  await refreshAccessToken();
}

/**
 * Orval mutator. Adds the base URL, Accept-Language, bearer token and cookies; on a 401 it
 * refreshes once and retries once; non-2xx responses throw ApiError with parsed Problem Details.
 */
export async function apiFetch<T>(url: string, options: RequestInit = {}): Promise<T> {
  let response = await send(url, options);

  if (response.status === 401 && !url.startsWith(REFRESH_PATH)) {
    const token = await refreshAccessToken();
    if (token !== null) response = await send(url, options);
  }

  if (!response.ok) throw await toApiError(response);
  return parseBody<T>(response);
}
