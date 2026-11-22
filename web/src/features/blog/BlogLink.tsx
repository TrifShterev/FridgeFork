import type { ParseKeys } from 'i18next';
import { useTranslation } from 'react-i18next';
import type { BlogArticleId } from '../../blog/articles';
import { blogArticlePath } from '../../blog/links';
import { useLanguage } from '../../i18n/useLanguage';
import { ArrowRightIcon } from '../../ui/Icon/icons';
import { cx } from '../../ui/cx';
import styles from './BlogLink.module.css';

export interface BlogLinkProps {
  /** The article id (the English slug), see BLOG_ARTICLE. */
  article: BlogArticleId;
  /** A `blogLinks.*` key: the link text. */
  textKey: Extract<ParseKeys, `blogLinks.${string}`>;
  /** Extra visually hidden context for the accessible name (a link that only says "Learn more" needs it). */
  context?: string;
  className?: string;
  /** Selector, for example "fridge-empty-blog-link". */
  'data-cy': string;
}

/**
 * A small, unobtrusive link to a blog article, shown inside a screen at the moment the reader needs the answer. It is a plain
 * `<a>` (a full page load of the prerendered article is fine) and renders nothing when the article does not exist in the current
 * language or is still a draft: there is no fallback to another language.
 */
export function BlogLink({ article, textKey, context, className, 'data-cy': dataCy }: BlogLinkProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const href = blogArticlePath(lang, article);
  if (href === null) return null;
  return (
    <a href={href} className={cx(styles.link, className)} data-cy={dataCy} {...(context ? { 'aria-label': `${t(textKey)}: ${context}` } : {})}>
      {t(textKey)}
      <ArrowRightIcon size={14} className={styles.icon} />
    </a>
  );
}
