import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { DIETS, type DietId } from '../../lib/diets';
import { SeoHead } from '../../seo/SeoHead';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { cx } from '../../ui/cx';
import { DietAllergyNote } from '../../ui/DietAllergyNote/DietAllergyNote';
import {
  CheckIcon,
  DietLeafIcon,
  DropIcon,
  ExternalLinkIcon,
  FishIcon,
  FlameIcon,
  SproutIcon,
  SunIcon,
  WheatIcon,
} from '../../ui/Icon/icons';
import { toggleDiet, useDiets } from '../search/dietStore';
import styles from './DietsPage.module.css';

/** General-information sources; names are proper nouns and stay untranslated. */
const SOURCES = [
  { id: 'nhs-vegetarian', name: 'NHS – The vegetarian diet', url: 'https://www.nhs.uk/live-well/eat-well/how-to-eat-a-balanced-diet/the-vegetarian-diet/' },
  { id: 'nhs-vegan', name: 'NHS – The vegan diet', url: 'https://www.nhs.uk/live-well/eat-well/how-to-eat-a-balanced-diet/the-vegan-diet/' },
  { id: 'healthline-pescatarian', name: 'Healthline – Pescatarian diet', url: 'https://www.healthline.com/nutrition/pescatarian-diet' },
  { id: 'healthline-keto', name: 'Healthline – Ketogenic diet 101', url: 'https://www.healthline.com/nutrition/ketogenic-diet-101' },
  {
    id: 'mayo-gluten-free',
    name: 'Mayo Clinic – Gluten-free diet',
    url: 'https://www.mayoclinic.org/healthy-lifestyle/nutrition-and-healthy-eating/in-depth/gluten-free-diet/art-20048530',
  },
  {
    id: 'nbt-lactose',
    name: 'North Bristol NHS Trust – Avoiding lactose',
    url: 'https://www.nbt.nhs.uk/our-services/a-z-services/nutrition-dietetics/nutrition-dietetics-patient-information/dietary-advice-avoiding-lactose',
  },
  { id: 'cleveland-mediterranean', name: 'Cleveland Clinic – Mediterranean diet', url: 'https://my.clevelandclinic.org/health/articles/16037-mediterranean-diet' },
] as const;

const ICONS: Record<DietId, typeof SunIcon> = {
  vegetarian: DietLeafIcon,
  vegan: SproutIcon,
  pescatarian: FishIcon,
  glutenFree: WheatIcon,
  lactoseFree: DropIcon,
  keto: FlameIcon,
  mediterranean: SunIcon,
};

const TINTS: Record<DietId, string> = {
  vegetarian: styles.tintMint ?? '',
  vegan: styles.tintMint ?? '',
  pescatarian: styles.tintLavender ?? '',
  glutenFree: styles.tintPeach ?? '',
  lactoseFree: styles.tintLavender ?? '',
  keto: styles.tintRose ?? '',
  mediterranean: styles.tintPeach ?? '',
};

/** Diets: what each of the seven diets means, with a shortcut to cook with it. */
export function DietsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [active] = useDiets();

  return (
    <div className={styles.page} data-cy="diets-page">
      <SeoHead title={t('seo.diets.title')} description={t('seo.diets.description')} path="/diets" language={lang} basicGraph />
      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="diets-title">
          {t('diets.title')}
        </h1>
        <p className={styles.lead} data-cy="diets-lead">
          {t('diets.lead')}
        </p>
        <DietAllergyNote />
      </header>

      <p className={styles.activeBar} aria-live="polite" data-cy="diets-active">
        {active.length > 0 ? (
          <>
            <span>{t('diets.activeCount', { count: active.length })}</span>
            <ButtonLink to={paths.fridge(lang)} variant="link" size="md" data-cy="diets-open-fridge">
              {t('diets.openFridge')}
            </ButtonLink>
          </>
        ) : (
          t('diets.activeNone')
        )}
      </p>

      <ul className={styles.grid} data-cy="diets-list">
        {DIETS.map((diet) => {
          const Icon = ICONS[diet];
          const on = active.includes(diet);
          return (
          <li key={diet} className={cx(styles.card, on && styles.cardOn)} data-cy={`diets-card-${diet}`}>
            <span className={cx(styles.icon, TINTS[diet])} aria-hidden="true">
              <Icon size={26} />
            </span>
            <h2 className={styles.cardTitle}>{t(`diets.${diet}.title`)}</h2>
            <p className={styles.body}>{t(`diets.${diet}.body`)}</p>
            <dl className={styles.facts}>
              <div className={styles.fact}>
                <dt className={styles.eat}>{t('diets.eatLabel')}</dt>
                <dd>{t(`diets.${diet}.eat`)}</dd>
              </div>
              <div className={styles.fact}>
                <dt className={styles.avoid}>{t('diets.avoidLabel')}</dt>
                <dd>{t(`diets.${diet}.avoid`)}</dd>
              </div>
            </dl>
            <Button
              variant={on ? 'tint' : 'outline'}
              size="md"
              className={styles.cook}
              aria-pressed={on}
              iconStart={on ? <CheckIcon /> : undefined}
              onClick={() => {
                toggleDiet(diet);
              }}
              data-cy={`diets-cook-${diet}`}
            >
              {on ? t('diets.on') : t('diets.cook')}
            </Button>
          </li>
          );
        })}
      </ul>

      <p className={styles.disclaimer} data-cy="diets-disclaimer">
        {t('diets.disclaimer')}
      </p>
      <BlogLink article={BLOG_ARTICLE.whatToCook} textKey="blogLinks.dietsNotSure" data-cy="diets-blog-link" />

      <section className={styles.sources} aria-labelledby="diets-sources-title" data-cy="diets-sources">
        <h2 id="diets-sources-title" className={styles.sourcesTitle}>
          {t('diets.sourcesTitle')}
        </h2>
        <ul className={styles.sourceList}>
          {SOURCES.map((source) => (
            <li key={source.id}>
              <a
                href={source.url}
                target="_blank"
                rel="noopener noreferrer nofollow ugc"
                className={styles.source}
                data-cy={`diets-source-${source.id}`}
              >
                {source.name}
                <ExternalLinkIcon />
              </a>
            </li>
          ))}
        </ul>
      </section>
    </div>
  );
}
