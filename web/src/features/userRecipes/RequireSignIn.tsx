import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './UserRecipes.module.css';

/** Shows its children to signed-in users. Guests are sent to the login page and come back afterwards. */
export function RequireSignIn({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();

  if (bootstrapping) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="my-recipes-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }
  return children;
}
