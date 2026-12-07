import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useLocation } from 'react-router';
import { useLanguage } from '../../i18n/useLanguage';
import { CONTACT_SIGNATURE } from '../../lib/brand';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { ConnectedContactForm } from './ConnectedContactForm';
import { CONTACT_EMAIL, PARTNERS_EMAIL, SOCIAL_LINKS } from './contactDetails';
import { buttonClasses } from '../../ui/Button/buttonClasses';
import { SeoHead } from '../../seo/SeoHead';
import styles from './Contact.module.css';

const PARTNER_IDS = ['stores', 'restaurants', 'producers', 'delivery', 'tech'] as const;
const PARTNER_PHOTO_IDS = ['stores', 'restaurants', 'delivery', 'together'] as const;

/** Contact: support, business partnerships (#partners), the message form and social links. All text is plain text. */
export function ContactPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { hash } = useLocation();

  // ScrollRestoration scrolls to a hash on navigation; this is the fallback for a hash that is set after the
  // page has rendered (a lazy route, or a link to the current page).
  useEffect(() => {
    if (hash === '#partners') document.getElementById('partners')?.scrollIntoView({ block: 'start' });
  }, [hash]);

  return (
    <article data-cy="contact-page">
      <SeoHead title={t('seo.contact.title')} description={t('seo.contact.description')} path="/contact" language={lang} basicGraph />
      <header className={styles.hero} data-cy="contact-hero">
        <div className={styles.heroInner}>
          <div className={styles.heroCopy}>
            <p className={styles.eyebrow}>{t('contact.hero.eyebrow')}</p>
            <h1 className={styles.title} data-cy="contact-title">
              {t('contact.hero.title')}
            </h1>
            <p className={styles.lead}>{t('contact.hero.lead1')}</p>
            <p className={styles.heroText}>{t('contact.hero.lead2')}</p>
          </div>
          <img
            src="/images/contact/hero-cafe.webp"
            alt={t('contact.hero.imageAlt')}
            width={1280}
            height={960}
            fetchPriority="high"
            className={styles.heroImage}
            data-cy="contact-hero-image"
          />
        </div>
      </header>

      <div className={styles.blocks}>
        <section className={styles.support} aria-labelledby="contact-support-title" data-cy="contact-support">
          <img
            src="/images/contact/support-get-in-touch.webp"
            alt={t('contact.support.imageAlt')}
            width={540}
            height={405}
            loading="lazy"
            className={styles.supportImage}
            data-cy="contact-support-image"
          />
          <h2 id="contact-support-title" className={styles.h2}>
            {t('contact.support.title')}
          </h2>
          <p className={styles.strong}>{t('contact.support.lead')}</p>
          <p>{t('contact.support.body')}</p>
          <dl className={styles.details} data-cy="contact-support-details">
            <div className={styles.detail}>
              <dt>{t('contact.support.emailLabel')}</dt>
              <dd>
                <a href={`mailto:${CONTACT_EMAIL}`} className={styles.link} data-cy="contact-support-email">
                  {CONTACT_EMAIL}
                </a>
              </dd>
            </div>
            <div className={styles.detail} data-cy="contact-hours">
              <dt>{t('contact.support.hoursLabel')}</dt>
              <dd>{t('contact.support.hours')}</dd>
            </div>
          </dl>
        </section>

        <section id="partners" className={styles.partners} aria-labelledby="contact-partners-title" data-cy="contact-partners">
          <h2 id="contact-partners-title" className={styles.partnersTitle}>
            {t('contact.partners.title')}
          </h2>
          <p className={styles.strong}>{t('contact.partners.lead')}</p>
          <p>{t('contact.partners.intro')}</p>
          <ul className={styles.partnerPhotos} data-cy="contact-partners-photos">
            {PARTNER_PHOTO_IDS.map((id) => (
              <li key={id}>
                <img
                  src={`/images/contact/partners-${id}.webp`}
                  alt={t(`contact.partners.photos.${id}`)}
                  width={640}
                  height={480}
                  loading="lazy"
                  className={styles.partnerPhoto}
                  data-cy={`contact-partners-photo-${id}`}
                />
              </li>
            ))}
          </ul>
          <p className={styles.strong}>{t('contact.partners.interests')}</p>
          <ul className={styles.interests} data-cy="contact-partners-list">
            {PARTNER_IDS.map((id) => (
              <li key={id} data-cy={`contact-partner-${id}`}>
                <strong>{t(`contact.partners.items.${id}.name`)}</strong>
                {' · '}
                {t(`contact.partners.items.${id}.desc`)}
              </li>
            ))}
          </ul>
          <BlogLink article={BLOG_ARTICLE.restaurantKitchens} textKey="blogLinks.partnersCompany" data-cy="contact-partners-blog-link" />
          <BlogLink article={BLOG_ARTICLE.localMarkets} textKey="blogLinks.partnersMarkets" data-cy="contact-partners-markets-blog-link" />
          <p>{t('contact.partners.closing')}</p>
          <dl className={styles.details} data-cy="contact-partners-details">
            <div className={styles.detail}>
              <dt>{t('contact.partners.emailLabel')}</dt>
              <dd>
                <a href={`mailto:${PARTNERS_EMAIL}`} className={styles.link} data-cy="contact-partners-email">
                  {PARTNERS_EMAIL}
                </a>
              </dd>
            </div>
          </dl>
        </section>
      </div>

      <section className={styles.formSection} aria-labelledby="contact-form-title" data-cy="contact-form-section">
        <h2 id="contact-form-title" className={styles.h2}>
          {t('contact.form.title')}
        </h2>
        <p className={styles.formIntro}>{t('contact.form.intro')}</p>
        <ConnectedContactForm />
      </section>

      <section className={styles.social} aria-labelledby="contact-social-title" data-cy="contact-social">
        <h2 id="contact-social-title" className={styles.h2}>
          {t('site.footer.stayConnected')}
        </h2>
        <p className={styles.formIntro}>{t('contact.social.intro')}</p>
        <ul className={styles.socialList}>
          {SOCIAL_LINKS.map((social) => (
            <li key={social.id}>
              <a
                href={social.href}
                target="_blank"
                rel="noopener noreferrer"
                className={buttonClasses({ variant: 'secondary', size: 'md' }, styles.socialLink)}
                data-cy={`contact-social-${social.id}`}
              >
                {social.label}
                <VisuallyHidden>{t('tags.opensNewTab')}</VisuallyHidden>
              </a>
            </li>
          ))}
        </ul>
        <p className={styles.signature} lang="en" data-cy="contact-signature">
          {CONTACT_SIGNATURE}
        </p>
      </section>
    </article>
  );
}
