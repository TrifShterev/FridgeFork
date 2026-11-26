/**
 * Google Analytics 4 behind consent (Consent Mode v2).
 *
 * - Off unless `VITE_GA_MEASUREMENT_ID` is set at build time: in dev, E2E and staging every function here is a no-op.
 * - `gtag.js` is requested only after the visitor grants consent, never on the critical path, never from prerendered HTML.
 * - The four consent signals start as denied. Granting sets `analytics_storage` only; the `ad_*` signals stay denied (no ads).
 * - Revoking denies again, stops sending and deletes the `_ga*` cookies.
 * - Only low-cardinality, non-personal parameters are sent, and URLs lose their query string except `page` and `lang`.
 *
 * The `gtag` bootstrap lives here, in the bundle, so the CSP needs no `'unsafe-inline'`.
 */
import { getConsentStatus, subscribeConsent } from '../features/consent/consentStore';

const RAW_ID = (import.meta.env.VITE_GA_MEASUREMENT_ID ?? '').trim();
/** The measurement id, or an empty string when analytics is off (unset or not a GA4 id). */
export const GA_MEASUREMENT_ID: string = /^G-[A-Z0-9]{4,}$/.test(RAW_ID) ? RAW_ID : '';
export const GA_ENABLED: boolean = GA_MEASUREMENT_ID !== '';

const SCRIPT_ORIGIN = 'https://www.googletagmanager.com';
/** Query parameters that may reach Google. Everything else (a search `q`, tokens, tickets) is dropped. */
const KEPT_PARAMS: readonly string[] = ['page', 'lang'];
/** Pages that carry nothing worth counting or that hold one-time tokens: never reported. */
const UNTRACKED_PATH = /^\/(?:bg|en|fi)\/(?:admin|company|auth\/external|reset-password|confirm-email)(?:\/|$)/;
const ID_SEGMENT = /^(?:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|\d+)$/i;

export type AnalyticsValue = string | number | boolean;
export type AnalyticsParams = Readonly<Record<string, AnalyticsValue>>;

declare global {
  interface Window {
    // The queue gtag.js reads. It must hold `arguments` objects, not arrays, so the element type stays open.
    dataLayer?: unknown[];
    [key: `ga-disable-${string}`]: boolean | undefined;
  }
}

let started = false;
let configured = false;
let active = false;
let scriptRequested = false;
/** Re-sends the current page once consent arrives late (the visitor accepted on this page). */
let lastPageView: (() => void) | undefined;

// The parameters are read through `arguments` below (the shape gtag.js needs), so the named rest is only for the signature.
// eslint-disable-next-line @typescript-eslint/no-unused-vars
function gtag(..._args: unknown[]): void {
  window.dataLayer ??= [];
  // gtag.js only understands the `arguments` object, not an array: this is Google's documented bootstrap.
  // eslint-disable-next-line prefer-rest-params
  window.dataLayer.push(arguments);
}

/** Path with ids masked, and `null` for pages that are never reported. */
export function sanitizePath(pathname: string): string | null {
  if (UNTRACKED_PATH.test(pathname)) return null;
  return pathname
    .split('/')
    .map((segment) => (ID_SEGMENT.test(segment) ? ':id' : segment))
    .join('/');
}

/** `origin + path`, plus only the `page` and `lang` parameters. Never a `q`, a token or a ticket. */
export function sanitizeUrl(origin: string, pathname: string, search: string): string | null {
  const path = sanitizePath(pathname);
  if (path === null) return null;
  const incoming = new URLSearchParams(search);
  const kept = new URLSearchParams();
  for (const name of KEPT_PARAMS) {
    const value = incoming.get(name);
    if (value !== null && /^[\w-]{1,16}$/.test(value)) kept.set(name, value);
  }
  const query = kept.toString();
  return `${origin}${path}${query === '' ? '' : `?${query}`}`;
}

