import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Outlet } from 'react-router';
import { ConsentBanner } from '../features/consent/ConsentBanner';
import { CookieSettingsButton } from '../features/consent/CookieSettingsButton';
import { LegalLinks } from '../features/legal/LegalLinks';
import { useLanguage } from '../i18n/useLanguage';
import { BottomTabBar } from '../ui/BottomTabBar/BottomTabBar';
import { SidebarNav } from '../ui/SidebarNav/SidebarNav';
import { TopBar } from '../ui/TopBar/TopBar';
import styles from './AppLayout.module.css';
import { paths } from './paths';
import { ShellBanners } from './ShellBanners';
import { useNavSession } from './useNavSession';

/**
 * Layout of the app pages: sidebar (a rail on tablets), top bar, the page in `main`, and the floating tab bar on phones.
 * Admin and company pages live inside it and keep their own sub-navigation.
 */
export function AppLayout({ children }: { children?: ReactNode }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { session, onLogout } = useNavSession();

  return (
    <div className={styles.layout} data-cy="app-layout">
      <SidebarNav session={session} />
      <div className={styles.column}>
        <TopBar session={session} onLogout={onLogout} />
        <main id="main" tabIndex={-1} className={styles.main} data-cy="main">
          <ShellBanners />
          {children ?? <Outlet />}
        </main>
        <footer className={styles.footer} data-cy="footer">
          <nav aria-label={t('site.footer.nav')} className={styles.footerLinks} data-cy="footer-nav">
            <Link to={paths.about(lang)} className={styles.footerLink} data-cy="footer-nav-about">
              {t('nav.about')}
            </Link>
            <Link to={paths.contact(lang)} className={styles.footerLink} data-cy="footer-nav-contact">
              {t('nav.contact')}
            </Link>
            <Link to={paths.partners(lang)} className={styles.footerLink} data-cy="footer-nav-partners">
              {t('nav.partners')}
            </Link>
            <Link to={paths.blog(lang)} className={styles.footerLink} data-cy="footer-nav-blog">
              {t('nav.blog')}
            </Link>
          </nav>
          <LegalLinks className={styles.footerLinks} data-cy="footer-legal">
            <CookieSettingsButton className={styles.footerLink} />
          </LegalLinks>
          <span className={styles.copyright}>{t('common.copyright')}</span>
        </footer>
      </div>
      <BottomTabBar session={session} onLogout={onLogout} />
      <ConsentBanner aboveTabBar />
    </div>
  );
}
