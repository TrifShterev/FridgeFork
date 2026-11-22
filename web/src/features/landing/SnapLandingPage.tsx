import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useLanguage } from '../../i18n/useLanguage';
import { JsonLd } from '../../seo/JsonLd';
import { absoluteUrl, buildPageUrl } from '../../seo/meta';
import { breadcrumbListSchema, faqPageSchema, webPageSchema } from '../../seo/schema';
import { SeoHead } from '../../seo/SeoHead';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Card } from '../../ui/Card/Card';
import { ArrowRightIcon, CameraIcon, CheckIcon } from '../../ui/Icon/icons';
import styles from './SnapLandingPage.module.css';

const STEPS = [1, 2, 3] as const;
const FAQ_KEYS = ['what', 'kept', 'adds', 'accuracy', 'photo', 'plans'] as const;

/** FAQ answers that have an article to read next. */
const FAQ_LINKS = {
  accuracy: { article: BLOG_ARTICLE.photoTest, textKey: 'blogLinks.snapAccuracy' },
  photo: { article: BLOG_ARTICLE.photoPrivacy, textKey: 'blogLinks.snapPrivacy' },
} as const;
const SEES = ['sees1', 'sees2', 'sees3'] as const;
const MISSES = ['misses1', 'misses2', 'misses3', 'misses4'] as const;

/** The decorative SnapCard: a polaroid of a shelf with the stickers the review step would show. Not an image, so no alt text is needed. */
function SnapVisual() {
  const { t } = useTranslation();
  return (
    <Card tone="lavender" className={styles.visual} aria-hidden="true" data-cy="snap-landing-visual">
      <div className={styles.polaroid}>
        <div className={styles.shelf}>
          <CameraIcon size={40} />
        </div>
        <p className={styles.caption}>{t('snapLoader.caption')}</p>
      </div>
      <ul className={styles.stickers}>
        <li className={styles.sticker}>
          {t('snapLanding.sticker1')} <CheckIcon size={14} />
        </li>
        <li className={styles.sticker}>
          {t('snapLanding.sticker2')} <CheckIcon size={14} />
        </li>
        <li className={styles.stickerMaybe}>{t('snapLanding.sticker3')}</li>
      </ul>
    </Card>
  );
}

/**
 * The public SnapMyFridge page (brand register): what it is, how it works, what it recognises and what it does not,
 * with the dated beta results, and an FAQ whose JSON-LD is built from the very same strings that are printed.
 */
