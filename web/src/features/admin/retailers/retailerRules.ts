// Client mirror of the server's retailer rules (RetailerUrlRules), for inline validation. The server stays the authority.

const PLACEHOLDER = '{q}';
/** Replaces {q} while the template is parsed (braces would be percent-encoded by the URL parser). */
const MARKER = 'ffqplaceholder';

export const CODE_PATTERN = /^[A-Za-z0-9]+(-[A-Za-z0-9]+)*$/;
export const MAX_CODE_LENGTH = 40;
export const MAX_NAME_LENGTH = 80;
export const MAX_SORT_ORDER = 10_000;
export const MAX_URL_LENGTH = 300;

export type HomeUrlError = 'required' | 'invalid' | 'notHttps' | 'credentials' | 'fragment';
export type TemplateError = HomeUrlError | 'otherHost' | 'placeholder';

function parse(value: string): URL | null {
  try {
    return new URL(value);
  } catch {
    return null;
  }
}

/** An absolute https URL, without credentials or fragment. */
export function homeUrlError(value: string): HomeUrlError | null {
  const text = value.trim();
  if (text === '') return 'required';
  const url = parse(text);
  if (url === null) return 'invalid';
  if (url.protocol !== 'https:') return 'notHttps';
  if (url.username !== '' || url.password !== '') return 'credentials';
  if (text.includes('#')) return 'fragment';
  return null;
}

/**
 * A search or product template: https on the same host as the home URL, exactly one {q} (in the query or the last path
 * segment), no credentials, no fragment. Returns null when it is fine; an empty optional template is the caller's business.
 */
export function templateError(template: string, homeUrl: string): TemplateError | null {
  const text = template.trim();
  if (text === '') return 'required';
  if (text.split(PLACEHOLDER).length !== 2) return 'placeholder';
  const probe = parse(text.replace(PLACEHOLDER, MARKER));
  if (probe === null) return 'invalid';
  if (probe.protocol !== 'https:') return 'notHttps';
  if (probe.username !== '' || probe.password !== '') return 'credentials';
  if (text.includes('#')) return 'fragment';
  const home = parse(homeUrl.trim());
  if (home !== null && home.host !== probe.host) return 'otherHost';
  const lastSegment = probe.pathname.split('/').pop() ?? '';
  if (!probe.search.toLowerCase().includes(MARKER) && !lastSegment.toLowerCase().includes(MARKER)) return 'placeholder';
  return null;
}

/** A sample link for the "Test link" button: the term, URL-encoded, in place of {q}. Null unless it passes the rules. */
export function sampleLink(template: string, homeUrl: string, term: string): string | null {
  if (templateError(template, homeUrl) !== null) return null;
  return template.trim().replace(PLACEHOLDER, encodeURIComponent(term));
}
