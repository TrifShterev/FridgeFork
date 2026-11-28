import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useLocation, useSearchParams } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useNavSession } from '../../app/useNavSession';
import { Avatar } from '../../ui/Avatar/Avatar';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useCurrentUser } from '../auth/session';
import { AccountSummary } from './AccountSummary';
import styles from './Account.module.css';
import { PlanTab } from './PlanTab';
import { PrivacyTab } from './PrivacyTab';
import { ProfileTab } from './ProfileTab';
import { SecurityTab } from './SecurityTab';

const TAB_IDS = ['profile', 'security', 'privacy', 'plan'] as const;
type TabId = (typeof TAB_IDS)[number];

function toTabId(value: string | null): TabId {
  return TAB_IDS.find((id) => id === value) ?? 'profile';
}

function AccountSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.page} data-cy="account-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

/**
 * The signed-in user's account: Profile (details and avatar), Security (e-mail, two-factor, linked sign-ins),
 * Privacy & data (data copy, delete account) and Plan (the pending Pro request). The tab is in the address (`?tab=security`); `&setup=2fa` starts the
 * two-factor set-up chosen at sign-up. Guests are sent to log in and come back here.
 */
export function AccountPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const [searchParams] = useSearchParams();
  const { onLogout } = useNavSession();
  const tab = toTabId(searchParams.get('tab'));
  const setup = searchParams.get('setup') === '2fa';
  const planValue = searchParams.get('plan');
  const planParam = planValue === 'pro' || planValue === 'premium' ? planValue : null;

  if (bootstrapping) return <AccountSkeleton label={t('common.loading')} />;
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }
  if (!user) return <AccountSkeleton label={t('common.loading')} />;

  const panels: Record<TabId, ReactNode> = {
    profile: <ProfileTab user={user} />,
    security: <SecurityTab user={user} autoStartTwoFactor={setup && tab === 'security'} />,
    privacy: <PrivacyTab user={user} />,
    plan: <PlanTab user={user} {...(planParam ? { initialPlan: planParam } : {})} />,
  };

  return (
    <div className={styles.page} data-cy="account-page">
      <header className={styles.head}>
        <div className={styles.identity}>
          <Avatar kind={user.avatar.kind} presetId={user.avatar.presetId} url={user.avatar.url} name={user.displayName ?? user.email} size="lg" decorative />
          <div className={styles.headText}>
            <h1 className={styles.title} data-cy="account-title">
              {t('account.title')}
            </h1>
            <p className={styles.lead}>{user.displayName ? `${user.displayName} · ${user.email}` : user.email}</p>
          </div>
        </div>
        <Button variant="outline" size="md" onClick={onLogout} data-cy="account-logout">
          {t('nav.logout')}
        </Button>
      </header>

      <div className={styles.layout}>
        <div className={styles.main}>
          <nav className={styles.sections} aria-label={t('account.tabsLabel')} data-cy="account-tabs">
            {TAB_IDS.map((id) => (
              <Link
                key={id}
                to={{ search: `?tab=${id}` }}
                replace
                className={cx(styles.section, tab === id && styles.sectionActive)}
                aria-current={tab === id ? 'page' : undefined}
                data-cy={`account-tabs-tab-${id}`}
              >
                {t(`account.tabs.${id}`)}
              </Link>
            ))}
          </nav>
          <div className={styles.panel} data-cy="account-tabs-panel">
            {panels[tab]}
          </div>
        </div>
        <AccountSummary user={user} />
      </div>
    </div>
  );
}
