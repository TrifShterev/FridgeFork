import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { DIETS } from '../../lib/diets';
import { Button } from '../../ui/Button/Button';
import { ExternalLinkIcon } from '../../ui/Icon/icons';
import { addDiet } from '../search/dietStore';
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

/** Diets: what each of the seven diets means, with a shortcut to cook with it. */
export function DietsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();

  return (
    <div className={styles.page} data-cy="diets-page">
      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="diets-title">
          {t('diets.title')}
        </h1>
        <p className={styles.lead} data-cy="diets-lead">
          {t('diets.lead')}
        </p>
      </header>

      <ul className={styles.grid} data-cy="diets-list">
        {DIETS.map((diet) => (
          <li key={diet} className={styles.card} data-cy={`diets-card-${diet}`}>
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
              variant="outline"
              size="md"
              className={styles.cook}
              onClick={() => {
                addDiet(diet);
                void navigate(paths.fridge(lang));
              }}
              data-cy={`diets-cook-${diet}`}
            >
              {t('diets.cook')}
            </Button>
          </li>
        ))}
      </ul>

      <p className={styles.disclaimer} data-cy="diets-disclaimer">
        {t('diets.disclaimer')}
      </p>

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
