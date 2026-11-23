import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { switchLanguageHref } from '../../blog/links';
import { useLanguage } from '../../i18n/useLanguage';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import { cx } from '../cx';
import styles from './LanguageSwitcher.module.css';
import { useAvailableLanguages } from './useAvailableLanguages';

export interface LanguageSwitcherProps {
  /**
   * short = a dropdown with the current code (EN ▾) that opens EN · English / BG · Български / FI · Suomi (header),
   * long = English/Български/Suomi inline (footer, auth screen).
   */
  variant?: 'short' | 'long';
  /** White background instead of the page colour. */
  onSurface?: boolean;
  className?: string;
  /**
   * Root selector. The links are `${data-cy}-${lang}`; the short variant also has the toggle
   * `${data-cy}-toggle` and the panel `${data-cy}-panel` (default "lang-switch").
   */
  'data-cy'?: string;
}

/**
 * Language links that keep the current page: /en/recipes/x → /fi/recipes/x (also the query string and #hash).
 * They are links (not buttons) so each language version has its own URL.
 */
export function LanguageSwitcher({ variant = 'short', onSurface = false, className, 'data-cy': dataCy = 'lang-switch' }: LanguageSwitcherProps) {
  return variant === 'short' ? (
    <LanguageDropdown onSurface={onSurface} className={className} data-cy={dataCy} />
  ) : (
    <LanguageInline onSurface={onSurface} className={className} data-cy={dataCy} />
  );
}

interface InnerProps {
  onSurface: boolean;
  className: string | undefined;
  'data-cy': string;
}

/** The inline variant: every language is visible. */
function LanguageInline({ onSurface, className, 'data-cy': dataCy }: InnerProps) {
  const { t } = useTranslation();
  const current = useLanguage();
  const { pathname, search, hash } = useLocation();
  const languages = useAvailableLanguages(pathname, current);

  return (
    <div role="group" aria-label={t('nav.language')} className={cx(styles.group, styles.long, onSurface && styles.onSurface, className)} data-cy={dataCy}>
      {languages.map((lang) => (
        <Link
          key={lang}
          to={switchLanguageHref(pathname, search, hash, lang)}
          lang={lang}
          hrefLang={lang}
          aria-current={lang === current ? 'true' : undefined}
          className={styles.option}
          data-cy={`${dataCy}-${lang}`}
        >
          {t(`language.${lang}`)}
        </Link>
      ))}
    </div>
  );
}

/**
 * The dropdown variant (a disclosure): a toggle with the current code and a panel of links.
 * The panel stays in the DOM while closed (hidden), so the links are always crawlable.
 * It closes on a link click, Escape (focus returns to the toggle), a pointer press or focus outside, and on navigation.
 */
function LanguageDropdown({ onSurface, className, 'data-cy': dataCy }: InnerProps) {
  const { t } = useTranslation();
  const current = useLanguage();
  const { pathname, search, hash, key } = useLocation();
  const languages = useAvailableLanguages(pathname, current);
  const panelId = useId();
  const rootRef = useRef<HTMLDivElement>(null);
  const toggleRef = useRef<HTMLButtonElement>(null);
  // Open is tied to the navigation it was opened on, so any route change closes it without an effect.
  const [openKey, setOpenKey] = useState<string | null>(null);
  const open = openKey === key;

  useEffect(() => {
    if (!open) return;
    const closeWhenOutside = (event: Event) => {
      if (event.target instanceof Node && !rootRef.current?.contains(event.target)) setOpenKey(null);
    };
    document.addEventListener('pointerdown', closeWhenOutside);
    document.addEventListener('focusin', closeWhenOutside);
    return () => {
      document.removeEventListener('pointerdown', closeWhenOutside);
      document.removeEventListener('focusin', closeWhenOutside);
    };
  }, [open]);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'Escape' && open) {
      event.stopPropagation();
      setOpenKey(null);
      toggleRef.current?.focus();
    }
  };

  // The Escape handler on the wrapper only enhances the keyboard behaviour of the toggle and links inside.
  return (
    <div ref={rootRef} className={cx(styles.dropdown, className)} onKeyDown={onKeyDown} data-cy={dataCy}>
      <button
        ref={toggleRef}
        type="button"
        className={cx(styles.toggle, onSurface && styles.onSurface)}
        aria-expanded={open}
        aria-controls={panelId}
        onClick={() => {
          setOpenKey(open ? null : key);
        }}
        data-cy={`${dataCy}-toggle`}
      >
        <span>{current.toUpperCase()}</span>
        <VisuallyHidden>{` ${t(`language.${current}`)} – ${t('nav.language')}`}</VisuallyHidden>
      </button>
      <ul id={panelId} className={styles.panel} hidden={!open} aria-label={t('nav.language')} data-cy={`${dataCy}-panel`}>
        {languages.map((lang) => (
          <li key={lang}>
            <Link
              to={switchLanguageHref(pathname, search, hash, lang)}
              lang={lang}
              hrefLang={lang}
              aria-current={lang === current ? 'true' : undefined}
              className={styles.item}
              onClick={() => {
                setOpenKey(null);
              }}
              data-cy={`${dataCy}-${lang}`}
            >
              {`${lang.toUpperCase()} · ${t(`language.${lang}`)}`}
            </Link>
          </li>
        ))}
      </ul>
    </div>
  );
}
