import { RecipeCardSkeleton, Skeleton, SkeletonGroup } from '../ui/Skeleton/Skeleton';
import styles from './AppShell.module.css';

/**
 * First-paint skeleton (router HydrateFallback) shown until the language bundle and the first
 * route chunk have loaded. It has no text because no translations are available yet.
 */
export function ShellSkeleton() {
  return (
    <SkeletonGroup className={styles.shell} data-cy="shell-skeleton">
      <div className={styles.skeletonHeader}>
        <div className={styles.skeletonLogo}>
          <Skeleton shape="heading" />
        </div>
        <div className={styles.skeletonNav}>
          <Skeleton shape="text" />
        </div>
      </div>
      <div className={styles.skeletonMain}>
        <Skeleton shape="heading" width="md" />
        <Skeleton width="lg" />
        <div className={styles.skeletonGrid}>
          <RecipeCardSkeleton />
          <RecipeCardSkeleton />
          <RecipeCardSkeleton />
        </div>
      </div>
    </SkeletonGroup>
  );
}
