// The blog content pipeline. Markdown files in content/blog/{lang}/{slug}.md become virtual modules:
//   virtual:blog            published article metadata + authors + a lazy loader for every article (drafts included)
//   virtual:blog/links      id -> language -> slug of the published articles (tiny; every screen can import it)
//   virtual:blog/teasers    the metadata of the few articles that cards outside the blog show (landing page, hubs)
//   virtual:blog/post/{lang}/{slug}   one article in full (front-matter, headings and the markdown body)
// The front-matter is validated at build time (see validatePost). `loadBlogContent` is also used by scripts/prerender.ts.
// Node runs this file with its built-in TypeScript support: explicit .ts imports, no TS-only runtime syntax.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import matter from 'gray-matter';
import type { Plugin, ViteDevServer } from 'vite';
import { BLOG_TEASER_IDS } from '../src/blog/articles.ts';
import { extractHeadings } from '../src/blog/headings.ts';
import { compileMarkdown } from './blogMarkdown.ts';
import type { BlogAuthor, BlogCta, BlogFaq, BlogImage, BlogLanguage, BlogPostSource, BlogPostMeta } from '../src/blog/types.ts';
import { LANGUAGES } from '../src/i18n/languages.ts';

export const SEO_TITLE_MAX = 60;
export const DESCRIPTION_MIN = 150;
export const DESCRIPTION_MAX = 160;
/** Words per minute for the reading time. */
const WORDS_PER_MINUTE = 200;

export interface BlogContent {
  /** Every article, drafts included, ordered by language, then newest first. */
  posts: BlogPostSource[];
  authors: Record<string, BlogAuthor>;
  /** Problems that stop the build. */
  errors: string[];
}

const VIRTUAL = 'virtual:blog';
const VIRTUAL_LINKS = 'virtual:blog/links';
const VIRTUAL_TEASERS = 'virtual:blog/teasers';
const VIRTUAL_POST = 'virtual:blog/post/';
const RESOLVED = '\0';

type Raw = Record<string, unknown>;

