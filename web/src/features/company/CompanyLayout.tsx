import { useTranslation } from 'react-i18next';
import { Navigate, NavLink, Outlet, useLocation } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { useGetMyCompany } from '../../api/generated/endpoints/company/company';
import { useGetCurrentUser } from '../../api/generated/endpoints/me/me';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import statusStyles from '../../app/StatusPage.module.css';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import adminStyles from '../admin/Admin.module.css';
import { CompanyBusinessCard } from './CompanyBusinessCard';
import { isCompanyInactive } from './companyErrors';

function CompanySkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={adminStyles.shell} data-cy="company-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

interface StatusProps {
  cy: string;
  title: string;
  body: string;
}

function StatusBlock({ cy, title, body }: StatusProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={statusStyles.page} aria-labelledby={`${cy}-title`} data-cy={cy}>
      <p className={statusStyles.eyebrow}>{t('company.forbidden.eyebrow')}</p>
      <h1 id={`${cy}-title`} className={statusStyles.title} data-cy={`${cy}-title`}>
        {title}
      </h1>
      <p className={statusStyles.body}>{body}</p>
      <ButtonLink to={paths.home(lang)} variant="dark" size="lg" data-cy={`${cy}-home`}>
        {t('notFound.home')}
      </ButtonLink>
    </section>
  );
}

/**
 * Layout and route guard for /company. A guest goes to the login page (and comes back); a signed-in user without
 * the company-admin capability gets a 403 page. It is a normal session: no admin idle timeout and no forced 2FA.
 */
export function CompanyLayout() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const me = useGetCurrentUser({ query: { enabled: signedIn, staleTime: 5 * 60_000 } });
  const allowed = signedIn && me.data?.capabilities.canManageCompanyUsers === true;
  const company = useGetMyCompany({ query: { enabled: allowed, staleTime: 60_000, retry: false } });
  const { refetch } = me;

  if (bootstrapping) return <CompanySkeleton label={t('common.loading')} />;

  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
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
  if (!me.data) return <CompanySkeleton label={t('common.loading')} />;

  if (!allowed) {
    return <StatusBlock cy="company-forbidden" title={t('company.forbidden.title')} body={t('company.forbidden.body')} />;
  }

  if (me.data.company?.isActive === false || isCompanyInactive(company.error)) {
    return <StatusBlock cy="company-inactive" title={t('company.inactive.title')} body={t('company.inactive.body')} />;
  }
  if (company.isError) {
    return (
      <QueryErrorView
        error={company.error}
        onRetry={() => {
          void company.refetch();
        }}
      />
    );
  }

  return (
    <div className={adminStyles.shell} data-cy="company">
      <header className={adminStyles.topBar}>
        <div className={adminStyles.topBarTitle}>
          <p className={adminStyles.eyebrow}>{t('company.eyebrow')}</p>
          <p className={adminStyles.signedInAs} data-cy="company-name">
            {company.data ? company.data.name : me.data.company?.name}
          </p>
          {company.data ? (
            <p className={adminStyles.signedInAs} data-cy="company-registry-id">
              {t('company.registryId', { id: company.data.registryId })}
            </p>
          ) : null}
        </div>
        <nav className={adminStyles.subNav} aria-label={t('company.nav.label')} data-cy="company-nav">
          <NavLink to={paths.companyUsers(lang)} className={adminStyles.subNavLink} data-cy="company-nav-users">
            {t('company.nav.users')}
          </NavLink>
          {me.data.capabilities.canModerateCompanyRecipes ? (
            <NavLink to={paths.companySubmissions(lang)} className={adminStyles.subNavLink} data-cy="company-nav-submissions">
              {t('company.nav.submissions')}
            </NavLink>
          ) : null}
        </nav>
      </header>
      <CompanyBusinessCard />
      <Outlet />
    </div>
  );
}
