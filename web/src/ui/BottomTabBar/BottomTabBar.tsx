import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink, useLocation } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { FridgeIcon, ForkIcon, HomeIcon, MoreIcon, SearchIcon } from '../Icon/icons';
import { Modal } from '../Modal/Modal';
import { Button } from '../Button/Button';
import styles from './BottomTabBar.module.css';

export interface BottomTabBarUser {
  isAdmin: boolean;
  /** A CompanyAdmin: the More sheet lists the Company area. */
  canManageCompany?: boolean;
  showPlans: boolean;
  canSubmitRecipes: boolean;
  canSnapFridge: boolean;
}

export interface BottomTabBarProps {
  /** The signed-in user's links for the More sheet, or null for a guest (Sign up / Log in are listed instead). */
  user: BottomTabBarUser | null;
  onLogout?: () => void;
}

/** Mobile bottom navigation (rendered always, visible only at 768 px and below). The last tab opens the More sheet. */
export function BottomTabBar({ user, onLogout }: BottomTabBarProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { pathname } = useLocation();
  const [moreOpen, setMoreOpen] = useState(false);

  const links: { to: string; label: string; cy: string }[] = [
    ...(user
      ? [
          { to: paths.dashboard(lang), label: t('nav.dashboard'), cy: 'more-dashboard' },
          { to: paths.account(lang), label: t('nav.account'), cy: 'more-account' },
          ...(user.showPlans ? [{ to: paths.pro(lang), label: t('nav.pro'), cy: 'more-pro' }] : []),
          ...(user.canSubmitRecipes ? [{ to: paths.myRecipes(lang), label: t('nav.myRecipes'), cy: 'more-my-recipes' }] : []),
          ...(user.canSnapFridge ? [{ to: paths.snapHistory(lang), label: t('nav.snapHistory'), cy: 'more-snap-history' }] : []),
          ...(user.canManageCompany ? [{ to: paths.company(lang), label: t('nav.company'), cy: 'more-company' }] : []),
          ...(user.isAdmin ? [{ to: paths.admin(lang), label: t('nav.admin'), cy: 'more-admin' }] : []),
        ]
      : [
          { to: paths.signup(lang), label: t('nav.signup'), cy: 'more-signup' },
          { to: paths.login(lang), label: t('nav.login'), cy: 'more-login' },
          { to: paths.pro(lang), label: t('nav.pro'), cy: 'more-pro' },
        ]),
    { to: paths.diets(lang), label: t('nav.diets'), cy: 'more-diets' },
    { to: paths.about(lang), label: t('nav.about'), cy: 'more-about' },
  ];
  // The More tab is the current one on every page that only the sheet links to.
  const moreCurrent = links.some((link) => pathname === link.to.split('?')[0] || pathname.startsWith(`${link.to.split('?')[0] ?? ''}/`));

  return (
    <nav aria-label={t('nav.main')} className={styles.bar} data-cy="tabbar">
      <NavLink to={paths.home(lang)} end className={styles.tab} data-cy="tabbar-home">
        <HomeIcon />
        {t('tabs.home')}
      </NavLink>
      <NavLink to={paths.fridge(lang)} className={styles.tab} data-cy="tabbar-fridge">
        <FridgeIcon />
        {t('tabs.fridge')}
      </NavLink>
      <NavLink to={paths.recipes(lang)} end className={styles.tab} data-cy="tabbar-recipes">
        <ForkIcon />
        {t('tabs.recipes')}
      </NavLink>
      <NavLink to={paths.search(lang)} className={styles.tab} data-cy="tabbar-search">
        <SearchIcon />
        {t('tabs.search')}
      </NavLink>
      <button
        type="button"
        className={styles.tab}
        aria-haspopup="dialog"
        aria-expanded={moreOpen}
        aria-current={moreCurrent ? 'page' : undefined}
        onClick={() => {
          setMoreOpen(true);
        }}
        data-cy="tabbar-more"
      >
        <MoreIcon />
        {t('tabs.more')}
      </button>
      <Modal
        open={moreOpen}
        onClose={() => {
          setMoreOpen(false);
        }}
        title={t('more.title')}
        data-cy="more-sheet"
      >
        <ul className={styles.moreList} data-cy="more-list">
          {links.map((link) => (
            <li key={link.cy}>
              <NavLink
                to={link.to}
                className={styles.moreLink}
                onClick={() => {
                  setMoreOpen(false);
                }}
                data-cy={link.cy}
              >
                {link.label}
              </NavLink>
            </li>
          ))}
        </ul>
        {user && onLogout ? (
          <Button
            variant="outline"
            size="lg"
            block
            onClick={() => {
              setMoreOpen(false);
              onLogout();
            }}
            data-cy="more-logout"
          >
            {t('nav.logout')}
          </Button>
        ) : null}
      </Modal>
    </nav>
  );
}
