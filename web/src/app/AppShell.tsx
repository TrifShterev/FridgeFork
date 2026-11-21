import { useTranslation } from 'react-i18next';
import { Outlet, ScrollRestoration, useLocation, useNavigation, type Location } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../api/authToken';
import { RoleLevel } from '../api/generated/model/roleLevel';
import { useGetSiteStatus } from '../api/generated/endpoints/site/site';
import { EmailConfirmBanner } from '../features/auth/EmailConfirmBanner';
import { SaveGateProvider } from '../features/auth/SaveGateProvider';
import { GuestFridgeMerge } from '../features/fridge/GuestFridgeMerge';
import { isAdminUser, useCapabilities, useCurrentUser, useSignOut } from '../features/auth/session';
import { BottomTabBar } from '../ui/BottomTabBar/BottomTabBar';
import { Header } from '../ui/Header/Header';
import { SiteFooter } from '../ui/SiteFooter/SiteFooter';
import { ToastProvider } from '../ui/Toast/ToastProvider';
import styles from './AppShell.module.css';
import { ColdStartNotice } from './ColdStartNotice';
import { ComingSoonPage } from './ComingSoonPage';
import { trackRoute } from './previousRoute';
import { RouteAnnouncer } from './RouteAnnouncer';

/** Auth pages stay reachable while the site is closed, so staff can log in. */
const OPEN_WHILE_CLOSED = /\/(login|signup|password|forgot-password|reset-password|admin|company|diets|terms|privacy|about|contact|confirm-email|auth)(\/|$)/;

/**
 * Scroll positions are saved per history entry (location.key). A page that was loaded directly has the key
 * "default" for every URL, so it is keyed by its address instead: otherwise a reload of any page restores the
 * scroll of whichever page was open before (a long page then pushes a short one down).
 */
function scrollKey(location: Location): string {
  return location.key === 'default' ? `${location.pathname}${location.search}` : location.key;
}

/** Layout for every /:lang route: header, page outlet, mobile tab bar, toasts and cold-start notice. */
export function AppShell() {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const navigating = useNavigation().state === 'loading';
  const location = useLocation();
  const { pathname } = location;
  trackRoute(location);
  // Not behind the launch switch. Until it answers (or if it fails) the page renders as normal:
  // an API error on the page itself is still handled there (a `prelaunch` Problem Details).
  const status = useGetSiteStatus({ query: { staleTime: 30_000 } });
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const capabilities = useCapabilities();
  const { canSubmitRecipes } = capabilities;
  // Premium and staff already have everything the plans page sells.
  const isTopPlan = user?.roleLevel === RoleLevel.premium || isAdminUser(user) || user?.roleLevel === RoleLevel.superAdmin;
  const signOut = useSignOut();
  const closed = status.data?.isPublic === false && !signedIn && !bootstrapping && !OPEN_WHILE_CLOSED.test(pathname);

  return (
    <ToastProvider>
      <SaveGateProvider>
        <GuestFridgeMerge />
        <div className={styles.shell}>
          <a href="#main" className={styles.skip} data-cy="skip-to-content">
            {t('nav.skipToContent')}
          </a>
          {navigating ? <div className={styles.navProgress} aria-hidden="true" data-cy="nav-progress" /> : null}
          <Header
            user={
              signedIn
                ? {
                    displayName: user?.displayName ?? user?.email ?? '',
                    isAdmin: isAdminUser(user),
                    canManageCompany: capabilities.canManageCompanyUsers,
                    showPlans: !isTopPlan,
                    canSubmitRecipes,
                    ...(user ? { avatar: { kind: user.avatar.kind, presetId: user.avatar.presetId, url: user.avatar.url } } : {}),
                  }
                : null
            }
            onLogout={() => {
              void signOut();
            }}
          />
          {signedIn && user && !user.emailConfirmed ? <EmailConfirmBanner email={user.email} /> : null}
          <RouteAnnouncer />
          <main id="main" tabIndex={-1} className={styles.main} data-cy="main">
            {closed ? <ComingSoonPage /> : <Outlet />}
          </main>
          <SiteFooter />
          <BottomTabBar
            user={
              signedIn
                ? {
                    isAdmin: isAdminUser(user),
                    canManageCompany: capabilities.canManageCompanyUsers,
                    showPlans: !isTopPlan,
                    canSubmitRecipes,
                    canSnapFridge: capabilities.canSnapFridge,
                  }
                : null
            }
            onLogout={() => {
              void signOut();
            }}
          />
          <ColdStartNotice />
        </div>
        <ScrollRestoration getKey={scrollKey} />
      </SaveGateProvider>
    </ToastProvider>
  );
}
