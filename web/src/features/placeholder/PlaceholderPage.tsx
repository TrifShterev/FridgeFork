import { useTranslation } from 'react-i18next';
import { useMatches } from 'react-router';
import { paths } from '../../app/paths';
import styles from '../../app/StatusPage.module.css';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { isPlaceholderHandle } from './handle';

/** Stand-in for screens built in later phases, so navigation works end to end. */
export function PlaceholderPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const handle = useMatches().findLast((match) => isPlaceholderHandle(match.handle))?.handle;
  const title = isPlaceholderHandle(handle) ? t(handle.titleKey) : t('placeholder.title');

  return (
    <section className={styles.page} aria-labelledby="placeholder-title" data-cy="placeholder">
      <p className={styles.eyebrow}>{t('placeholder.title')}</p>
      <h1 id="placeholder-title" className={styles.title} data-cy="placeholder-title">
        {title}
      </h1>
      <p className={styles.body}>{t('placeholder.body')}</p>
      <ButtonLink to={paths.home(lang)} variant="dark" size="lg" data-cy="placeholder-home">
        {t('placeholder.home')}
      </ButtonLink>
    </section>
  );
}
