import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, NavLink, useLocation } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../Button/ButtonLink';
import { MoreIcon } from '../Icon/icons';
import { LanguageSwitcher } from '../LanguageSwitcher/LanguageSwitcher';
import { Logo } from '../Logo/Logo';
import { Modal } from '../Modal/Modal';
import { useHubLinks } from '../nav/hubLinks';
import type { NavSession } from '../nav/navSession';
import { AvatarMenu } from '../TopBar/AvatarMenu';
import styles from './PublicHeader.module.css';

export interface PublicHeaderProps {
  session: NavSession;
  onLogout: () => void;
}

/**
 * The top header of the public pages (landing, auth, legal, about, contact, blog, hubs, SnapMyFridge). Wide screens show the
 * navigation inline; below 1024px it moves into a menu sheet. At 768px and below only the logo, Log in and the menu button
 * stay in the bar (a signed-in user sees the avatar instead of Log in). Public pages have no tab bar.
 */
export function PublicHeader({ session, onLogout }: PublicHeaderProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const hubs = useHubLinks(lang);
  const { pathname } = useLocation();
  const onHub = /^\/(bg|en|fi)\/recipes\/(cuisine|course)\//.test(pathname);
  const [menuOpen, setMenuOpen] = useState(false);

  const links = [
    { key: 'fridge', to: paths.fridge(lang), label: t('nav.fridge') },
    { key: 'recipes', to: paths.recipes(lang), label: t('nav.recipes'), end: true },
    { key: 'diets', to: paths.diets(lang), label: t('nav.diets') },
    { key: 'hubs', to: hubs.cuisine, label: t('nav.recipesHubs') },
    { key: 'blog', to: paths.blog(lang), label: t('nav.blog') },
    { key: 'pro', to: paths.pro(lang), label: t('nav.pro') },
  ] as const;

  return (
    <header className={styles.header} data-cy="header">
      <div className={styles.inner}>
        <Logo to={paths.home(lang)} data-cy="header-logo" />
        <nav aria-label={t('nav.main')} className={styles.nav} data-cy="header-nav">
          {links.map((link) =>
            link.key === 'hubs' ? (
              // The hubs link points at one cuisine, but every cuisine and course hub is "Recipes": mark it current by route, not by href.
              <Link key={link.key} to={link.to} className={styles.navLink} aria-current={onHub ? 'page' : undefined} data-cy="header-nav-hubs">
                {link.label}
              </Link>
            ) : (
              <NavLink key={link.key} to={link.to} end={'end' in link} className={styles.navLink} data-cy={`header-nav-${link.key}`}>
                {link.label}
              </NavLink>
            ),
          )}
        </nav>
        <div className={styles.end}>
          <LanguageSwitcher className={styles.lang} data-cy="header-lang" />
          {session.signedIn ? (
            <AvatarMenu session={session} onLogout={onLogout} />
          ) : (
            <div className={styles.auth}>
              <ButtonLink to={paths.login(lang)} variant="ghost" className={styles.login} data-cy="header-login">
                {t('nav.login')}
              </ButtonLink>
              <ButtonLink to={paths.signup(lang)} variant="primary" className={styles.signup} data-cy="header-signup">
                {t('nav.signup')}
              </ButtonLink>
            </div>
          )}
          <button
            type="button"
            className={styles.menuButton}
            aria-haspopup="dialog"
            aria-expanded={menuOpen}
            aria-label={t('nav.openMenu')}
            onClick={() => {
              setMenuOpen(true);
            }}
            data-cy="public-menu-open"
          >
            <MoreIcon />
          </button>
        </div>
      </div>
      <Modal
        open={menuOpen}
        onClose={() => {
          setMenuOpen(false);
        }}
        title={t('nav.publicMenu')}
        data-cy="public-menu"
      >
        <nav aria-label={t('nav.main')}>
          <ul className={styles.sheetList} data-cy="public-menu-list">
            {links.map((link) => (
              <li key={link.key}>
                <Link
                  to={link.to}
                  className={styles.sheetLink}
                  onClick={() => {
                    setMenuOpen(false);
                  }}
                  data-cy={`public-menu-${link.key}`}
                >
                  {link.label}
                </Link>
              </li>
            ))}
            {session.signedIn ? null : (
              <li>
                <Link
                  to={paths.signup(lang)}
                  className={styles.sheetLink}
                  onClick={() => {
                    setMenuOpen(false);
                  }}
                  data-cy="public-menu-signup"
                >
                  {t('nav.signup')}
                </Link>
              </li>
            )}
          </ul>
        </nav>
        <LanguageSwitcher variant="long" className={styles.sheetLang} data-cy="public-menu-lang" />
      </Modal>
    </header>
  );
}
