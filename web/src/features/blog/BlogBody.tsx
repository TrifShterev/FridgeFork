import { createContext, useContext, type ComponentProps } from 'react';
import Markdown, { type Components, type ExtraProps } from 'react-markdown';
import { Link } from 'react-router';
import remarkGfm from 'remark-gfm';
import { createIdAllocator, slugifyHeading } from '../../blog/headings';
import { resolveBlogHref } from '../../blog/ctaHref';
import type { BlogCta } from '../../blog/types';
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

/** Structural hast node: only what the heading plugin reads. */
interface HastNode {
  type: string;
  tagName?: string;
  value?: string;
  properties?: Record<string, unknown>;
  children?: HastNode[];
}

function textOf(node: HastNode): string {
  if (node.type === 'text') return node.value ?? '';
  return (node.children ?? []).map(textOf).join('');
}

/** Gives every `<h2>` the id the contents list links to (same slug rules as `extractHeadings`). */
function rehypeHeadingIds() {
  return (tree: HastNode): void => {
    const allocate = createIdAllocator();
    const visit = (node: HastNode): void => {
      if (node.type === 'element' && node.tagName === 'h2') {
        const text = textOf(node).trim();
        if (text !== '') node.properties = { ...node.properties, id: allocate(slugifyHeading(text)) };
      }
      node.children?.forEach(visit);
    };
    visit(tree);
  };
}

const REHYPE_PLUGINS = [rehypeHeadingIds];
const REMARK_PLUGINS = [remarkGfm];

type AnchorProps = ComponentProps<'a'> & ExtraProps;

/** Links: internal paths go through the router (and the pre-launch rewrite), https links are plain anchors, anything else is text. */
function BodyLink({ href, children, title }: AnchorProps) {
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
function BodyParagraph({ node, children }: ComponentProps<'p'> & ExtraProps) {
  const { lang, cta } = useBody();
  const only = node?.children.length === 1 ? node.children[0] : undefined;
  if (only?.type === 'element' && only.tagName === 'a' && only.properties.href === cta.href) {
    return <BlogFeatureCard cta={cta} lang={lang} variant="inline" />;
  }
  return <p>{children}</p>;
}

/** A level-1 heading in the body would be a second H1: it becomes an H2. */
function BodyH1({ children }: ComponentProps<'h1'> & ExtraProps) {
  return <h2>{children}</h2>;
}

/** Body images are not supported (the hero comes from the front-matter, where its size is known). */
function BodyImage() {
  return null;
}

const COMPONENTS: Components = { a: BodyLink, p: BodyParagraph, h1: BodyH1, img: BodyImage };

export interface BlogBodyProps {
  body: string;
  lang: Language;
  cta: BlogCta;
  nofollowRecipes: boolean;
}

/**
 * The article text. Markdown only: `skipHtml` drops any raw HTML, nothing is injected as markup, and the link and image
 * components above decide what may render. Safe for the server and the browser.
 */
export function BlogBody({ body, lang, cta, nofollowRecipes }: BlogBodyProps) {
  return (
    <BodyContext value={{ lang, cta, nofollowRecipes }}>
      <div className={styles.body} data-cy="blog-body">
        <Markdown skipHtml remarkPlugins={REMARK_PLUGINS} rehypePlugins={REHYPE_PLUGINS} components={COMPONENTS}>
          {body}
        </Markdown>
      </div>
    </BodyContext>
  );
}
