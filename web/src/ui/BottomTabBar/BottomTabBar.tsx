import { useTranslation } from 'react-i18next';
import { NavLink } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { BookmarkIcon, ForkIcon, FridgeIcon, HomeIcon, LeafIcon, SearchIcon } from '../Icon/icons';
import styles from './BottomTabBar.module.css';

export interface BottomTabBarProps {
  /** Guests see "Log in" on the last tab (to the login page); signed-in users see "Saved" (dashboard). */
  signedIn: boolean;
}

/** Mobile bottom navigation (rendered always, visible only at 768 px and below). */
export function BottomTabBar({ signedIn }: BottomTabBarProps) {
  const { t } = useTranslation();
  const lang = useLanguage();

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
      <NavLink to={paths.recipes(lang)} className={styles.tab} data-cy="tabbar-recipes">
        <ForkIcon />
        {t('tabs.recipes')}
      </NavLink>
      <NavLink to={paths.diets(lang)} className={styles.tab} data-cy="tabbar-diets">
        <LeafIcon />
        {t('tabs.diets')}
      </NavLink>
      <NavLink to={paths.search(lang)} className={styles.tab} data-cy="tabbar-search">
        <SearchIcon />
        {t('tabs.search')}
      </NavLink>
      <NavLink to={signedIn ? paths.dashboard(lang) : paths.login(lang)} className={styles.tab} data-cy="tabbar-saved">
        <BookmarkIcon size={22} />
        {signedIn ? t('tabs.saved') : t('tabs.login')}
      </NavLink>
    </nav>
  );
}
