import { useTranslation } from 'react-i18next';
import { Outlet, ScrollRestoration, useNavigation } from 'react-router';
import { useIsSignedIn } from '../api/authToken';
import { BottomTabBar } from '../ui/BottomTabBar/BottomTabBar';
import { Header } from '../ui/Header/Header';
import { ToastProvider } from '../ui/Toast/ToastProvider';
import styles from './AppShell.module.css';
import { ColdStartNotice } from './ColdStartNotice';

/** Layout for every /:lang route: header, page outlet, mobile tab bar, toasts and cold-start notice. */
export function AppShell() {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const navigating = useNavigation().state === 'loading';

  return (
    <ToastProvider>
      <div className={styles.shell}>
        <a href="#main" className={styles.skip} data-cy="skip-to-content">
          {t('nav.skipToContent')}
        </a>
        {navigating ? <div className={styles.navProgress} aria-hidden="true" data-cy="nav-progress" /> : null}
        {/* The profile (display name) arrives with /me in Phase 3; until then the avatar has no initial. */}
        <Header user={signedIn ? { displayName: '' } : null} />
        <main id="main" tabIndex={-1} className={styles.main} data-cy="main">
          <Outlet />
        </main>
        <BottomTabBar signedIn={signedIn} />
        <ColdStartNotice />
      </div>
      <ScrollRestoration />
    </ToastProvider>
  );
}