function expireCookies(): void {
  const names = document.cookie
    .split(';')
    .map((part) => part.split('=')[0]?.trim() ?? '')
    .filter((name) => name.startsWith('_ga') || name.startsWith('_gid') || name.startsWith('_gat'));
  if (names.length === 0) return;
  const labels = window.location.hostname.split('.');
  const domains = new Set<string>(['']);
  // The host and every parent domain that is not a bare top-level domain (GA writes to the registrable domain).
  for (let i = 0; i < labels.length - 1; i += 1) {
    const domain = labels.slice(i).join('.');
    domains.add(domain);
    domains.add(`.${domain}`);
  }
  for (const name of names) {
    for (const domain of domains) {
      document.cookie = `${name}=; expires=Thu, 01 Jan 1970 00:00:00 GMT; max-age=0; path=/${domain === '' ? '' : `; domain=${domain}`}`;
    }
  }
}

function injectScript(): void {
  if (scriptRequested) return;
  scriptRequested = true;
  const load = () => {
    const script = document.createElement('script');
    script.async = true;
    script.src = `${SCRIPT_ORIGIN}/gtag/js?id=${encodeURIComponent(GA_MEASUREMENT_ID)}`;
    document.head.appendChild(script);
  };
  // After the page is interactive and the browser is idle: analytics never competes with the first paint.
  const defer = () => {
    // Safari has no requestIdleCallback: a timer does the same job there.
    const idle = (window as { requestIdleCallback?: (callback: () => void, options?: { timeout: number }) => number }).requestIdleCallback;
    if (typeof idle === 'function') idle.call(window, load, { timeout: 4000 });
    else window.setTimeout(load, 1500);
  };
  if (document.readyState === 'complete') defer();
  else window.addEventListener('load', defer, { once: true });
}

function enable(): void {
  window[`ga-disable-${GA_MEASUREMENT_ID}`] = false;
  gtag('consent', 'update', { analytics_storage: 'granted' });
  if (!configured) {
    configured = true;
    gtag('js', new Date());
    gtag('config', GA_MEASUREMENT_ID, {
      // Page views are sent by hand on every route change, with a cleaned URL.
      send_page_view: false,
      anonymize_ip: true,
      allow_google_signals: false,
      allow_ad_personalization_signals: false,
      ads_data_redaction: true,
      url_passthrough: false,
    });
  }
  active = true;
  injectScript();
}

function disable(): void {
  active = false;
  window[`ga-disable-${GA_MEASUREMENT_ID}`] = true;
  gtag('consent', 'update', { analytics_storage: 'denied' });
  expireCookies();
}

/** Re-applies the stored choice whenever it changes. */
function sync(): void {
  const granted = getConsentStatus() === 'granted';
  if (granted && !active) {
    enable();
    lastPageView?.();
  } else if (!granted && active) {
    disable();
  }
}

/**
 * Sets the consent defaults (all denied) and starts following the consent choice. Safe to call more than once.
 * Nothing is requested from Google until the visitor accepts.
 */
export function startAnalytics(): void {
  if (!GA_ENABLED || started || typeof window === 'undefined') return;
  started = true;
  window.dataLayer ??= [];
  gtag('consent', 'default', {
    ad_storage: 'denied',
    ad_user_data: 'denied',
    ad_personalization: 'denied',
    analytics_storage: 'denied',
  });
  subscribeConsent(sync);
  sync();
}

/** Sends one event, only while consent is granted. Parameters must be non-personal and low-cardinality. */
export function trackEvent(name: string, params: AnalyticsParams = {}): void {
  if (!GA_ENABLED || !active) return;
  gtag('event', name, params);
}

/** A manual `page_view` for the current location (automatic page views are off). Remembered so a late accept still counts the page. */
export function trackPageView(lang: string): void {
  if (!GA_ENABLED || typeof window === 'undefined') return;
  const { origin, pathname, search } = window.location;
  const send = () => {
    const location = sanitizeUrl(origin, pathname, search);
    if (location === null) return;
    gtag('event', 'page_view', {
      page_location: location,
      page_path: new URL(location).pathname,
      page_title: '',
      page_referrer: '',
      language: lang,
    });
  };
  lastPageView = send;
  if (active) send();
}
