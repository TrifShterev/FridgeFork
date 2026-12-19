import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, NavLink, Outlet, useLocation } from 'react-router';
import { useIdleTimeoutMinutes, useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { useGetCurrentUser } from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import statusStyles from '../../app/StatusPage.module.css';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './Admin.module.css';
import { IdleGuard } from './IdleGuard';
import { isAdminUser, useSignOut } from '../auth/session';

const DEFAULT_IDLE_MINUTES = 30;

function AdminSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.shell} data-cy="admin-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

/**
 * Layout and route guard for /admin. Guests go to the login page (and come back); signed-in users
 * without the Admin role get a 403 page; an admin session also gets the 30-minute idle handling.
 */
export function AdminLayout() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const idleMinutes = useIdleTimeoutMinutes();
  const signOut = useSignOut();
  const me = useGetCurrentUser({ query: { enabled: signedIn, staleTime: 5 * 60_000 } });
  const [expired, setExpired] = useState(false);
  const { refetch } = me;

  if (bootstrapping) return <AdminSkeleton label={t('common.loading')} />;

  if (!signedIn) {
    const query = expired
      ? '?reason=expired'
      : `?next=${encodeURIComponent(`${location.pathname}${location.search}`)}`;
    return <Navigate to={`${paths.login(lang)}${query}`} replace />;
  }

  if (me.isError) {
    return (
      <QueryErrorView
        error={me.error}
        onRetry={() => {
          void refetch();
        }}
      />
    );
  }
  if (!me.data) return <AdminSkeleton label={t('common.loading')} />;

  if (!isAdminUser(me.data)) {
    return (
      <section className={statusStyles.page} aria-labelledby="admin-forbidden-title" data-cy="admin-forbidden">
        <p className={statusStyles.eyebrow}>{t('admin.forbidden.eyebrow')}</p>
        <h1 id="admin-forbidden-title" className={statusStyles.title} data-cy="admin-forbidden-title">
          {t('admin.forbidden.title')}
        </h1>
        <p className={statusStyles.body}>{t('admin.forbidden.body')}</p>
        <ButtonLink to={paths.home(lang)} variant="dark" size="lg" data-cy="admin-forbidden-home">
          {t('notFound.home')}
        </ButtonLink>
      </section>
    );
  }

  const logout = () => {
    void signOut();
  };

  return (
    <div className={styles.shell} data-cy="admin">
      <IdleGuard
        minutes={idleMinutes ?? DEFAULT_IDLE_MINUTES}
        onPing={() => {
          void refetch();
        }}
        onExpire={() => {
          setExpired(true);
          void signOut();
        }}
        onLogout={logout}
      />
      <header className={styles.topBar}>
        <div className={styles.topBarTitle}>
          <p className={styles.eyebrow}>{t('admin.eyebrow')}</p>
          <p className={styles.signedInAs} data-cy="admin-user">
            {t('admin.signedInAs', { email: me.data.email })}
          </p>
        </div>
        <nav className={styles.subNav} aria-label={t('admin.nav.label')} data-cy="admin-nav">
          <NavLink to={paths.adminReview(lang)} className={styles.subNavLink} data-cy="admin-nav-review">
            {t('admin.nav.review')}
          </NavLink>
          <NavLink to={paths.adminRecipes(lang)} className={styles.subNavLink} data-cy="admin-nav-recipes">
            {t('admin.nav.recipes')}
          </NavLink>
          <NavLink to={paths.adminScanStats(lang)} className={styles.subNavLink} data-cy="admin-nav-scans">
            {t('admin.nav.scans')}
          </NavLink>
          <NavLink to={paths.adminGoLive(lang)} className={styles.subNavLink} data-cy="admin-nav-go-live">
            {t('admin.nav.goLive')}
          </NavLink>
          <NavLink to={paths.adminAudit(lang)} className={styles.subNavLink} data-cy="admin-nav-audit">
            {t('admin.nav.audit')}
          </NavLink>
          {me.data.capabilities.canModerateComments ? (
            <NavLink to={paths.adminComments(lang)} className={styles.subNavLink} data-cy="admin-nav-comments">
              {t('admin.nav.comments')}
            </NavLink>
          ) : null}
          {me.data.capabilities.canManageUsers ? (
            <NavLink to={paths.adminUsers(lang)} className={styles.subNavLink} data-cy="admin-nav-users">
              {t('admin.nav.users')}
            </NavLink>
          ) : null}
          {me.data.capabilities.canManageUsers ? (
            <NavLink to={paths.adminWithdrawals(lang)} className={styles.subNavLink} data-cy="admin-nav-withdrawals">
              {t('admin.nav.withdrawals')}
            </NavLink>
          ) : null}
          <NavLink to={paths.adminRetailers(lang)} className={styles.subNavLink} data-cy="admin-nav-retailers">
            {t('admin.nav.retailers')}
          </NavLink>
          <NavLink to={paths.adminShopHints(lang)} className={styles.subNavLink} data-cy="admin-nav-shop-hints">
            {t('admin.nav.shopHints')}
          </NavLink>
          <NavLink to={paths.adminAllergens(lang)} className={styles.subNavLink} data-cy="admin-nav-allergens">
            {t('admin.nav.allergens')}
          </NavLink>
          {me.data.capabilities.canReviewNutrition ? (
            <NavLink to={paths.adminNutrition(lang)} className={styles.subNavLink} data-cy="nutrition-nav-link">
              {t('admin.nav.nutrition')}
            </NavLink>
          ) : null}
          {me.data.capabilities.canManageRecipes ? (
            <NavLink to={paths.adminFeatures(lang)} className={styles.subNavLink} data-cy="admin-nav-features">
              {t('admin.nav.features')}
            </NavLink>
          ) : null}
          {me.data.capabilities.canManageAi ? (
            <NavLink to={paths.adminAi(lang)} className={styles.subNavLink} data-cy="admin-nav-ai">
              {t('admin.nav.ai')}
            </NavLink>
          ) : null}
          {me.data.capabilities.canManageOrganizations ? (
            <NavLink to={paths.adminOrganizations(lang)} className={styles.subNavLink} data-cy="admin-nav-organizations">
              {t('admin.nav.organizations')}
            </NavLink>
          ) : null}
        </nav>
      </header>
      <Outlet />
    </div>
  );
}
