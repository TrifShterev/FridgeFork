import type { ReactNode } from 'react';
import { Outlet, useMatches } from 'react-router';
import { ConsentBanner } from '../features/consent/ConsentBanner';
import { PublicFooter } from '../ui/PublicFooter/PublicFooter';
import { PublicHeader } from '../ui/PublicHeader/PublicHeader';
import styles from './PublicLayout.module.css';
import { hasMinimalFooter } from './routeHandles';
import { ShellBanners } from './ShellBanners';
import { useNavSession } from './useNavSession';

/** Layout of the public pages (landing for guests, auth, legal, about, contact, blog, hubs, SnapMyFridge): a top header and a footer, no tab bar. */
export function PublicLayout({ children }: { children?: ReactNode }) {
  const { session, onLogout } = useNavSession();
  const minimalFooter = useMatches().some((match) => hasMinimalFooter(match.handle));

  return (
    <div className={styles.layout} data-cy="public-layout">
      <PublicHeader session={session} onLogout={onLogout} />
      <main id="main" tabIndex={-1} className={styles.main} data-cy="main">
        <ShellBanners />
        {children ?? <Outlet />}
      </main>
      <PublicFooter minimal={minimalFooter} />
      <ConsentBanner />
    </div>
  );
}
