import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { DEFAULT_LANGUAGE, LANGUAGES } from '../i18n/languages';
import { useLanguage } from '../i18n/useLanguage';

export interface PageMeta {
  /** Page title without the brand; the brand is appended: "About · FridgeFork". */
  title: string;
  /** Plain-text meta description. */
  description: string;
  /** Route path without the language prefix, for example '/about'. */
  path: string;
}

function setLink(rel: 'canonical' | 'alternate', href: string, hreflang?: string): HTMLLinkElement {
  const link = document.createElement('link');
  link.rel = rel;
  link.href = href;
  if (hreflang) link.hreflang = hreflang;
  link.dataset.pageMeta = 'true';
  document.head.append(link);
  return link;
}

/**
 * Per-page SEO tags: title, meta description, canonical and hreflang alternates (bg, en, fi, x-default → bg).
 * It restores the previous values on unmount, so any page can use it.
 */
export function usePageMeta({ title, description, path }: PageMeta): void {
  const { t } = useTranslation();
  const lang = useLanguage();
  const appName = t('common.appName');

  useEffect(() => {
    const origin = window.location.origin;
    const urlFor = (language: string) => `${origin}/${language}${path}`;

    const previousTitle = document.title;
    const ownTitle = `${title} · ${appName}`;
    document.title = ownTitle;

    const existing = document.head.querySelector<HTMLMetaElement>('meta[name="description"]');
    const previousDescription = existing?.content;
    const meta = existing ?? document.createElement('meta');
    meta.name = 'description';
    meta.content = description;
    if (!existing) document.head.append(meta);

    const links = [
      setLink('canonical', urlFor(lang)),
      ...LANGUAGES.map((language) => setLink('alternate', urlFor(language), language)),
      setLink('alternate', urlFor(DEFAULT_LANGUAGE), 'x-default'),
    ];

    return () => {
      // Passive cleanups run after the route announcer's layout effect has set the next page's title: only restore our own.
      if (document.title === ownTitle) document.title = previousTitle;
      for (const link of links) link.remove();
      if (existing) {
        if (previousDescription !== undefined) existing.content = previousDescription;
      } else {
        meta.remove();
      }
    };
  }, [title, description, path, lang, appName]);
}
