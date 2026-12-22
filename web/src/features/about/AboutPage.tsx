import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ABOUT_SIGNATURE } from '../../lib/brand';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { ArrowRightIcon, CheckCircleIcon } from '../../ui/Icon/icons';
import { SeoHead } from '../../seo/SeoHead';
import styles from './About.module.css';

const MISSION_ITEMS = ['discover', 'leftovers', 'plan', 'reduce', 'enjoy'] as const;
const STEP_IDS = ['add', 'discover', 'organise', 'enjoy'] as const;
const SCENARIO_IDS = ['shopping', 'restaurants', 'brands'] as const;

/** About FridgeFork: the idea, the mission, how it works and where the product is heading. All text is plain text. */
export function AboutPage() {
  const { t } = useTranslation();
  const lang = useLanguage();

  return (
    <article data-cy="about-page">
      <SeoHead title={t('seo.about.title')} description={t('seo.about.description')} path="/about" language={lang} basicGraph />
      <header className={styles.hero} data-cy="about-hero">
        <div className={styles.glow} aria-hidden="true" />
        <div className={styles.heroInner}>
          <div className={styles.heroText}>
            <h1 className={styles.title} data-cy="about-title">
              {t('about.hero.title')}
            </h1>
            <p className={styles.tagline} data-cy="about-tagline">
              {t('about.hero.tagline')}
            </p>
            <p className={styles.lead}>{t('about.hero.lead')}</p>
            <p>{t('about.hero.p1')}</p>
            <p>{t('about.hero.p2')}</p>
            <p>{t('about.hero.p3')}</p>
            <div className={styles.actions}>
              <ButtonLink to={paths.contact(lang)} variant="primary" size="xl" iconEnd={<ArrowRightIcon />} data-cy="about-hero-cta">
                {t('about.hero.cta')}
              </ButtonLink>
            </div>
          </div>
          <img
            src="/images/about/hero-cooking.webp"
            alt={t('about.hero.imageAlt')}
            width={640}
            height={480}
            fetchPriority="high"
            className={styles.heroImage}
            data-cy="about-hero-image"
          />
        </div>
      </header>

      <section className={styles.section} aria-labelledby="about-mission-title" data-cy="about-mission">
        <h2 id="about-mission-title" className={styles.h2}>
          {t('about.mission.title')}
        </h2>
        <p className={styles.sectionLead}>{t('about.mission.intro')}</p>
        <div className={styles.split}>
          <div className={styles.missionCard}>
            <p className={styles.helpIntro}>{t('about.mission.helpIntro')}</p>
            <ul className={styles.checks}>
              {MISSION_ITEMS.map((item) => (
                <li key={item} className={styles.check} data-cy={`about-mission-${item}`}>
                  <CheckCircleIcon size={22} className={styles.checkIcon} />
                  <span>{t(`about.mission.items.${item}`)}</span>
                </li>
              ))}
            </ul>
          </div>
          <img
            src="/images/about/mission-fridge.webp"
            alt={t('about.mission.imageAlt')}
            width={960}
            height={720}
            loading="lazy"
            className={styles.sectionImage}
            data-cy="about-mission-image"
          />
        </div>
        <BlogLink article={BLOG_ARTICLE.stopWasting} textKey="blogLinks.aboutMission" data-cy="about-mission-blog-link" />
      </section>

      <section className={styles.section} aria-labelledby="about-how-title" data-cy="about-how">
        <h2 id="about-how-title" className={styles.h2}>
          {t('about.how.title')}
        </h2>
        <div className={styles.howLayout}>
          <ol className={styles.steps} data-cy="about-steps">
            {STEP_IDS.map((id, index) => (
              <li key={id} className={styles.step} data-cy={`about-step-${id}`}>
                <span className={styles.stepNumber} aria-hidden="true">
                  {String(index + 1).padStart(2, '0')}
                </span>
                <h3 className={styles.h3}>{t(`about.how.steps.${id}.title`)}</h3>
                <p className={styles.muted}>{t(`about.how.steps.${id}.body`)}</p>
              </li>
            ))}
          </ol>
          <img
            src="/images/about/how-fridgefork-app.webp"
            alt={t('about.how.imageAlt')}
            width={540}
            height={720}
            loading="lazy"
            className={styles.howImage}
            data-cy="about-how-image"
          />
        </div>
      </section>

      <section className={styles.beyond} aria-labelledby="about-beyond-title" data-cy="about-beyond">
        <div className={styles.beyondInner}>
          <h2 id="about-beyond-title" className={styles.h2}>
            {t('about.beyond.title')}
          </h2>
          <div className={styles.prose}>
            <p className={styles.sectionLead}>{t('about.beyond.intro')}</p>
            <p>{t('about.beyond.vision')}</p>
            <p className={styles.imagine}>{t('about.beyond.imagine')}</p>
          </div>
          <ul className={styles.scenarios} data-cy="about-scenarios">
            {SCENARIO_IDS.map((id) => (
              <li key={id} className={styles.scenario} data-cy={`about-scenario-${id}`}>
                <img
                  src={`/images/about/beyond-${id}.webp`}
                  alt={t(`about.beyond.cards.${id}.imageAlt`)}
                  width={800}
                  height={600}
                  loading="lazy"
                  className={styles.scenarioImage}
                  data-cy={`about-scenario-${id}-image`}
                />
                <h3 className={styles.h3}>{t(`about.beyond.cards.${id}.title`)}</h3>
                <p className={styles.muted}>{t(`about.beyond.cards.${id}.body`)}</p>
              </li>
            ))}
          </ul>
          <p className={styles.direction} data-cy="about-direction">
            {t('about.beyond.closing')}
          </p>
        </div>
      </section>

      <section className={styles.section} aria-labelledby="about-nutrition-title" data-cy="about-nutrition-data">
        <h2 id="about-nutrition-title" className={styles.h2}>
          {t('about.nutritionData.title')}
        </h2>
        <p className={styles.muted} data-cy="about-nutrition-credits">
          {t('about.nutritionData.body')}
        </p>
      </section>

      <section className={styles.closing} aria-labelledby="about-closing-title" data-cy="about-closing">
        <div className={styles.closingGlow} aria-hidden="true" />
        <div className={styles.closingBody}>
          <h2 id="about-closing-title" className={styles.closingTitle}>
            {t('about.closing.title')}
          </h2>
          <p className={styles.closingText}>{t('about.closing.p1')}</p>
          <p className={styles.closingText}>{t('about.closing.p2')}</p>
          <div className={styles.actions}>
            <ButtonLink to={paths.partners(lang)} variant="gold" size="xl" iconEnd={<ArrowRightIcon />} data-cy="about-closing-cta">
              {t('about.closing.cta')}
            </ButtonLink>
          </div>
          <p className={styles.signature} lang="en" data-cy="about-signature">
            {ABOUT_SIGNATURE}
          </p>
        </div>
        <img
          src="/images/about/closing-dinner-together.webp"
          alt={t('about.closing.imageAlt')}
          width={960}
          height={720}
          loading="lazy"
          className={styles.closingImage}
          data-cy="about-closing-image"
        />
      </section>
    </article>
  );
}
