import type { LoaderFunctionArgs } from 'react-router';
import { loadPost } from '../../blog/data';
import type { BlogPostData } from '../../blog/types';
import { isLanguage } from '../../i18n/languages';

/** Loads the article for the route before the page renders, so the prerender and the browser both have it. Null = unknown slug. */
export async function blogPostLoader({ params }: LoaderFunctionArgs): Promise<BlogPostData | null> {
  const { lang, slug } = params;
  if (!isLanguage(lang) || slug === undefined) return null;
  return loadPost(lang, slug);
}
