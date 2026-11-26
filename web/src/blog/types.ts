// Shapes shared by the blog plugin (scripts/blogContent.ts, run by Node), the prerender script and the app.
// Type-only on purpose: Node loads this file through its built-in TypeScript support, so it has no runtime code.

export type BlogLanguage = 'bg' | 'en' | 'fi';

export interface BlogFaq {
  q: string;
  a: string;
}

/** The article's call to action: the inline card, the end card and the mobile bar. */
export interface BlogCta {
  feature: string;
  label: string;
  /** Path into the app (/en/fridge) or a public page. Rewritten before launch, see src/blog/ctaHref.ts. */
  href: string;
}

/** A hero image that exists on disk (public/images/blog/...), with its real pixel size. */
export interface BlogImage {
  src: string;
  width: number;
  height: number;
}

export interface BlogHeading {
  id: string;
  text: string;
}

/** What the lists, the cards and the links need. Never includes the body. */
export interface BlogPostMeta {
  /** Links the language versions of one article (hreflang). */
  id: string;
  lang: BlogLanguage;
  /** The file name without .md: the last URL segment. Each language has its own. */
  slug: string;
  title: string;
  seoTitle: string;
  description: string;
  /** ISO date (YYYY-MM-DD). */
  date: string;
  updated: string;
  author: string;
  /** Null while the image file does not exist yet (a draft then shows the placeholder photo, never in og:image). */
  image: BlogImage | null;
  imageAlt: string;
  /** Social-share image (1200x630) from the optional `ogImage` field; null when the article has none (og:image falls back to the hero, then the site default). */
  ogImage: string | null;
  tags: string[];
  features: string[];
  /** A main (pillar) article. */
  pillar: boolean;
  /** The id of the main article this one belongs to, or null (a main article and loose articles have none). */
  pillarId: string | null;
  readMinutes: number;
  draft: boolean;
  /** Owner exception (E3-BG): the recipe cards may link recipes that are not indexable (nofollow, no photo, no schema). */
  allowNonIndexableRecipes: boolean;
}

/** One element of the compiled article body (see scripts/blogMarkdown.ts): a tag, its props and its children (text or elements). */
export interface BlogElement {
  t: string;
  p?: Record<string, string | number | boolean | Record<string, string>>;
  c?: BlogNode[];
}
export type BlogNode = string | BlogElement;

/** Everything of an article except the body. The body is Markdown in the file (BlogPostSource) and a compiled tree in the browser (BlogPostData). */
export interface BlogPostParts extends BlogPostMeta {
  takeaways: string[];
  faq: BlogFaq[];
  /** Recipe slugs for the cards. */
  recipes: string[];
  cta: BlogCta;
  headings: BlogHeading[];
}

/** An article as the browser gets it: the Markdown is compiled to a plain tree at build time, so no Markdown library ships to the client. */
export interface BlogPostData extends BlogPostParts {
  tree: BlogNode[];
}

/** An article as the build tools read it from the .md file. */
export interface BlogPostSource extends BlogPostParts {
  /** Markdown, rendered as plain markdown without raw HTML. */
  body: string;
}

export interface BlogAuthor {
  type: 'Person' | 'Organization';
  name: string;
  role: Record<BlogLanguage, string>;
  bio: Record<BlogLanguage, string>;
  /** Site path without the language prefix, e.g. /about. */
  href?: string;
}
