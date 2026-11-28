import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import styles from './BlogCrumbs.module.css';

export interface BlogCrumb {
  name: string;
  /** Omit on the last crumb (the current page). */
  to?: string;
}

/** Breadcrumbs: one line that truncates on a phone (the last crumb shrinks first). */
export function BlogCrumbs({ items }: { items: readonly BlogCrumb[] }) {
  const { t } = useTranslation();
  return (
    <nav aria-label={t('recipe.crumbsLabel')} data-cy="blog-breadcrumb">
      <ol className={styles.list}>
        {items.map((item, index) => (
          <li key={item.name} className={styles.crumb}>
            {item.to === undefined ? (
              <span className={styles.current} aria-current="page">
                {item.name}
              </span>
            ) : (
              <Link to={item.to} className={styles.link} data-cy={`blog-breadcrumb-${String(index)}`}>
                {item.name}
              </Link>
            )}
          </li>
        ))}
      </ol>
    </nav>
  );
}
