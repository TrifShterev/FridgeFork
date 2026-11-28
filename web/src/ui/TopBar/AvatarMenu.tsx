import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Avatar } from '../Avatar/Avatar';
import type { NavSession } from '../nav/navSession';
import styles from './TopBar.module.css';

export interface AvatarMenuProps {
  session: NavSession;
  onLogout: () => void;
}

/**
 * The signed-in user's avatar with its menu (Account, Plans, Log out). A menu button: Enter, Space or the down arrow
 * opens it and moves focus to the first item; arrows, Home and End move between items; Escape closes it and returns
 * focus to the button; Tab or a click outside closes it.
 */
export function AvatarMenu({ session, onLogout }: AvatarMenuProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const menuId = useId();
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const menuRef = useRef<HTMLDivElement>(null);

  const items = (): HTMLElement[] => Array.from(menuRef.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? []);

  useEffect(() => {
    if (!open) return;
    items()[0]?.focus();
    const closeWhenOutside = (event: Event) => {
      if (event.target instanceof Node && !rootRef.current?.contains(event.target)) setOpen(false);
    };
    document.addEventListener('pointerdown', closeWhenOutside);
    return () => {
      document.removeEventListener('pointerdown', closeWhenOutside);
    };
  }, [open]);

  const close = (refocus: boolean) => {
    setOpen(false);
    if (refocus) buttonRef.current?.focus();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!open) return;
    const list = items();
    const index = list.findIndex((item) => item === document.activeElement);
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      close(true);
    } else if (event.key === 'ArrowDown') {
      event.preventDefault();
      list[(index + 1) % list.length]?.focus();
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      list[(index - 1 + list.length) % list.length]?.focus();
    } else if (event.key === 'Home') {
      event.preventDefault();
      list[0]?.focus();
    } else if (event.key === 'End') {
      event.preventDefault();
      list.at(-1)?.focus();
    } else if (event.key === 'Tab') {
      setOpen(false);
    }
  };

  const badge = session.planBadge === null ? undefined : t(session.planBadge === 'pro' ? 'nav.planPro' : 'nav.planPremium');

  // WCAG 2.5.3: the name starts with the visible text (the initial, when no photo is shown, then the plan badge).
  const shownInitial = (session.avatar?.kind ?? 'none') === 'none' ? (session.displayName.trim().charAt(0).toUpperCase()) : '';
  const buttonLabel = [shownInitial, badge ?? '', t('nav.accountMenu')].filter((part) => part !== '').join(' ');

  // The wrapper only forwards keys that belong to the menu button and its items.
  return (
    <div ref={rootRef} className={styles.menuRoot} onKeyDown={onKeyDown}>
      <button
        ref={buttonRef}
        type="button"
        className={styles.avatarButton}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        aria-label={buttonLabel}
        onClick={() => {
          setOpen((value) => !value);
        }}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}
        data-cy="header-avatar"
      >
        <Avatar
          kind={session.avatar?.kind ?? 'none'}
          presetId={session.avatar?.presetId}
          url={session.avatar?.url}
          name={session.displayName}
          size="md"
          decorative
          {...(badge === undefined ? {} : { planBadge: badge })}
          data-cy="header-avatar-image"
        />
      </button>
      {open ? (
        <div ref={menuRef} id={menuId} role="menu" aria-label={t('nav.accountMenu')} className={styles.menu} data-cy="header-menu">
          <Link
            to={paths.account(lang)}
            role="menuitem"
            className={styles.menuItem}
            onClick={() => {
              close(false);
            }}
            data-cy="header-menu-account"
          >
            {t('nav.account')}
          </Link>
          {session.showPlans ? (
            <Link
              to={paths.pro(lang)}
              role="menuitem"
              className={styles.menuItem}
              onClick={() => {
                close(false);
              }}
              data-cy="header-menu-pro"
            >
              {t('nav.pro')}
            </Link>
          ) : null}
          <button
            type="button"
            role="menuitem"
            className={styles.menuItem}
            onClick={() => {
              close(false);
              onLogout();
            }}
            data-cy="header-logout"
          >
            {t('nav.logout')}
          </button>
        </div>
      ) : null}
    </div>
  );
}
