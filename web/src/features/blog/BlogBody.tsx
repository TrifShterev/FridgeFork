import { createContext, createElement, useContext, type ReactNode } from 'react';
import { Link } from 'react-router';
import { resolveBlogHref } from '../../blog/ctaHref';
import type { BlogCta, BlogElement, BlogNode } from '../../blog/types';
import type { Language } from '../../i18n/languages';
import { BlogFeatureCard } from './BlogFeatureCard';
import styles from './BlogBody.module.css';

interface BodyContextValue {
  lang: Language;
  cta: BlogCta;
  /** E3-BG: links to recipes get rel="nofollow" (the recipe pages are not indexable). */
  nofollowRecipes: boolean;
}

const BodyContext = createContext<BodyContextValue | null>(null);

function useBody(): BodyContextValue {
  const value = useContext(BodyContext);
  if (value === null) throw new Error('Blog body components must render inside BlogBody.');
  return value;
}

/** Void elements take no children. */
const VOID_TAGS = new Set(['br', 'hr', 'input']);

type Props = NonNullable<BlogElement['p']>;

function stringProp(props: Props | undefined, name: string): string | undefined {
  const value = props?.[name];
  return typeof value === 'string' ? value : undefined;
}

/** Links: internal paths go through the router (and the pre-launch rewrite), https links are plain anchors, anything else is text. */
function BodyLink({ href, title, children }: { href: string | undefined; title: string | undefined; children: ReactNode }) {
  const { lang, nofollowRecipes } = useBody();
  if (href === undefined || href === '') return children;
  if (href.startsWith('#') || /^mailto:/i.test(href)) {
    return (
      <a href={href} title={title}>
        {children}
      </a>
    );
  }
  if (/^https?:\/\//i.test(href)) {
    return (
      <a href={href} title={title} rel="noopener noreferrer">
        {children}
      </a>
    );
  }
  if (href.startsWith('/') && !href.startsWith('//')) {
    const to = resolveBlogHref(href, lang);
    const nofollow = nofollowRecipes && /\/recipes\/[^/?#]+/.test(to);
    return (
      <Link to={to} title={title} {...(nofollow ? { rel: 'nofollow' } : {})}>
        {children}
      </Link>
    );
  }
  return children;
}

/** A paragraph that holds only the call-to-action link becomes the inline feature card. */
function BodyParagraph({ node, children }: { node: BlogElement; children: ReactNode }) {
  const { lang, cta } = useBody();
  const only = node.c?.length === 1 ? node.c[0] : undefined;
  if (typeof only === 'object' && only.t === 'a' && only.p?.href === cta.href) {
    return <BlogFeatureCard cta={cta} lang={lang} variant="inline" />;
  }
  if (typeof only === 'object' && only.t === 'img') return <figure data-cy="blog-figure">{children}</figure>;
  return <p>{children}</p>;
}

function renderChildren(nodes: BlogNode[] | undefined): ReactNode[] {
  return (nodes ?? []).map((node, index) => renderNode(node, index));
}

function renderNode(node: BlogNode, key: number): ReactNode {
  if (typeof node === 'string') return node;
  const children = renderChildren(node.c);
  switch (node.t) {
    case 'a':
      return (
        <BodyLink key={key} href={stringProp(node.p, 'href')} title={stringProp(node.p, 'title')}>
          {children}
        </BodyLink>
      );
    case 'p':
      return (
        <BodyParagraph key={key} node={node}>
          {children}
        </BodyParagraph>
      );
    // A level-1 heading in the body would be a second H1: it becomes an H2.
    case 'h1':
      return <h2 key={key}>{children}</h2>;
    // Only local /images/blog/ images with a known size get here (checked by scripts/blogMarkdown.ts).
    case 'img':
      return <img key={key} src={stringProp(node.p, 'src')} alt={stringProp(node.p, 'alt') ?? ''} width={Number(node.p?.width)} height={Number(node.p?.height)} loading="lazy" decoding="async" />;
    default:
      return VOID_TAGS.has(node.t) ? createElement(node.t, { ...node.p, key }) : createElement(node.t, { ...node.p, key }, ...children);
  }
}

export interface BlogBodyProps {
  /** The article body, compiled from Markdown at build time (scripts/blogMarkdown.ts). */
  tree: BlogNode[];
  lang: Language;
  cta: BlogCta;
  nofollowRecipes: boolean;
}

/**
 * The article text. The Markdown is compiled when the site is built (raw HTML is dropped there), so nothing is injected as
 * markup and no Markdown library ships to the browser; the link and image rules above decide what may render.
 * Safe for the server and the browser.
 */
export function BlogBody({ tree, lang, cta, nofollowRecipes }: BlogBodyProps) {
  return (
    <BodyContext value={{ lang, cta, nofollowRecipes }}>
      <div className={styles.body} data-cy="blog-body">
        {renderChildren(tree)}
      </div>
    </BodyContext>
  );
}
