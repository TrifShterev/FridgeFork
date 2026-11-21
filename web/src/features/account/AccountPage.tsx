import { useTranslation } from 'react-i18next';
import { Navigate, useLocation, useSearchParams } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tabs } from '../../ui/Tabs/Tabs';
import { useCurrentUser } from '../auth/session';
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
  const [searchParams, setSearchParams] = useSearchParams();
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

  return (
    <div className={styles.page} data-cy="account-page">
      <header className={styles.head}>
        <h1 className={styles.title} data-cy="account-title">
          {t('account.title')}
        </h1>
        <p className={styles.lead}>{t('account.lead')}</p>
      </header>
      <Tabs
        label={t('account.tabsLabel')}
        value={tab}
        onChange={(id) => {
          setSearchParams({ tab: id }, { replace: true });
        }}
        items={[
          { id: 'profile', label: t('account.tabs.profile'), content: <ProfileTab user={user} /> },
          { id: 'security', label: t('account.tabs.security'), content: <SecurityTab user={user} autoStartTwoFactor={setup && tab === 'security'} /> },
          { id: 'privacy', label: t('account.tabs.privacy'), content: <PrivacyTab user={user} /> },
          { id: 'plan', label: t('account.tabs.plan'), content: <PlanTab user={user} {...(planParam ? { initialPlan: planParam } : {})} /> },
        ]}
        className={styles.tabs}
        data-cy="account-tabs"
      />
    </div>
  );
}