export function SnapLandingPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const faq = FAQ_KEYS.map((key) => ({ key, question: t(`snapLanding.faq.${key}.q`), answer: t(`snapLanding.faq.${key}.a`) }));
  const ctaTo = signedIn ? paths.snap(lang) : paths.fridge(lang);
  const pageUrl = buildPageUrl(lang, '/snap-my-fridge');
  const description = t('seo.snap.description');
  const name = t('snapLanding.crumb');

  return (
    <div data-cy="snap-landing-page">
      <SeoHead title={t('seo.snap.title')} description={description} path="/snap-my-fridge" language={lang} />
      <JsonLd data={webPageSchema({ url: pageUrl, name: t('seo.snap.title'), description, inLanguage: lang })} />
      <JsonLd
        data={breadcrumbListSchema([
          { name: t('recipe.crumbHome'), url: absoluteUrl(paths.home(lang)) },
          { name, url: pageUrl },
        ])}
      />
      <JsonLd data={faqPageSchema(faq.map((entry) => ({ question: entry.question, answer: entry.answer })))} />

      <section className={styles.hero} aria-labelledby="snap-landing-title">
        <div className={styles.heroText}>
          <nav aria-label={t('recipe.crumbsLabel')} data-cy="snap-landing-breadcrumb">
            <ol className={styles.crumbs}>
              <li className={styles.crumb}>
                <Link to={paths.home(lang)} className={styles.crumbLink} data-cy="snap-landing-crumb-home">
                  {t('recipe.crumbHome')}
                </Link>
              </li>
              <li className={styles.crumb}>
                <span aria-current="page">{name}</span>
              </li>
            </ol>
          </nav>
          <p className={styles.eyebrow}>{t('snapLanding.eyebrow')}</p>
          <h1 id="snap-landing-title" className={styles.h1} data-cy="snap-landing-title">
            {t('snapLanding.title')}
          </h1>
          <p className={styles.lead} data-cy="snap-landing-definition">
            {t('snapLanding.definition')}
          </p>
          <div className={styles.actions}>
            <ButtonLink to={ctaTo} variant="primary" size="lg" iconEnd={<ArrowRightIcon />} data-cy="snap-landing-cta">
              {signedIn ? t('snapLanding.ctaSignedIn') : t('snapLanding.cta')}
            </ButtonLink>
            <ButtonLink to={paths.pro(lang)} variant="outline" size="lg" data-cy="snap-landing-plans">
              {t('snapLanding.plans')}
            </ButtonLink>
          </div>
          <p className={styles.note}>{t('snapLanding.heroNote')}</p>
        </div>
        <SnapVisual />
      </section>

      <section className={styles.section} aria-labelledby="snap-landing-how" data-cy="snap-landing-how">
        <h2 id="snap-landing-how" className={styles.h2}>
          {t('snapLanding.howTitle')}
        </h2>
        <ol className={styles.tickets} data-cy="snap-landing-steps">
          {STEPS.map((n) => (
            <li key={n} className={styles.ticketItem}>
              <div className={styles.ticket} data-cy={`snap-landing-step-${n}`}>
                <span className={styles.clip} aria-hidden="true" />
                <div className={styles.paper}>
                  <p className={styles.ticketHeader}>
                    #{String(n).padStart(2, '0')} · {t(`snapLanding.step${n}.tag`)}
                  </p>
                  <h3 className={styles.h3}>{t(`snapLanding.step${n}.title`)}</h3>
                  <p className={styles.muted}>{t(`snapLanding.step${n}.body`)}</p>
                </div>
              </div>
            </li>
          ))}
        </ol>
      </section>

      <section className={styles.section} aria-labelledby="snap-landing-sees" data-cy="snap-landing-recognises">
        <h2 id="snap-landing-sees" className={styles.h2}>
          {t('snapLanding.seesTitle')}
        </h2>
        <div className={styles.columns}>
          <Card tone="mint" className={styles.column} data-cy="snap-landing-does">
            <h3 className={styles.h3}>{t('snapLanding.seesYes')}</h3>
            <ul className={styles.list}>
              {SEES.map((key) => (
                <li key={key}>{t(`snapLanding.${key}`)}</li>
              ))}
            </ul>
          </Card>
          <Card tone="peach" className={styles.column} data-cy="snap-landing-doesnt">
            <h3 className={styles.h3}>{t('snapLanding.seesNo')}</h3>
            <ul className={styles.list}>
              {MISSES.map((key) => (
                <li key={key}>{t(`snapLanding.${key}`)}</li>
              ))}
            </ul>
          </Card>
        </div>
        <Card className={styles.results} as="section" aria-labelledby="snap-landing-results" data-cy="snap-landing-results">
          <h3 id="snap-landing-results" className={styles.h3}>
            {t('snapLanding.resultsTitle')}
          </h3>
          <p className={styles.date}>{t('snapLanding.resultsDate')}</p>
          <ul className={styles.list}>
            <li data-cy="snap-landing-result-real">{t('snapLanding.resultReal')}</li>
            <li data-cy="snap-landing-result-table">{t('snapLanding.resultTable')}</li>
            <li data-cy="snap-landing-result-fridge">{t('snapLanding.resultFridge')}</li>
            <li data-cy="snap-landing-result-shops">{t('snapLanding.resultShops')}</li>
          </ul>
          <p className={styles.muted}>{t('snapLanding.resultsCaveat')}</p>
        </Card>
        <p className={styles.privacy} data-cy="snap-landing-privacy">
          {t('snap.privacy.notKept')}{' '}
          <Link to={paths.privacy(lang)} className={styles.link} data-cy="snap-landing-privacy-link">
            {t('snap.privacy.link')}
          </Link>
        </p>
      </section>

      <section className={styles.section} aria-labelledby="snap-landing-faq" data-cy="snap-landing-faq">
        <h2 id="snap-landing-faq" className={styles.h2}>
          {t('snapLanding.faqTitle')}
        </h2>
        <dl className={styles.faq}>
          {faq.map((entry) => (
            <div key={entry.key} className={styles.faqItem} data-cy="snap-landing-faq-item">
              <dt className={styles.question}>{entry.question}</dt>
              <dd className={styles.answer}>
                {entry.answer}
                {entry.key === 'accuracy' || entry.key === 'photo' ? (
                  <BlogLink article={FAQ_LINKS[entry.key].article} textKey={FAQ_LINKS[entry.key].textKey} data-cy={`snap-landing-faq-${entry.key}-blog-link`} />
                ) : null}
              </dd>
            </div>
          ))}
        </dl>
        <div className={styles.blogLinks}>
          <BlogLink article={BLOG_ARTICLE.photoTips} textKey="blogLinks.snapBetter" data-cy="snap-landing-blog-tips" />
          <BlogLink article={BLOG_ARTICLE.organizeFridge} textKey="blogLinks.snapBeforeScan" data-cy="snap-landing-blog-before" />
        </div>
      </section>

      <section className={styles.section} aria-labelledby="snap-landing-final" data-cy="snap-landing-final">
        <Card tone="lavender" className={styles.final}>
          <h2 id="snap-landing-final" className={styles.h2}>
            {t('snapLanding.finalTitle')}
          </h2>
          <p className={styles.muted}>{t('snapLanding.finalBody')}</p>
          <div>
            <ButtonLink to={ctaTo} variant="primary" size="lg" iconEnd={<ArrowRightIcon />} data-cy="snap-landing-cta-final">
              {signedIn ? t('snapLanding.ctaSignedIn') : t('snapLanding.cta')}
            </ButtonLink>
          </div>
        </Card>
      </section>
    </div>
  );
}
