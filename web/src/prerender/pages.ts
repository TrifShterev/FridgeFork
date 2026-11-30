import { LANGUAGES, type Language } from '../i18n/languages';

export interface PrerenderPage {
  /** Route path without the language prefix: '' is the landing page. */
  path: string;
  /** Source modules of the page's lazy chunks (keys of the client build manifest), for their CSS and a modulepreload. */
  modules: readonly string[];
}

/** The public pages written to disk at build time, in every language. Their layouts come from the route table. */
export const PRERENDER_PAGES: readonly PrerenderPage[] = [
  { path: '', modules: ['src/features/home/HomeRoute.tsx', 'src/features/landing/LandingPage.tsx'] },
  { path: '/about', modules: ['src/features/about/AboutPage.tsx'] },
  { path: '/contact', modules: ['src/features/contact/ContactPage.tsx'] },
  { path: '/pro', modules: ['src/features/pro/ProPage.tsx'] },
  { path: '/diets', modules: ['src/features/diets/DietsPage.tsx'] },
  { path: '/terms', modules: ['src/features/legal/TermsPage.tsx'] },
  { path: '/privacy', modules: ['src/features/legal/PrivacyPage.tsx'] },
  { path: '/withdraw', modules: ['src/features/billing/WithdrawPage.tsx'] },
  { path: '/snap-my-fridge', modules: ['src/features/landing/SnapLandingPage.tsx'] },
];

/** `404.html` is one file for every unknown URL, so it is rendered in the default language. */
export const NOT_FOUND_URL = '/bg/page-not-found';

/** The URL the router sees for a page. */
export function pageUrl(language: Language, path: string): string {
  return `/${language}${path}`;
}

/** File name inside `dist`, relative: `bg.html`, `en/about.html` (no trailing slash URLs, no index.html in folders). */
export function pageFile(language: Language, path: string): string {
  return `${language}${path}.html`;
}

export const PAGE_LANGUAGES: readonly Language[] = LANGUAGES;

/** Source modules of the blog page chunks (keys of the client build manifest), for their CSS and a modulepreload. */
export const BLOG_INDEX_MODULES: readonly string[] = ['src/features/blog/BlogIndexPage.tsx'];
export const BLOG_POST_MODULES: readonly string[] = ['src/features/blog/BlogPostPage.tsx'];
