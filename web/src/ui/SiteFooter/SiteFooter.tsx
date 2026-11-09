import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { SOCIAL_LINKS } from '../../features/contact/contactDetails';
import { LegalLinks } from '../../features/legal/LegalLinks';
import { useLanguage } from '../../i18n/useLanguage';
import { LanguageSwitcher } from '../LanguageSwitcher/LanguageSwitcher';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './SiteFooter.module.css';

/** Footer for every page: brand, About / Contact / Partners, legal links, social links, language and copyright. */
export function SiteFooter() {
  const { t } = useTranslation();
  const lang = useLanguage();

  return (
    <footer className={styles.footer} data-cy="footer">
      <div className={styles.inner}>
        <div className={styles.top}>
          <span className={styles.brand}>{t('common.appName')}</span>
          <nav aria-label={t('site.footer.nav')} className={styles.links} data-cy="footer-nav">
            <Link to={paths.about(lang)} className={styles.link} data-cy="footer-nav-about">
              {t('nav.about')}
            </Link>
            <Link to={paths.contact(lang)} className={styles.link} data-cy="footer-nav-contact">
              {t('nav.contact')}
            </Link>
            <Link to={paths.partners(lang)} className={styles.link} data-cy="footer-nav-partners">
              {t('nav.partners')}
            </Link>
          </nav>
          <LegalLinks className={styles.links} data-cy="footer-legal" />
        </div>

        <div className={styles.second}>
          <section aria-labelledby="footer-social-title" className={styles.social} data-cy="footer-social">
            <h2 id="footer-social-title" className={styles.socialTitle}>
              {t('site.footer.stayConnected')}
            </h2>
            <ul className={styles.socialList}>
              {SOCIAL_LINKS.map((social) => (
                <li key={social.id}>
                  <a
                    href={social.href}
                    target="_blank"
                    rel="noopener noreferrer"
                    className={styles.link}
                    data-cy={`footer-social-${social.id}`}
                  >
                    {social.label}
                    <VisuallyHidden>{t('tags.opensNewTab')}</VisuallyHidden>
                  </a>
                </li>
              ))}
            </ul>
          </section>

          <div className={styles.bottom}>
            <LanguageSwitcher variant="long" onSurface data-cy="footer-lang" />
            <span>{t('common.copyright')}</span>
          </div>
        </div>
      </div>
    </footer>
  );
}
