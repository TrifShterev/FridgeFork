import { useLayoutEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, NavLink } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Avatar, type AvatarKind } from '../Avatar/Avatar';
import { Button } from '../Button/Button';
import { ButtonLink } from '../Button/ButtonLink';
import { LanguageSwitcher } from '../LanguageSwitcher/LanguageSwitcher';
import { LockIcon } from '../Icon/icons';
import { Logo } from '../Logo/Logo';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './Header.module.css';

export interface HeaderAvatar {
  kind: AvatarKind;
  presetId?: string | null;
  url?: string | null;
}

export interface HeaderUser {
  displayName: string;
  /** The chosen avatar. Without it the first letter of the name is shown. */
  avatar?: HeaderAvatar;
  /** Shows the Admin link. */
  isAdmin?: boolean;
  /** Shows the Company link (a CompanyAdmin of an organization). */
  canManageCompany?: boolean;
  /** Shows the plans link (false for Premium and staff; shown when unset). */
  showPlans?: boolean;
  /** Shows the My recipes link (every signed-in user can submit recipes). */
  canSubmitRecipes?: boolean;
}

export interface HeaderProps {
  /** Signed-in user (shows the avatar) or null for guests (shows Log in / Sign up). */
  user: HeaderUser | null;
  /** Shows a Log out button next to the avatar. */
  onLogout?: () => void;
}

/**
 * App header. Desktop: logo, main navigation, language switcher and account actions.
 * At 768 px and below only the logo and language switcher remain; navigation moves to BottomTabBar.
 */
export function Header({ user, onLogout }: HeaderProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const headerRef = useRef<HTMLElement>(null);

  // The nav can wrap onto a second row in longer languages, so the real height is published as --ff-header-height
  // for everything that sits below the sticky header (anchor scroll margins, sticky columns).
  useLayoutEffect(() => {
    const header = headerRef.current;
    if (!header) return;
    const root = document.documentElement;
    const publish = () => {
      root.style.setProperty('--ff-header-height', `${Math.ceil(header.getBoundingClientRect().height)}px`);
    };
    publish();
    const observer = new ResizeObserver(publish);
    observer.observe(header);
    return () => {
      observer.disconnect();
      root.style.removeProperty('--ff-header-height');
    };
  }, []);

  return (
    <header ref={headerRef} className={styles.header} data-cy="header">
      <div className={styles.inner}>
        <Logo to={paths.home(lang)} data-cy="header-logo" />
        <nav aria-label={t('nav.main')} className={styles.nav} data-cy="header-nav">
          <NavLink to={paths.fridge(lang)} className={styles.navLink} data-cy="header-nav-fridge">
            {t('nav.fridge')}
          </NavLink>
          <NavLink to={paths.recipes(lang)} className={styles.navLink} data-cy="header-nav-recipes">
            {t('nav.recipes')}
          </NavLink>
          <NavLink to={paths.search(lang)} className={styles.navLink} data-cy="header-nav-search">
            {t('nav.search')}
            {user ? null : (
              <>
                <LockIcon size={14} className={styles.lock} />
                <VisuallyHidden>{t('nav.searchLocked')}</VisuallyHidden>
              </>
            )}
          </NavLink>
          {user ? (
            <NavLink to={paths.dashboard(lang)} className={styles.navLink} data-cy="header-nav-dashboard">
              {t('nav.dashboard')}
            </NavLink>
          ) : null}
          {user?.canSubmitRecipes ? (
            <NavLink to={paths.myRecipes(lang)} className={styles.navLink} data-cy="header-nav-my-recipes">
              {t('nav.myRecipes')}
            </NavLink>
          ) : null}
          {user?.showPlans === false ? null : (
            <NavLink to={paths.pro(lang)} className={styles.navLink} data-cy="header-nav-pro">
              {t('nav.pro')}
            </NavLink>
          )}
          {user?.canManageCompany ? (
            <NavLink to={paths.company(lang)} className={styles.navLink} data-cy="header-nav-company">
              {t('nav.company')}
            </NavLink>
          ) : null}
          {user?.isAdmin ? (
            <NavLink to={paths.admin(lang)} className={styles.navLink} data-cy="header-nav-admin">
              {t('nav.admin')}
            </NavLink>
          ) : null}
        </nav>
        <div className={styles.end}>
          <LanguageSwitcher data-cy="header-lang" />
          {user ? (
            <>
              <Link to={paths.account(lang)} className={styles.avatar} aria-label={t('nav.account')} data-cy="header-avatar">
                <Avatar
                  kind={user.avatar?.kind ?? 'none'}
                  presetId={user.avatar?.presetId}
                  url={user.avatar?.url}
                  name={user.displayName}
                  size="md"
                  decorative
                />
              </Link>
              {onLogout ? (
                <Button variant="outline" size="sm" onClick={onLogout} data-cy="header-logout">
                  {t('nav.logout')}
                </Button>
              ) : null}
            </>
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
