import { useLayoutEffect } from 'react';
import { claimTitle } from './fallbackTitle';
import { buildPageMeta, type PageMetaInput } from './meta';

export type SeoHeadProps = PageMetaInput;

/** Takes the document title away from the route fallback while a page renders its own `<title>`. */
function useOwnTitle(ownsDescription = false): void {
  useLayoutEffect(() => claimTitle(ownsDescription), [ownsDescription]);
}

/**
 * Per-page head tags through React 19 native hoisting: `<title>`, `<meta>` and `<link>` rendered anywhere in the tree
 * are moved into `<head>`. Works with client rendering and server rendering; touches no browser globals.
 */
export function SeoHead(props: SeoHeadProps) {
  useOwnTitle(true);
  const meta = buildPageMeta(props);
  return (
    <>
      <title>{meta.title}</title>
      <meta name="description" content={meta.description} />
      <meta name="robots" content={meta.robots} />
      <link rel="canonical" href={meta.canonical} />
      {meta.alternates.map((alternate) => (
        <link key={alternate.hreflang} rel="alternate" hrefLang={alternate.hreflang} href={alternate.href} />
      ))}
      <meta property="og:type" content={meta.og.type} />
      <meta property="og:site_name" content={meta.og.siteName} />
      <meta property="og:title" content={meta.og.title} />
      <meta property="og:description" content={meta.og.description} />
      <meta property="og:url" content={meta.og.url} />
      <meta property="og:locale" content={meta.og.locale} />
      {meta.og.localeAlternates.map((locale) => (
        <meta key={locale} property="og:locale:alternate" content={locale} />
      ))}
      <meta property="og:image" content={meta.og.image} />
      {meta.og.imageAlt ? <meta property="og:image:alt" content={meta.og.imageAlt} /> : null}
      <meta name="twitter:card" content={meta.twitter.card} />
      <meta name="twitter:title" content={meta.twitter.title} />
      <meta name="twitter:description" content={meta.twitter.description} />
      <meta name="twitter:image" content={meta.twitter.image} />
    </>
  );
}

/** A page title without any robots tag (for pages whose route already carries the noindex handle). */
export function OwnTitle({ title }: { title: string }) {
  useOwnTitle();
  return <title>{title}</title>;
}

/** For private or empty pages: an optional title and `noindex,nofollow`, with no canonical or alternates. */
export function NoIndexHead({ title }: { title?: string }) {
  return (
    <>
      {title ? <OwnTitle title={title} /> : null}
      <meta name="robots" content="noindex,nofollow" />
    </>
  );
}
