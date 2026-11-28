import { useTranslation } from 'react-i18next';
import { Navigate, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { ShoppingList } from './ShoppingList';
import styles from './ShoppingListPage.module.css';

/**
 * `/:lang/shopping-list`: the shopping list as its own page: a receipt of one flat list with a source line per product, plus the
 * "Done shopping?" and "Fill it from your planner" cards. A guest is sent to log in and comes back here.
 */
export function ShoppingListPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();

  if (bootstrapping) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="shopping-list-page-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }

  return (
    <div className={styles.page} data-cy="shopping-list-page">
      <ShoppingList variant="page" />
    </div>
  );
}
