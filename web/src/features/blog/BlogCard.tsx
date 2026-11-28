import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import type { BlogPostMeta } from '../../blog/types';
import { Card } from '../../ui/Card/Card';
import { cx } from '../../ui/cx';
import { Tag } from '../../ui/Tag/Tag';
import styles from './BlogCard.module.css';

export interface BlogCardProps {
  /** A published article (its image file exists: only drafts may lack one, and drafts are never listed). */
  post: BlogPostMeta;
  /** Heading level of the title (default 3). */
  headingLevel?: 2 | 3;
  /** Shows the "Guide" badge (a main article). */
  showBadge?: boolean;
  /** The first card of the page: its image loads at once, with high priority (it can be the LCP element). */
  priority?: boolean;
  className?: string;
  'data-cy'?: string;
}

/** An article teaser: the hero image, the title as the link, the summary and the reading time. Renders an `<li>`-ready `<article>`. */
export function BlogCard({ post, headingLevel = 3, showBadge = false, priority = false, className, 'data-cy': dataCy = 'blog-card' }: BlogCardProps) {
  const { t } = useTranslation();
  const Heading = `h${String(headingLevel)}` as 'h2' | 'h3';
  return (
    <Card as="article" flush className={cx(styles.card, className)} data-cy={dataCy}>
      {post.image ? (
        <span className={styles.media}>
          <img className={styles.image} src={post.image.src} width={post.image.width} height={post.image.height} alt={post.imageAlt} loading={priority ? 'eager' : 'lazy'} decoding="async" {...(priority ? { fetchPriority: 'high' as const } : {})} />
        </span>
      ) : null}
      <div className={styles.body}>
        {showBadge && post.pillar ? (
          <Tag tone="notice" className={styles.badge} data-cy={`${dataCy}-badge`}>
            {t('blog.mainBadge')}
          </Tag>
        ) : null}
        <Heading className={styles.title}>
          <Link to={paths.blogPost(post.lang, post.slug)} className={styles.link} data-cy={`${dataCy}-link`}>
            {post.title}
          </Link>
        </Heading>
        <p className={styles.summary}>{post.description}</p>
        <p className={styles.meta}>{t('blog.readTime', { count: post.readMinutes })}</p>
      </div>
    </Card>
  );
}
