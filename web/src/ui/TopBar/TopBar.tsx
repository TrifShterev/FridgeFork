import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../Button/ButtonLink';
import { SearchIcon } from '../Icon/icons';
import { LanguageSwitcher } from '../LanguageSwitcher/LanguageSwitcher';
import { Logo } from '../Logo/Logo';
import type { NavSession } from '../nav/navSession';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import { AvatarMenu } from './AvatarMenu';
import styles from './TopBar.module.css';

export interface TopBarProps {
  session: NavSession;
  onLogout: () => void;
}

/**
 * The top bar of the app pages. Desktop: a global search pill, the language switcher and the avatar menu (or Log in and
 * Sign up for guests). At 768px and below the search pill goes away (the tab bar has Search) and the logo appears.
 */
export function TopBar({ session, onLogout }: TopBarProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const inputId = useId();
  const [text, setText] = useState('');

  const submit = (event: SyntheticEvent<HTMLFormElement>) => {
    event.preventDefault();
    const query = text.trim();
    void navigate(query === '' ? paths.search(lang) : `${paths.search(lang)}?q=${encodeURIComponent(query)}`);
  };

  return (
    <header className={styles.bar} data-cy="header">
      <Logo to={paths.home(lang)} className={styles.logo} data-cy="header-logo" />
      <form role="search" aria-label={t('nav.searchLabel')} className={styles.search} onSubmit={submit} data-cy="header-search">
        <label htmlFor={inputId} className={styles.searchLabel}>
          <VisuallyHidden>{t('nav.searchLabel')}</VisuallyHidden>
          <SearchIcon size={20} className={styles.searchIcon} />
        </label>
        <input
          id={inputId}
          type="search"
          name="q"
          value={text}
          onChange={(event) => {
            setText(event.target.value);
          }}
          placeholder={t('nav.searchPlaceholder')}
          autoComplete="off"
          enterKeyHint="search"
          className={styles.searchInput}
          data-cy="header-search-input"
        />
        <button type="submit" className={styles.searchSubmit} data-cy="header-search-submit">
          {t('nav.searchSubmit')}
        </button>
      </form>
      <div className={styles.end}>
        <LanguageSwitcher data-cy="header-lang" />
        {session.pending ? (
          <span className={styles.pending} aria-hidden="true" data-cy="header-pending" />
        ) : session.signedIn ? (
          <AvatarMenu session={session} onLogout={onLogout} />
        ) : (
          <div className={styles.auth}>
            <ButtonLink to={paths.login(lang)} variant="ghost" data-cy="header-login">
              {t('nav.login')}
            </ButtonLink>
            <ButtonLink to={paths.signup(lang)} variant="primary" className={styles.signup} data-cy="header-signup">
              {t('nav.signup')}
            </ButtonLink>
          </div>
        )}
      </div>
    </header>
  );
}
