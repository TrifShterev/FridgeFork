import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { CookieSettingsButton } from '../../features/consent/CookieSettingsButton';
import { SOCIAL_LINKS } from '../../features/contact/contactDetails';
import { LegalLinks } from '../../features/legal/LegalLinks';
import { useLanguage } from '../../i18n/useLanguage';
import { useHubLinks } from '../nav/hubLinks';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './PublicFooter.module.css';

/**
 * Footer of the public pages. It links the diets, the recipe hubs, the blog and SnapMyFridge (so crawlers find them),
 * then About, Contact, Partners and the legal pages, the social links, the copyright and the brand line in script.
 */
export interface PublicFooterProps {
  /** The auth pages: only the copyright, Terms, Privacy and Cookie settings. */
  minimal?: boolean;
}

export function PublicFooter({ minimal = false }: PublicFooterProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const hubs = useHubLinks(lang);

  if (minimal) {
    return (
      <footer className={styles.footer} data-cy="footer">
        <div className={styles.minimal}>
          <span className={styles.copyright}>{t('common.copyright')}</span>
          <LegalLinks className={styles.minimalLinks} data-cy="footer-legal">
            <CookieSettingsButton className={styles.link} />
          </LegalLinks>
        </div>
      </footer>
    );
  }

  return (
    <footer className={styles.footer} data-cy="footer">
      <div className={styles.inner}>
        <div className={styles.top}>
          <div className={styles.brandBlock}>
            <span className={styles.brand}>{t('common.appName')}</span>
            <span className={styles.tagline}>{t('nav.tagline')}</span>
          </div>
          <nav aria-label={t('site.footer.nav')} className={styles.columns} data-cy="footer-nav">
            <ul className={styles.list}>
              <li>
                <Link to={paths.diets(lang)} className={styles.link} data-cy="footer-nav-diets">
                  {t('nav.diets')}
                </Link>
              </li>
              <li>
                <Link to={hubs.cuisine} className={styles.link} data-cy="footer-nav-cuisine">
                  {t('nav.recipesByCuisine')}
                </Link>
              </li>
              <li>
                <Link to={hubs.course} className={styles.link} data-cy="footer-nav-course">
                  {t('nav.recipesByCourse')}
                </Link>
              </li>
              <li>
                <Link to={paths.blog(lang)} className={styles.link} data-cy="footer-nav-blog">
                  {t('nav.blog')}
                </Link>
              </li>
              <li>
                <Link to={paths.snapMyFridge(lang)} className={styles.link} data-cy="footer-nav-snap">
                  {t('nav.snapMyFridge')}
                </Link>
              </li>
            </ul>
            <ul className={styles.list}>
              <li>
                <Link to={paths.about(lang)} className={styles.link} data-cy="footer-nav-about">
                  {t('nav.about')}
                </Link>
              </li>
              <li>
                <Link to={paths.contact(lang)} className={styles.link} data-cy="footer-nav-contact">
                  {t('nav.contact')}
                </Link>
              </li>
              <li>
                <Link to={paths.partners(lang)} className={styles.link} data-cy="footer-nav-partners">
                  {t('nav.partners')}
                </Link>
              </li>
            </ul>
          </nav>
          <LegalLinks className={styles.legal} data-cy="footer-legal">
            <CookieSettingsButton className={styles.link} />
          </LegalLinks>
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
          <span className={styles.copyright}>{t('common.copyright')}</span>
        </div>
      </div>
    </footer>
  );
}
