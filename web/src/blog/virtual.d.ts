/* eslint-disable @typescript-eslint/consistent-type-imports -- an ambient module cannot import a relative module, so import() types are the only way to name the shared types */
// Types of the virtual modules made by scripts/blogContent.ts (see src/blog/types.ts for the shapes).
declare module 'virtual:blog' {
  /** Published articles only (drafts are left out), all languages. */
  export const posts: readonly import('./types').BlogPostMeta[];
  export const authors: Readonly<Record<string, import('./types').BlogAuthor>>;
  /** One loader per article, drafts included (they are reachable by URL), keyed `lang/slug`. */
  export const loaders: Readonly<Record<string, () => Promise<{ default: import('./types').BlogPostData }>>>;
}

declare module 'virtual:blog/links' {
  /** Published articles: id, then language, then slug. Small enough for every screen to import. */
  export const links: Readonly<Record<string, Readonly<Partial<Record<'bg' | 'en' | 'fi', string>>>>>;
}

declare module 'virtual:blog/teasers' {
  export const teasers: readonly import('./types').BlogPostMeta[];
}