function isRecord(value: unknown): value is Raw {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function chars(text: string): number {
  return Array.from(text).length;
}

/** gray-matter reads `2026-12-01` as a Date (UTC midnight); strings stay as they are. Returns YYYY-MM-DD or null. */
function isoDate(value: unknown): string | null {
  const text = value instanceof Date ? value.toISOString().slice(0, 10) : typeof value === 'string' ? value.trim() : '';
  return /^\d{4}-\d{2}-\d{2}$/.test(text) && !Number.isNaN(Date.parse(text)) ? text : null;
}

function stringList(value: unknown): string[] | null {
  return Array.isArray(value) && value.every((entry) => typeof entry === 'string' && entry.trim() !== '') ? (value as string[]) : null;
}

/** Reads the pixel size from the header of a WebP, PNG or JPEG file. Other formats return null (the caller falls back). */
export function readImageSize(file: Buffer): { width: number; height: number } | null {
  if (file.length > 30 && file.toString('ascii', 0, 4) === 'RIFF' && file.toString('ascii', 8, 12) === 'WEBP') {
    const kind = file.toString('ascii', 12, 16);
    if (kind === 'VP8X') return { width: 1 + file.readUIntLE(24, 3), height: 1 + file.readUIntLE(27, 3) };
    if (kind === 'VP8L') {
      const bits = file.readUInt32LE(21);
      return { width: 1 + (bits & 0x3fff), height: 1 + ((bits >> 14) & 0x3fff) };
    }
    if (kind === 'VP8 ') return { width: file.readUInt16LE(26) & 0x3fff, height: file.readUInt16LE(28) & 0x3fff };
    return null;
  }
  if (file.length > 24 && file.toString('ascii', 1, 4) === 'PNG') return { width: file.readUInt32BE(16), height: file.readUInt32BE(20) };
  if (file.length > 4 && file[0] === 0xff && file[1] === 0xd8) {
    let offset = 2;
    while (offset + 9 < file.length) {
      if (file[offset] !== 0xff) return null;
      const marker = file[offset + 1] ?? 0;
      if (marker >= 0xc0 && marker <= 0xcf && marker !== 0xc4 && marker !== 0xc8 && marker !== 0xcc) {
        return { height: file.readUInt16BE(offset + 5), width: file.readUInt16BE(offset + 7) };
      }
      offset += 2 + file.readUInt16BE(offset + 2);
    }
  }
  return null;
}

/** Documented hero size, used when the file type is one the header reader does not know (AVIF). */
const DEFAULT_IMAGE_SIZE = { width: 1200, height: 630 };

function loadImage(root: string, src: string): BlogImage | null {
  if (!src.startsWith('/')) return null;
  const file = join(root, 'public', src);
  if (!existsSync(file)) return null;
  const size = readImageSize(readFileSync(file)) ?? DEFAULT_IMAGE_SIZE;
  return { src, ...size };
}

/** Pixel size of a file under public/ (body figures), or null when it is missing or unreadable. */
export function imageSizeOf(root: string, src: string): { width: number; height: number } | null {
  if (!src.startsWith('/') || src.includes('..')) return null;
  const file = join(root, 'public', src);
  return existsSync(file) ? readImageSize(readFileSync(file)) : null;
}

function wordCount(markdown: string): number {
  return markdown.split(/\s+/).filter((word) => /[\p{L}\p{N}]/u.test(word)).length;
}

function loadAuthors(dir: string, errors: string[]): Record<string, BlogAuthor> {
  const file = join(dir, 'authors.json');
  if (!existsSync(file)) {
    errors.push('content/blog/authors.json is missing');
    return {};
  }
  const parsed: unknown = JSON.parse(readFileSync(file, 'utf8'));
  if (!isRecord(parsed)) {
    errors.push('content/blog/authors.json must be an object keyed by author id');
    return {};
  }
  const authors: Record<string, BlogAuthor> = {};
  for (const [id, value] of Object.entries(parsed)) {
    if (!isRecord(value) || typeof value.name !== 'string' || !isRecord(value.role) || !isRecord(value.bio)) {
      errors.push(`authors.json "${id}": needs name, role and bio`);
      continue;
    }
    for (const lang of LANGUAGES) {
      if (typeof value.role[lang] !== 'string' || typeof value.bio[lang] !== 'string') errors.push(`authors.json "${id}": role and bio need "${lang}"`);
    }
    authors[id] = value as unknown as BlogAuthor;
  }
  return authors;
}

function parseFile(root: string, lang: BlogLanguage, file: string, source: string, authors: Record<string, BlogAuthor>): { post?: BlogPostSource; errors: string[] } {
  const slug = file.replace(/\.md$/, '');
  const where = `content/blog/${lang}/${file}`;
  const errors: string[] = [];
  const fail = (message: string): void => {
    errors.push(`${where}: ${message}`);
  };
  if (!/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(slug)) fail(`the file name "${slug}" is not a valid slug (lowercase ASCII letters, digits and hyphens; transliterate bg/fi)`);

  // YAML only: gray-matter's JavaScript and CoffeeScript front-matter engines would run code.
  const refuse = (): never => {
    throw new Error('Only YAML front-matter is allowed');
  };
  let parsed: ReturnType<typeof matter>;
  try {
    parsed = matter(source, { engines: { js: refuse, javascript: refuse, coffee: refuse, coffeescript: refuse, cson: refuse } });
  } catch (error) {
    fail(`the front-matter does not parse (${error instanceof Error ? error.message : 'unknown error'})`);
    return { errors };
  }
  const data: Raw = parsed.data;

  const text = (key: string): string => {
    const value = data[key];
    if (typeof value !== 'string' || value.trim() === '') {
      fail(`"${key}" is required (a non-empty string)`);
      return '';
    }
    return value.trim();
  };
  const id = text('id');
  const title = text('title');
  const seoTitle = text('seoTitle');
  const description = text('description');
  const author = text('author');
  const imageSrc = text('image');
  const imageAlt = text('imageAlt');
  // Optional: the 1200x630 share image. A present value must be a string.
  const ogImageRaw = data.ogImage;
  if (ogImageRaw !== undefined && typeof ogImageRaw !== 'string') fail('"ogImage" must be a path such as /images/blog/{id}-og.jpg');
  const ogImageSrc = typeof ogImageRaw === 'string' ? ogImageRaw.trim() : '';
  if (seoTitle !== '' && chars(seoTitle) > SEO_TITLE_MAX) fail(`seoTitle is ${String(chars(seoTitle))} characters, the limit is ${String(SEO_TITLE_MAX)}`);
  if (description !== '' && (chars(description) < DESCRIPTION_MIN || chars(description) > DESCRIPTION_MAX)) {
    fail(`description is ${String(chars(description))} characters, it must be ${String(DESCRIPTION_MIN)}-${String(DESCRIPTION_MAX)}`);
  }
  if (author !== '' && !(author in authors)) fail(`author "${author}" is not in authors.json`);
  const date = isoDate(data.date);
  const updated = isoDate(data.updated ?? data.date);
  if (date === null) fail('"date" must be YYYY-MM-DD');
  if (updated === null) fail('"updated" must be YYYY-MM-DD');
  if (date !== null && updated !== null && updated < date) fail('"updated" is before "date"');

  const tags = stringList(data.tags);
  if (tags === null) fail('"tags" must be a list of strings');
  const features = stringList(data.features);
  if (features === null) fail('"features" must be a list of strings');
  const takeaways = stringList(data.takeaways);
  if (takeaways === null || takeaways.length === 0) fail('"takeaways" must be a non-empty list of strings');
  const recipes = data.recipes === undefined ? [] : stringList(data.recipes);
  if (recipes === null) fail('"recipes" must be a list of recipe slugs');
  const slugs = recipes ?? [];
  if (new Set(slugs).size !== slugs.length) fail('"recipes" lists a slug twice');
  if (slugs.length > 8) fail('"recipes" has more than 8 cards');

  const faqRaw: unknown = data.faq ?? [];
  const faq: BlogFaq[] = [];
  if (!Array.isArray(faqRaw)) fail('"faq" must be a list of { q, a }');
  else {
    for (const entry of faqRaw as unknown[]) {
      if (isRecord(entry) && typeof entry.q === 'string' && typeof entry.a === 'string' && entry.q.trim() !== '' && entry.a.trim() !== '') {
        faq.push({ q: entry.q.trim(), a: entry.a.trim() });
      } else fail('every "faq" entry needs a non-empty q and a');
    }
  }

  let cta: BlogCta = { feature: '', label: '', href: '' };
  const ctaRaw = data.cta;
  if (isRecord(ctaRaw) && typeof ctaRaw.feature === 'string' && typeof ctaRaw.label === 'string' && typeof ctaRaw.href === 'string' && ctaRaw.href.startsWith('/')) {
    cta = { feature: ctaRaw.feature, label: ctaRaw.label.trim(), href: ctaRaw.href };
  } else fail('"cta" needs feature, label and an href that starts with /');

  const pillarRaw = data.pillar;
  if (typeof pillarRaw !== 'boolean' && typeof pillarRaw !== 'string') fail('"pillar" must be true, false or the id of the main article');
  const draft = data.draft === true;
  if (data.draft !== undefined && typeof data.draft !== 'boolean') fail('"draft" must be true or false');
  const allowNonIndexableRecipes = data.allowNonIndexableRecipes === true;

  const body = parsed.content.trim();
  if (body === '') fail('the body is empty');
  if (/<\/?[a-z][^>]*>/i.test(body.replace(/`[^`]*`/g, ''))) fail('the body contains raw HTML; use plain Markdown (HTML is never rendered)');

  const image = imageSrc === '' ? null : loadImage(root, imageSrc);
  const ogImage = ogImageSrc === '' || loadImage(root, ogImageSrc) === null ? null : ogImageSrc;
  if (ogImageSrc !== '' && ogImage === null && !draft) fail(`ogImage "${ogImageSrc}" does not exist in public/ (only a draft may lack its image)`);
  if (imageSrc !== '' && image === null && !draft) fail(`image "${imageSrc}" does not exist in public/ (only a draft may lack its image)`);

  if (errors.length > 0 || date === null || updated === null || tags === null || features === null || takeaways === null) return { errors };
  const meta: BlogPostMeta = {
    id,
    lang,
    slug,
    title,
    seoTitle,
    description,
    date,
    updated,
    author,
    image,
    imageAlt,
    ogImage,
    tags,
    features,
    pillar: pillarRaw === true,
    pillarId: typeof pillarRaw === 'string' ? pillarRaw : null,
    readMinutes: Math.max(1, Math.round(wordCount(body) / WORDS_PER_MINUTE)),
    draft,
    allowNonIndexableRecipes,
  };
  // The build gate for body figures: same checks as the compiler, reported as content errors.
  for (const match of body.matchAll(/!\[([^\]]*)\]\(([^)\s]*)/g)) {
    const alt = (match[1] ?? '').trim();
    const src = match[2] ?? '';
    if (!/^\/images\/blog\/[\w./-]+$/.test(src) || src.includes('..')) fail(`figure "${src}" must be a local /images/blog/ path`);
    else if (imageSizeOf(root, src) === null) fail(`figure "${src}" is missing under public/ or its size cannot be read`);
    if (alt === '') fail(`figure "${src}" needs alt text`);
  }
  return { post: { ...meta, takeaways, faq, recipes: slugs, cta, headings: extractHeadings(body), body }, errors };
}

/** Reads and validates every article. Never throws for a content problem: they are returned in `errors`. */
export function loadBlogContent(root: string): BlogContent {
  const dir = join(root, 'content', 'blog');
  const errors: string[] = [];
  const authors = loadAuthors(dir, errors);
  const posts: BlogPostSource[] = [];

  for (const lang of LANGUAGES) {
    const langDir = join(dir, lang);
    if (!existsSync(langDir)) continue;
    for (const file of readdirSync(langDir).filter((name) => name.endsWith('.md')).sort()) {
      const result = parseFile(root, lang, file, readFileSync(join(langDir, file), 'utf8'), authors);
      errors.push(...result.errors);
      if (result.post) posts.push(result.post);
    }
  }

  // Cross-file rules.
  const seen = new Map<string, string>();
  for (const post of posts) {
    const slugKey = `${post.lang}/${post.slug}`;
    const idKey = `${post.lang}#${post.id}`;
    if (seen.has(idKey)) errors.push(`content/blog/${slugKey}.md: id "${post.id}" is also used by ${seen.get(idKey) ?? ''} (one article per id and language)`);
    seen.set(idKey, `${slugKey}.md`);
  }
  const ids = new Set(posts.map((post) => post.id));
  for (const post of posts) {
    if (post.pillarId !== null && !ids.has(post.pillarId)) errors.push(`content/blog/${post.lang}/${post.slug}.md: pillar "${post.pillarId}" is not the id of any article`);
    // The one owner exception: only an article that opted in may link recipes that are not indexable (see scripts/blogRecipeCheck.ts).
    if (post.allowNonIndexableRecipes && post.recipes.length === 0) errors.push(`content/blog/${post.lang}/${post.slug}.md: allowNonIndexableRecipes is set but "recipes" is empty`);
  }
  posts.sort((a, b) => a.lang.localeCompare(b.lang) || b.date.localeCompare(a.date) || a.slug.localeCompare(b.slug));
  return { posts, authors, errors };
}

function metaOf(post: BlogPostSource): BlogPostMeta {
  return {
    id: post.id,
    lang: post.lang,
    slug: post.slug,
    title: post.title,
    seoTitle: post.seoTitle,
    description: post.description,
    date: post.date,
    updated: post.updated,
    author: post.author,
    image: post.image,
    imageAlt: post.imageAlt,
    ogImage: post.ogImage,
    tags: post.tags,
    features: post.features,
    pillar: post.pillar,
    pillarId: post.pillarId,
    readMinutes: post.readMinutes,
    draft: post.draft,
    allowNonIndexableRecipes: post.allowNonIndexableRecipes,
  };
}

function moduleSource(content: BlogContent): string {
  const published = content.posts.filter((post) => !post.draft).map(metaOf);
  const loaders = content.posts.map((post) => `  ${JSON.stringify(`${post.lang}/${post.slug}`)}: () => import(${JSON.stringify(`${VIRTUAL_POST}${post.lang}/${post.slug}`)}),`);
  return [
    `export const posts = ${JSON.stringify(published)};`,
    `export const authors = ${JSON.stringify(content.authors)};`,
    `export const loaders = {\n${loaders.join('\n')}\n};`,
  ].join('\n');
}

function linksSource(content: BlogContent): string {
  const links: Record<string, Partial<Record<BlogLanguage, string>>> = {};
  for (const post of content.posts) {
    if (post.draft) continue;
    (links[post.id] ??= {})[post.lang] = post.slug;
  }
  return `export const links = ${JSON.stringify(links)};`;
}

function teasersSource(content: BlogContent): string {
  const teasers = content.posts.filter((post) => !post.draft && BLOG_TEASER_IDS.includes(post.id)).map(metaOf);
  return `export const teasers = ${JSON.stringify(teasers)};`;
}

/** Vite plugin: the virtual modules, front-matter validation (fails the build) and reload on change in dev. */
export function blogContent(): Plugin {
  let root = process.cwd();
  let cache: BlogContent | undefined;
  const read = (): BlogContent => {
    cache ??= loadBlogContent(root);
    return cache;
  };
  const dirOf = (): string => resolve(root, 'content', 'blog');

  return {
    name: 'fridgefork-blog-content',
    configResolved(config) {
      root = config.root;
    },
    buildStart() {
      cache = undefined;
      const { errors } = read();
      if (errors.length > 0) this.error(`Blog content is invalid:\n${errors.map((error) => `  - ${error}`).join('\n')}`);
    },
    configureServer(server: ViteDevServer) {
      server.watcher.add(dirOf());
      const reload = (file: string): void => {
        if (!resolve(file).startsWith(dirOf())) return;
        cache = undefined;
        for (const id of [VIRTUAL, VIRTUAL_LINKS, VIRTUAL_TEASERS]) {
          const module = server.moduleGraph.getModuleById(`${RESOLVED}${id}`);
          if (module) server.moduleGraph.invalidateModule(module);
        }
        for (const module of server.moduleGraph.idToModuleMap.values()) {
          if (module.id?.startsWith(`${RESOLVED}${VIRTUAL_POST}`)) server.moduleGraph.invalidateModule(module);
        }
        server.ws.send({ type: 'full-reload' });
      };
      server.watcher.on('change', reload);
      server.watcher.on('add', reload);
      server.watcher.on('unlink', reload);
    },
    resolveId(id) {
      if (id === VIRTUAL || id === VIRTUAL_LINKS || id === VIRTUAL_TEASERS || id.startsWith(VIRTUAL_POST)) return `${RESOLVED}${id}`;
      return null;
    },
    load(id) {
      if (!id.startsWith(RESOLVED)) return null;
      const name = id.slice(RESOLVED.length);
      const content = read();
      if (name === VIRTUAL) return moduleSource(content);
      if (name === VIRTUAL_LINKS) return linksSource(content);
      if (name === VIRTUAL_TEASERS) return teasersSource(content);
      if (name.startsWith(VIRTUAL_POST)) {
        const key = name.slice(VIRTUAL_POST.length);
        const post = content.posts.find((entry) => `${entry.lang}/${entry.slug}` === key);
        if (!post) this.error(`Unknown blog article "${key}"`);
        // The browser gets the compiled tree, never the Markdown (see scripts/blogMarkdown.ts).
        const { body, ...rest } = post;
        let tree;
        try {
          tree = compileMarkdown(body, (src) => imageSizeOf(root, src));
        } catch (error) {
          this.error(`content/blog/${key}.md: ${error instanceof Error ? error.message : String(error)}`);
        }
        return `export default ${JSON.stringify({ ...rest, tree })};`;
      }
      return null;
    },
  };
}
