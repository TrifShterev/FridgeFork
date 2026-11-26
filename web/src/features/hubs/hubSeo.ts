import type { i18n as I18n, ParseKeys, TFunction } from 'i18next';
import { Course } from '../../api/generated/model/course';
import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { cuisineName } from '../../lib/cuisine';

export type HubKind = 'cuisine' | 'course';

/** Recipes per hub page. */
export const HUB_PAGE_SIZE = 48;

/** Longest meta description we write (search engines cut at about 160 characters). */
const DESCRIPTION_MAX = 160;

const COURSES: readonly string[] = Object.values(Course);

/** A real course code (the route param is untrusted text). */
export function isHubCourse(code: string): code is Course {
  return COURSES.includes(code);
}

/** A cuisine code looks like `italian` or `centraleuropean`: lower-case letters and digits only. */
export function isHubCuisine(code: string): boolean {
  return /^[a-z0-9]{1,40}$/.test(code);
}

/** `?page=` as a whole number from 1, or null when it is anything else (such a URL is a 404, not a second copy of page 1). */
export function parseHubPage(raw: string | null): number | null {
  if (raw === null) return 1;
  return /^[1-9]\d{0,5}$/.test(raw) ? Number(raw) : null;
}

/** Route path without the language prefix, e.g. `/recipes/cuisine/italian`. Page 1 has no query; later pages get `?page=N`. */
export function hubRoutePath(kind: HubKind, code: string, page: number): string {
  const base = `/recipes/${kind}/${encodeURIComponent(code)}`;
  return page > 1 ? `${base}?page=${page}` : base;
}

/** Link target of one hub page in the app (a real `<a href>`). */
export function hubHref(lang: Language, kind: HubKind, code: string, page: number): string {
  const base = kind === 'cuisine' ? paths.cuisineHub(lang, code) : paths.courseHub(lang, code);
  return page > 1 ? `${base}?page=${page}` : base;
}

/** Page numbers to list: first, last, and the current page with one neighbour each side; a `null` page is a gap ("…"). */
export function pageWindow(page: number, totalPages: number): { key: string; page: number | null }[] {
  const wanted = new Set<number>([1, totalPages, page - 1, page, page + 1]);
  const numbers = [...wanted].filter((n) => n >= 1 && n <= totalPages).sort((a, b) => a - b);
  const out: { key: string; page: number | null }[] = [];
  numbers.forEach((n, index) => {
    const before = numbers[index - 1];
    if (before !== undefined && n - before > 1) out.push({ key: `gap-${n}`, page: null });
    out.push({ key: `page-${n}`, page: n });
  });
  return out;
}

/** The short name of the hub subject ("Italian", "Main"), for chips and the breadcrumb. */
export function hubShortName(t: TFunction, i18n: I18n, kind: HubKind, code: string): string {
  return kind === 'cuisine' ? cuisineName(i18n, t, code) : t(`course.${code}` as ParseKeys);
}

export interface HubTexts {
  /** The H1 ("Italian recipes", "Main courses"). */
  title: string;
  /** One or two plain sentences under the H1. */
  intro: string;
  name: string;
}

/** The localized H1 and intro of a hub. A cuisine without its own text falls back to a generic line, never to nothing. */
export function hubTexts(t: TFunction, i18n: I18n, kind: HubKind, code: string): HubTexts {
  const name = hubShortName(t, i18n, kind, code);
  const titleKey = `hub.${kind}.title.${code}`;
  const introKey = `hub.${kind}.intro.${code}`;
  return {
    name,
    title: i18n.exists(titleKey) ? t(titleKey as ParseKeys) : t(`hub.${kind}.titleGeneric`, { name }),
    intro: i18n.exists(introKey) ? t(introKey as ParseKeys) : t(`hub.${kind}.introGeneric`, { name }),
  };
}

/**
 * The meta description: the core sentence plus the combination of extra sentences (kept in order) that comes closest to
 * 160 characters without going over. Names and counts differ in length, so the extras make up the difference and every
 * hub lands near the same size.
 */
export function fitDescription(core: string, extras: readonly string[]): string {
  let best = core;
  for (let mask = 1; mask < 1 << extras.length; mask += 1) {
    const text = [core, ...extras.filter((_, index) => (mask & (1 << index)) !== 0)].join(' ');
    if (text.length <= DESCRIPTION_MAX && text.length > best.length) best = text;
  }
  return best.length <= DESCRIPTION_MAX ? best : `${best.slice(0, DESCRIPTION_MAX - 1).trimEnd()}…`;
}

export function hubDescription(t: TFunction, kind: HubKind, name: string, title: string, count: number): string {
  const values = { name, title, count };
  return fitDescription(t(`seo.hub.${kind}.description`, values), [
    t('seo.hub.extra1', values),
    t('seo.hub.extra2', values),
    t('seo.hub.extra3', values),
    t('seo.hub.extra4', values),
    t('seo.hub.extra5', values),
  ]);
}

/** Page title (without the brand): the H1, plus the page number from page 2 on so every page has its own title. */
export function hubPageTitle(t: TFunction, title: string, page: number): string {
  return page > 1 ? t('seo.hub.pageTitle', { title, page }) : title;
}
