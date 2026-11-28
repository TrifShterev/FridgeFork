import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { cx } from '../cx';
import {
  BookIcon,
  CalendarIcon,
  CameraIcon,
  CartIcon,
  ChefHatIcon,
  DiceIcon,
  FridgeIcon,
  HomeIcon,
  LeafIcon,
  LockIcon,
  PenIcon,
  SearchIcon,
  ShieldIcon,
} from '../Icon/icons';
import { Logo } from '../Logo/Logo';
import { isNavActive, lockFor, pathWithoutLang, type NavKey, type NavSession } from '../nav/navSession';
import styles from './SidebarNav.module.css';

export interface SidebarNavProps {
  session: NavSession;
}

const ICON_SIZE = 20;

function iconFor(key: NavKey): ReactNode {
  switch (key) {
    case 'dashboard':
      return <HomeIcon size={ICON_SIZE} />;
    case 'fridge':
      return <FridgeIcon size={ICON_SIZE} />;
    case 'recipes':
      return <DiceIcon size={ICON_SIZE} />;
    case 'search':
      return <SearchIcon size={ICON_SIZE} />;
    case 'planner':
      return <CalendarIcon size={ICON_SIZE} />;
    case 'cookbooks':
      return <BookIcon size={ICON_SIZE} />;
    case 'shopping-list':
      return <CartIcon size={ICON_SIZE} />;
    case 'my-recipes':
      return <PenIcon size={ICON_SIZE} />;
    case 'diets':
      return <LeafIcon size={ICON_SIZE} />;
    case 'company':
      return <ChefHatIcon size={ICON_SIZE} />;
    case 'admin':
      return <ShieldIcon size={ICON_SIZE} />;
  }
}

const COOK: readonly NavKey[] = ['dashboard', 'fridge', 'recipes', 'search'];
const ORGANISE: readonly NavKey[] = ['planner', 'cookbooks', 'shopping-list', 'my-recipes', 'diets'];

/**
 * The desktop sidebar (AppLayout): logo, nine destinations in two groups (Cook, Organise), staff entries, the
 * SnapMyFridge teaser, the quote card and the footer links. At 769 to 1023px it is a 76px icon rail (labels become
 * tooltips and accessible names); at 768px and below it is hidden and the tab bar takes over.
 */
export function SidebarNav({ session }: SidebarNavProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { pathname, search } = useLocation();
  const here = { pathname, search, lang, signedIn: session.signedIn };
  const onSnap = pathWithoutLang(pathname, lang).startsWith('/fridge/snap');

  const targetFor = (key: NavKey): string => {
    switch (key) {
      case 'dashboard':
        return paths.home(lang);
      case 'fridge':
        return paths.fridge(lang);
      case 'recipes':
        return paths.recipes(lang);
      case 'search':
        return paths.search(lang);
      case 'planner':
        return paths.kitchen(lang, 'planner');
      case 'cookbooks':
        return paths.kitchen(lang, 'cookbooks');
      case 'shopping-list':
        return paths.shoppingList(lang);
      case 'my-recipes':
        return paths.myRecipes(lang);
      case 'diets':
        return paths.diets(lang);
      case 'company':
        return paths.company(lang);
      case 'admin':
        return paths.admin(lang);
    }
  };

  const labelFor = (key: NavKey): string => {
    switch (key) {
      case 'dashboard':
        return t('nav.dashboard');
      case 'fridge':
        return t('nav.fridge');
      case 'recipes':
        return t('nav.recipes');
      case 'search':
        return t('nav.search');
      case 'planner':
        return t('nav.planner');
      case 'cookbooks':
        return t('nav.cookbooks');
      case 'shopping-list':
        return t('nav.shoppingList');
      case 'my-recipes':
        return t('nav.myRecipes');
      case 'diets':
        return t('nav.diets');
      case 'company':
        return t('nav.company');
      case 'admin':
        return t('nav.admin');
    }
  };

  const renderItem = (key: NavKey) => {
    const lock = lockFor(key, session);
    const label = labelFor(key);
    const active = isNavActive(key, here);
    // A guest who taps a locked item meets the sign-up gate and comes back to the destination afterwards.
    // Search keeps its own gate on the page, as it always did.
    const target = targetFor(key);
    const to = lock === 'guest' && key !== 'search' ? paths.pro(lang, { gate: 'save', next: target }) : target;
    const accessibleName = lock === null ? label : `${label}, ${t(lock === 'guest' ? 'nav.lockedGuest' : 'nav.lockedPlan')}`;
    return (
      <li key={key}>
        <Link
          to={to}
          className={cx(styles.item, active && styles.active)}
          aria-current={active ? 'page' : undefined}
          aria-label={accessibleName}
          data-label={label}
          data-cy={`header-nav-${key}`}
        >
          <span className={styles.icon} aria-hidden="true">
            {iconFor(key)}
          </span>
          <span className={styles.label}>{label}</span>
          {lock === null ? null : <LockIcon size={14} className={styles.lock} />}
        </Link>
      </li>
    );
  };

  const staff: NavKey[] = [...(session.canManageCompany ? (['company'] as const) : []), ...(session.isAdmin ? (['admin'] as const) : [])];

  return (
    <aside className={styles.sidebar} data-cy="sidebar">
      <Logo to={paths.home(lang)} className={styles.logo} data-cy="sidebar-logo" />
      <nav aria-label={t('nav.main')} className={styles.nav} data-cy="header-nav">
        <ul className={styles.group} aria-label={t('nav.groupCook')}>
          {COOK.map(renderItem)}
        </ul>
        <ul className={styles.group} aria-label={t('nav.groupOrganise')}>
          {ORGANISE.map(renderItem)}
        </ul>
        {staff.length > 0 ? (
          <ul className={styles.group} aria-label={t('nav.groupStaff')}>
            {staff.map(renderItem)}
          </ul>
        ) : null}
      </nav>

      {onSnap ? null : (
        <Link to={paths.snap(lang)} className={styles.snap} data-cy="sidebar-snap">
          <span className={styles.snapIcon} aria-hidden="true">
            <CameraIcon size={22} />
          </span>
          <span className={styles.snapText}>
            <span className={styles.snapNote} aria-hidden="true">
              {t('nav.snapNote')}
            </span>
            <span className={styles.snapLabel}>{t('nav.snapLabel')}</span>
          </span>
        </Link>
      )}

      <p className={styles.quote} data-cy="sidebar-quote">
        {t('nav.quote')}
      </p>

      <nav aria-label={t('nav.footerLegal')} className={styles.footerLinks} data-cy="sidebar-footer">
        {session.showPlans ? (
          <Link to={paths.pro(lang)} className={styles.footerLink} data-cy="sidebar-footer-pro">
            {t('nav.pro')}
          </Link>
        ) : null}
        {session.signedIn ? (
          <Link to={paths.account(lang)} className={styles.footerLink} data-cy="sidebar-footer-account">
            {t('nav.account')}
          </Link>
        ) : null}
        <Link to={paths.about(lang)} className={styles.footerLink} data-cy="sidebar-footer-about">
          {t('nav.about')}
        </Link>
        <Link to={paths.contact(lang)} className={styles.footerLink} data-cy="sidebar-footer-contact">
          {t('nav.contact')}
        </Link>
        <Link to={paths.blog(lang)} className={styles.footerLink} data-cy="sidebar-footer-blog">
          {t('nav.blog')}
        </Link>
      </nav>
    </aside>
  );
}
