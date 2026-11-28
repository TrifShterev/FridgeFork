import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useSearchParams } from 'react-router';
import { GATE_REASONS, paths, type GateReason } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { LockIcon } from '../../ui/Icon/icons';
import { safeNext } from '../auth/safeNext';
import styles from './ProGateBanner.module.css';

function toReason(value: string | null): GateReason | null {
  return GATE_REASONS.find((reason) => reason === value) ?? null;
}

/** `?next=` as a query string for the login and sign-up links ('' when there is none or it is not a safe path). */
function nextQuery(next: string | null): string {
  return next === null ? '' : `?${new URLSearchParams({ next }).toString()}`;
}

/**
 * The welcome at the top of the plans page for a guest stopped by a gate (`?gate=search|spin|save|print`):
 * a friendly "log in first" with the reason, and Log in / Sign up buttons that carry `next` so the guest lands back
 * where they were (a pending save is replayed after login).
 */
export function ProGateBanner() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [searchParams] = useSearchParams();
  const gate = toReason(searchParams.get('gate'));
  if (gate === null) return null;
  const query = nextQuery(safeNext(searchParams.get('next'), lang));

  return (
    <section className={styles.banner} aria-labelledby="pro-gate-title" data-cy="pro-gate">
      <span className={styles.icon} aria-hidden="true">
        <LockIcon size={24} />
      </span>
      <div className={styles.text}>
        <h2 id="pro-gate-title" className={styles.title} data-cy="pro-gate-title">
          {t('proGate.title')}
        </h2>
        <p className={styles.body} data-cy="pro-gate-body">
          {t(`proGate.reason.${gate}`)}
        </p>
        <p className={styles.note}>{t('proGate.free')}</p>
        {gate === 'spin' ? <BlogLink article={BLOG_ARTICLE.whatToEatTonight} textKey="blogLinks.spinWhat" data-cy="pro-gate-blog-link" /> : null}
      </div>
      <div className={styles.actions}>
        <ButtonLink to={`${paths.login(lang)}${query}`} variant="primary" size="lg" data-cy="pro-gate-login">
          {t('nav.login')}
        </ButtonLink>
        <ButtonLink to={`${paths.signup(lang)}${query}`} variant="outline" size="lg" data-cy="pro-gate-signup">
          {t('proGate.signup')}
        </ButtonLink>
      </div>
    </section>
  );
}
