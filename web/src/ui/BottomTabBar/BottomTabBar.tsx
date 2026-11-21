import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { NavLink, useLocation } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../Button/Button';
import { DiceIcon, FridgeIcon, HomeIcon, LockIcon, MoreIcon, SearchIcon } from '../Icon/icons';
import { Modal } from '../Modal/Modal';
import { lockFor, type NavKey, type NavSession } from '../nav/navSession';
import styles from './BottomTabBar.module.css';

export interface BottomTabBarProps {
  session: NavSession;
  onLogout: () => void;
}

interface MoreLink {
  to: string;
  label: string;
  cy: string;
  /** The destination needs more than the visitor's plan has (signed-in users only; guests do not see these). */
  locked?: boolean;
}

/**
 * Mobile floating tab bar (AppLayout; shown at 768px and below). Five tabs: Home, Fridge, Suggestions, Search and
 * More. The More sheet holds everything else the user can reach. It is a native dialog, so it traps focus, closes on
 * Escape and returns focus to the More tab.
 */
export function BottomTabBar({ session, onLogout }: BottomTabBarProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { pathname } = useLocation();
  const [moreOpen, setMoreOpen] = useState(false);

  const gated = (key: NavKey, link: MoreLink): MoreLink[] => {
    const lock = lockFor(key, session);
    if (lock === 'guest') return [];
    return [lock === 'plan' ? { ...link, locked: true } : link];
  };

  const links: MoreLink[] = [
    ...(session.signedIn
      ? [
          { to: paths.dashboard(lang), label: t('nav.dashboard'), cy: 'more-dashboard' },
          ...gated('planner', { to: paths.kitchen(lang, 'planner'), label: t('nav.planner'), cy: 'more-planner' }),
          ...gated('cookbooks', { to: paths.kitchen(lang, 'cookbooks'), label: t('nav.cookbooks'), cy: 'more-cookbooks' }),
          ...gated('shopping-list', { to: paths.shoppingList(lang), label: t('nav.shoppingList'), cy: 'more-shopping-list' }),
          { to: paths.account(lang), label: t('nav.account'), cy: 'more-account' },
          ...(session.showPlans ? [{ to: paths.pro(lang), label: t('nav.pro'), cy: 'more-pro' }] : []),
          ...gated('my-recipes', { to: paths.myRecipes(lang), label: t('nav.myRecipes'), cy: 'more-my-recipes' }),
          ...(session.canSnapFridge ? [{ to: paths.snapHistory(lang), label: t('nav.snapHistory'), cy: 'more-snap-history' }] : []),
        ]
      : [
          { to: paths.signup(lang), label: t('nav.signup'), cy: 'more-signup' },
          { to: paths.login(lang), label: t('nav.login'), cy: 'more-login' },
          { to: paths.pro(lang), label: t('nav.pro'), cy: 'more-pro' },
        ]),
    { to: paths.diets(lang), label: t('nav.diets'), cy: 'more-diets' },
    { to: paths.about(lang), label: t('nav.about'), cy: 'more-about' },
    { to: paths.blog(lang), label: t('nav.blog'), cy: 'more-blog' },
    ...(session.canManageCompany ? [{ to: paths.company(lang), label: t('nav.company'), cy: 'more-company' }] : []),
    ...(session.isAdmin ? [{ to: paths.admin(lang), label: t('nav.admin'), cy: 'more-admin' }] : []),
  ];
  // The More tab is the current one on every page that only the sheet links to.
  const moreCurrent = links.some((link) => {
    const base = link.to.split('?')[0] ?? '';
    return pathname === base || pathname.startsWith(`${base}/`);
  });

  return (
    <nav aria-label={t('nav.main')} className={styles.bar} data-cy="tabbar">
      <NavLink to={paths.home(lang)} end className={styles.tab} data-cy="tabbar-home">
        <HomeIcon />
        <span>{t('tabs.home')}</span>
      </NavLink>
      <NavLink to={paths.fridge(lang)} className={styles.tab} data-cy="tabbar-fridge">
        <FridgeIcon />
        <span>{t('tabs.fridge')}</span>
      </NavLink>
      <NavLink to={paths.recipes(lang)} end className={styles.tab} data-cy="tabbar-recipes">
        <DiceIcon size={22} />
        <span>{t('tabs.recipes')}</span>
      </NavLink>
      <NavLink to={paths.search(lang)} className={styles.tab} data-cy="tabbar-search">
        <SearchIcon />
        <span>{t('tabs.search')}</span>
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
        <span>{t('tabs.more')}</span>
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
                {link.locked === true ? (
                  <>
                    <LockIcon size={14} className={styles.moreLock} />
                    <span className={styles.srOnly}>{`, ${t('nav.lockedPlan')}`}</span>
                  </>
                ) : null}
              </NavLink>
            </li>
          ))}
        </ul>
        {session.signedIn ? (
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
