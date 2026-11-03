import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { LANGUAGES, switchLanguageInPath } from '../../i18n/languages';
import { useLanguage } from '../../i18n/useLanguage';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import { cx } from '../cx';
import styles from './LanguageSwitcher.module.css';

export interface LanguageSwitcherProps {
  /** short = EN/BG/FI (header), long = English/Български/Suomi (auth screen). */
  variant?: 'short' | 'long';
  /** White background instead of the page colour. */
  onSurface?: boolean;
  className?: string;
  /** Group selector. Options: `${data-cy}-${lang}` (default "lang-switch"). */
  'data-cy'?: string;
}

/**
 * Language links that keep the current page: /en/recipes/x → /fi/recipes/x.
 * They are links (not buttons) so each language version has its own URL.
 */
export function LanguageSwitcher({ variant = 'short', onSurface = false, className, 'data-cy': dataCy = 'lang-switch' }: LanguageSwitcherProps) {
  const { t } = useTranslation();
  const current = useLanguage();
  const { pathname, search, hash } = useLocation();

  return (
    <div
      role="group"
      aria-label={t('nav.language')}
      className={cx(styles.group, variant === 'long' && styles.long, onSurface && styles.onSurface, className)}
      data-cy={dataCy}
    >
      {LANGUAGES.map((lang) => {
        const name = t(`language.${lang}`);
        return (
          <Link
            key={lang}
            to={`${switchLanguageInPath(pathname, lang)}${search}${hash}`}
            lang={lang}
            hrefLang={lang}
            aria-current={lang === current ? 'true' : undefined}
            className={styles.option}
            data-cy={`${dataCy}-${lang}`}
          >
            {variant === 'short' ? (
              <>
                <span aria-hidden="true">{lang.toUpperCase()}</span>
                <VisuallyHidden>{`${lang.toUpperCase()} ${name}`}</VisuallyHidden>
              </>
            ) : (
              name
            )}
          </Link>
        );
      })}
    </div>
  );
}
