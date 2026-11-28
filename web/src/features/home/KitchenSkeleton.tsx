import { useTranslation } from 'react-i18next';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './KitchenHome.module.css';

/** The Kitchen-shaped placeholder shown while the session is restored (and while a home chunk loads). */
export function KitchenSkeleton() {
  const { t } = useTranslation();
  return (
    <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="home-skeleton">
      <Skeleton shape="heading" width="md" />
      <Skeleton width="lg" />
      <div className={styles.grid}>
        <Skeleton shape="block" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </div>
    </SkeletonGroup>
  );
}
