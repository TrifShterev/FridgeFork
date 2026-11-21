import { useTranslation } from 'react-i18next';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './RecipeArticle.module.css';

/** Placeholder with the shape of the recipe page, shown while the recipe loads or the API wakes up. */
export function RecipeSkeleton() {
  const { t } = useTranslation();
  return (
    <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="recipe-loading">
      <div className={styles.hero}>
        <Skeleton shape="block" />
        <div className={styles.heroText}>
          <Skeleton width="sm" />
          <Skeleton shape="heading" width="lg" />
          <Skeleton width="full" />
          <Skeleton width="md" />
        </div>
      </div>
      <div className={styles.body}>
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </div>
    </SkeletonGroup>
  );
}
