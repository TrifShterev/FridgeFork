import { useTranslation } from 'react-i18next';
import { Link, NavLink } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../Button/ButtonLink';
import { LanguageSwitcher } from '../LanguageSwitcher/LanguageSwitcher';
import { Logo } from '../Logo/Logo';
import styles from './Header.module.css';

export interface HeaderUser {
  displayName: string;
}

export interface HeaderProps {
  /** Signed-in user (shows the avatar) or null for guests (shows Log in / Sign up). */
  user: HeaderUser | null;
}

/**
 * App header. Desktop: logo, main navigation, language switcher and account actions.
 * At 768 px and below only the logo and language switcher remain; navigation moves to BottomTabBar.
 */
export function Header({ user }: HeaderProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const initial = user?.displayName.trim().charAt(0).toUpperCase() ?? '';

  return (
    <header className={styles.header} data-cy="header">
      <div className={styles.inner}>
        <Logo to={paths.home(lang)} data-cy="header-logo" />
        <nav aria-label={t('nav.main')} className={styles.nav} data-cy="header-nav">
          <NavLink to={paths.fridge(lang)} className={styles.navLink} data-cy="header-nav-fridge">
            {t('nav.fridge')}
          </NavLink>
          <NavLink to={paths.recipes(lang)} className={styles.navLink} data-cy="header-nav-recipes">
            {t('nav.recipes')}
          </NavLink>
          <NavLink to={paths.dashboard(lang)} className={styles.navLink} data-cy="header-nav-dashboard">
            {t('nav.dashboard')}
          </NavLink>
        </nav>
        <div className={styles.end}>
          <LanguageSwitcher data-cy="header-lang" />
          {user ? (
            <Link to={paths.dashboard(lang)} className={styles.avatar} aria-label={t('nav.account')} data-cy="header-avatar">
              <span aria-hidden="true">{initial}</span>
            </Link>
          ) : (
            <div className={styles.auth}>
              <ButtonLink to={paths.login(lang)} variant="outline" data-cy="header-login">
                {t('nav.login')}
              </ButtonLink>
              <ButtonLink to={paths.signup(lang)} variant="primary" data-cy="header-signup">
                {t('nav.signup')}
              </ButtonLink>
            </div>
          )}
        </div>
      </div>
    </header>
  );
}
