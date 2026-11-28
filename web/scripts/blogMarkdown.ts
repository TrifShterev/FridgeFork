// Build-time Markdown compiler for the blog. The article body is turned into a small JSON tree here (Node), so the browser
// and the prerender never load a Markdown library: they render the tree with src/features/blog/BlogBody.tsx.
//
// Same rules as the old runtime renderer: GitHub-flavoured Markdown, raw HTML is dropped (remark-rehype without
// `allowDangerousHtml`), every <h2> gets the id the contents list links to (same slug rules as `extractHeadings`).
import remarkGfm from 'remark-gfm';
import remarkParse from 'remark-parse';
import remarkRehype from 'remark-rehype';
import { unified } from 'unified';
import { createIdAllocator, slugifyHeading } from '../src/blog/headings.ts';
import type { BlogElement, BlogNode } from '../src/blog/types.ts';

/** Structural hast node: only what this module reads. */
interface HastNode {
  type: string;
  tagName?: string;
  value?: string;
  properties?: Record<string, unknown>;
  children?: HastNode[];
}

/** Everything Markdown (with GFM tables, task lists and footnotes) can produce; anything else fails the build. */
const ALLOWED_TAGS = new Set([
  'a', 'blockquote', 'br', 'code', 'del', 'em', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'input', 'li', 'ol', 'p', 'pre', 'section',
  'img', 'strong', 'sup', 'table', 'tbody', 'td', 'tfoot', 'th', 'thead', 'tr', 'ul', 'div',
]);
/** Whitespace between the children of these is layout noise (React warns about it inside a table). */
const NO_TEXT_PARENTS = new Set(['root', 'table', 'thead', 'tbody', 'tfoot', 'tr', 'ul', 'ol', 'blockquote']);

const processor = unified().use(remarkParse).use(remarkGfm).use(remarkRehype);

function textOf(node: HastNode): string {
  if (node.type === 'text') return node.value ?? '';
  return (node.children ?? []).map(textOf).join('');
}

/** `ariaHidden` -> `aria-hidden`, `dataFootnoteRef` -> `data-footnote-ref`; other hast names are React names already. */
function propName(name: string): string {
  return /^(aria|data)[A-Z]/.test(name) ? name.replace(/([A-Z])/g, (letter) => `-${letter.toLowerCase()}`) : name;
}

function propsOf(node: HastNode): BlogElement['p'] {
  const out: NonNullable<BlogElement['p']> = {};
  for (const [name, value] of Object.entries(node.properties ?? {})) {
    if (value === undefined || value === null || value === false) continue;
    if (name === 'className' && Array.isArray(value)) out.className = value.join(' ');
    else if (name === 'align' && typeof value === 'string' && (node.tagName === 'td' || node.tagName === 'th')) out.style = { textAlign: value };
    else if (Array.isArray(value)) out[propName(name)] = value.join(' ');
    else if (typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean') out[propName(name)] = value;
  }
  return Object.keys(out).length > 0 ? out : undefined;
}

/** Size of a local image file (src is a path under public/), or null. Supplied by blogContent so the header reader lives in one place. */
export type ImageResolver = (src: string) => { width: number; height: number } | null;

/** Body images: local /images/blog/ paths only, with a real file (the size comes from it) and a non-empty alt. */
function imageProps(node: HastNode, resolve: ImageResolver | undefined): NonNullable<BlogElement['p']> {
  const src = typeof node.properties?.src === 'string' ? node.properties.src : '';
  const alt = typeof node.properties?.alt === 'string' ? node.properties.alt.trim() : '';
  if (!/^\/images\/blog\/[\w./-]+$/.test(src) || src.includes('..')) throw new Error(`image "${src}" must be a local /images/blog/ path`);
  if (alt === '') throw new Error(`image "${src}" needs alt text`);
  const size = resolve?.(src) ?? null;
  if (size === null) throw new Error(`image "${src}" does not exist under public/ or its size cannot be read`);
  return { src, alt, width: size.width, height: size.height, loading: 'lazy', decoding: 'async' };
}

/** Converts the hast children of `parent` (and below). Headings get their ids from `allocate`. */
function convert(parent: HastNode, allocate: (base: string) => string, resolve: ImageResolver | undefined): BlogNode[] {
  const out: BlogNode[] = [];
  for (const child of parent.children ?? []) {
    if (child.type === 'text') {
      const value = child.value ?? '';
      if (NO_TEXT_PARENTS.has(parent.type === 'root' ? 'root' : parent.tagName ?? '') && value.trim() === '') continue;
      out.push(value);
      continue;
    }
    if (child.type !== 'element') continue; // comments, doctypes and raw nodes (skipHtml) are dropped
    const tag = child.tagName ?? '';
    if (!ALLOWED_TAGS.has(tag)) throw new Error(`the Markdown produced an unsupported element <${tag}>`);
    let props = tag === 'img' ? imageProps(child, resolve) : propsOf(child);
    if (tag === 'h2') {
      const text = textOf(child).trim();
      // Allocated in document order (a heading cannot contain another heading).
      if (text !== '') props = { ...props, id: allocate(slugifyHeading(text)) };
    }
    const element: BlogElement = { t: tag };
    if (props) element.p = props;
    const children = convert(child, allocate, resolve);
    if (children.length > 0) element.c = children;
    out.push(element);
  }
  return out;
}

/** Markdown to the render tree. Throws on an element the renderer does not know. */
export function compileMarkdown(markdown: string, resolveImage?: ImageResolver): BlogNode[] {
  const hast = processor.runSync(processor.parse(markdown)) as HastNode;
  return convert(hast, createIdAllocator(), resolveImage);
}
