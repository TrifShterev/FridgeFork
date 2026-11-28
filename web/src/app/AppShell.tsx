import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { Outlet, ScrollRestoration, useLocation, useMatches, useNavigation, type Location } from 'react-router';
import { useIsBootstrapping, useIsSignedIn } from '../api/authToken';
import { useGetSiteStatus } from '../api/generated/endpoints/site/site';
import { SaveGateProvider } from '../features/auth/SaveGateProvider';
import { GuestFridgeMerge } from '../features/fridge/GuestFridgeMerge';
import { useLanguage } from '../i18n/useLanguage';
import { NoIndexHead } from '../seo/SeoHead';
import { ToastProvider } from '../ui/Toast/ToastProvider';
import styles from './AppShell.module.css';
import { ColdStartNotice } from './ColdStartNotice';
import { ComingSoonPage } from './ComingSoonPage';
import { PublicLayout } from './PublicLayout';
import { trackRoute } from './previousRoute';
import { AnalyticsTracker } from '../analytics/AnalyticsTracker';
import { RouteAnnouncer } from './RouteAnnouncer';
import { isNoIndexHandle } from './routeHandles';

/** Auth pages and the public marketing pages stay reachable while the site is closed, so staff can log in. */
const OPEN_WHILE_CLOSED =
  /\/(login|signup|password|forgot-password|reset-password|admin|company|diets|terms|privacy|about|contact|confirm-email|auth|snap-my-fridge|blog|recipes\/cuisine|recipes\/course)(\/|$)/;

/**
 * Scroll positions are saved per history entry (location.key). A page that was loaded directly has the key
 * "default" for every URL, so it is keyed by its address instead: otherwise a reload of any page restores the
 * scroll of whichever page was open before (a long page then pushes a short one down).
 */
function scrollKey(location: Location): string {
  return location.key === 'default' ? `${location.pathname}${location.search}` : location.key;
}

/** `noindex,nofollow` for every route group marked private (account, search, results, admin, ...). */
function RouteRobots() {
  const matches = useMatches();
  return matches.some((match) => isNoIndexHandle(match.handle)) ? <NoIndexHead /> : null;
}

/**
 * Root of every /:lang route: providers, skip link, route progress, announcer and the cold-start notice. The page
 * layout (AppLayout with the sidebar, or PublicLayout with the header and footer) is chosen per route group by the router.
 */
export function AppShell() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const navigating = useNavigation().state === 'loading';
  const location = useLocation();
  const { pathname } = location;
  trackRoute(location);
  // Not behind the launch switch. Until it answers (or if it fails) the page renders as normal:
  // an API error on the page itself is still handled there (a `prelaunch` Problem Details).
  const status = useGetSiteStatus({ query: { staleTime: 30_000 } });
  const bootstrapping = useIsBootstrapping();
  const closed = status.data?.isPublic === false && !signedIn && !bootstrapping && !OPEN_WHILE_CLOSED.test(pathname);

  // The document language follows the page language (effect: nothing touches the document while rendering).
  useEffect(() => {
    document.documentElement.lang = lang;
  }, [lang]);

  return (
    <ToastProvider>
      <SaveGateProvider>
        <GuestFridgeMerge />
        <div className={styles.shell}>
          <a href="#main" className={styles.skip} data-cy="skip-to-content">
            {t('nav.skipToContent')}
          </a>
          {navigating ? <div className={styles.navProgress} aria-hidden="true" data-cy="nav-progress" /> : null}
          <RouteAnnouncer />
          <AnalyticsTracker />
          {closed ? (
            <PublicLayout>
              <NoIndexHead />
              <ComingSoonPage />
            </PublicLayout>
          ) : (
            <>
              <RouteRobots />
              <Outlet />
            </>
          )}
          <ColdStartNotice />
        </div>
        <ScrollRestoration getKey={scrollKey} />
      </SaveGateProvider>
    </ToastProvider>
  );
}
