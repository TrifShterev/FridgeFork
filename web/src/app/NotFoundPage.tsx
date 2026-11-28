import { useTranslation } from 'react-i18next';
import { useLanguage } from '../i18n/useLanguage';
import { OwnTitle } from '../seo/SeoHead';
import { ButtonLink } from '../ui/Button/ButtonLink';
import { paths } from './paths';
import styles from './StatusPage.module.css';
import { StatusBell } from './StatusBell';

/** 404 inside the shell, for any unknown path under a language prefix. */
export function NotFoundPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={styles.page} aria-labelledby="not-found-title" data-cy="not-found">
      <OwnTitle title={`${t('routeTitle.notFound')} · ${t('common.appName')}`} />
      <StatusBell note={t('notFound.note')} />
      <p className={styles.eyebrow}>{t('notFound.eyebrow')}</p>
      <h1 id="not-found-title" className={styles.title} data-cy="not-found-title">
        {t('notFound.title')}
      </h1>
      <p className={styles.body}>{t('notFound.body')}</p>
      <ButtonLink to={paths.home(lang)} variant="primary" size="lg" data-cy="not-found-home">
        {t('notFound.home')}
      </ButtonLink>
    </section>
  );
}
