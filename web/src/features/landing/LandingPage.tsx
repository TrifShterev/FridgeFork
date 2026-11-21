import { Trans, useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { getGetFeaturedRecipesQueryKey, useGetFeaturedRecipes } from '../../api/generated/endpoints/recipes/recipes';
import { mediaUrl } from '../../api/http';
import { useLanguage } from '../../i18n/useLanguage';
import { DIETS } from '../../lib/diets';
import { tierParams, usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { Tag } from '../../ui/Tag/Tag';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { cx } from '../../ui/cx';
import { ArrowRightIcon, CheckCircleIcon, LockIcon } from '../../ui/Icon/icons';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { cardRating } from '../results/cardRating';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { useCookingTime } from '../search/cookingTimeStore';
import styles from './LandingPage.module.css';

/** How many random photo recipes the landing page shows. */
const FEATURED_COUNT = 3;
const FEATURED_PARAMS = { count: FEATURED_COUNT } as const;

const STEPS = [
  { n: '01', titleKey: 'landing.step1Title', bodyKey: 'landing.step1Body' },
  { n: '02', titleKey: 'landing.step2Title', bodyKey: 'landing.step2Body' },
  { n: '03', titleKey: 'landing.step3Title', bodyKey: 'landing.step3Body' },
] as const;

const GUEST_ITEMS = ['landing.guestItem1', 'landing.guestItem2', 'landing.guestItem3'] as const;
const MEMBER_ITEMS = ['landing.memberItem1', 'landing.memberItem2', 'landing.memberItem3', 'landing.memberItem4'] as const;

const TIERS = ['free', 'pro', 'premium'] as const;
const TIER_ITEMS = ['item1', 'item2', 'item3'] as const;

/** Screen 1 — Landing (placeholder: hero, examples, how it works, guest vs account). */
export function LandingPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  // The tier numbers come from GET /plans; the section waits for them, so no wrong figure is ever shown.
  const limits = usePlanLimitsOrUndefined();
  const [cookingTime, setCookingTime] = useCookingTime();

  // Random recipes that have a photo. The language is part of the key (it is sent as Accept-Language), so a
  // language switch refetches; otherwise the picks stay put for the whole visit (no flicker on refocus).
  // A failure (403 prelaunch, 503 catalogue not loaded, network) or an empty answer hides the section.
  const featured = useGetFeaturedRecipes(FEATURED_PARAMS, {
    query: {
      queryKey: [...getGetFeaturedRecipesQueryKey(FEATURED_PARAMS), lang],
      staleTime: Infinity,
      gcTime: Infinity,
      refetchOnWindowFocus: false,
      refetchOnReconnect: false,
      retry: false,
    },
  });
  const dishes = featured.data?.items ?? [];
  const showDishes = featured.isPending || dishes.length > 0;

  return (
    <div data-cy="landing">
      <section className={styles.hero} aria-labelledby="landing-title" data-cy="landing-hero">
        <div className={styles.glow} aria-hidden="true" />
        <div className={styles.heroInner}>
          <div className={styles.heroText}>
            <p className={styles.eyebrow}>{t('landing.eyebrow')}</p>
            <h1 id="landing-title" className={styles.title} data-cy="landing-title">
              <Trans i18nKey="landing.title" components={{ em: <em /> }} />
            </h1>
            <p className={styles.lead}>{t('landing.subtitle')}</p>
            <CookingTimeFilter
              value={cookingTime}
              onChange={setCookingTime}
              onSurface
              className={styles.timeFilter}
              data-cy="landing-cooking-time"
            />
            <div className={styles.heroActions}>
              <ButtonLink to={paths.fridge(lang)} variant="primary" size="xl" iconEnd={<ArrowRightIcon />} data-cy="landing-cta">
                {t('landing.cta')}
              </ButtonLink>
            </div>
          </div>
        </div>
      </section>

      {showDishes ? (
        <section className={styles.section} aria-labelledby="landing-dishes" data-cy="landing-dishes">
          <div className={styles.sectionHead}>
            <p className={styles.eyebrow}>{t('landing.dishesEyebrow')}</p>
            <h2 id="landing-dishes" className={styles.h2}>
              {t('landing.dishesTitle')}
            </h2>
            <p className={styles.sub}>{t('landing.dishesSubtitle')}</p>
          </div>
          {featured.isPending ? (
            <SkeletonGroup label={t('common.loading')} className={styles.grid} data-cy="landing-examples-loading">
              <RecipeCardSkeleton />
              <RecipeCardSkeleton />
              <RecipeCardSkeleton />
            </SkeletonGroup>
          ) : (
            <ul className={styles.grid} data-cy="landing-examples">
              {dishes.map((recipe) => (
                <li key={recipe.recipeId}>
                  <RecipeCard
                    title={recipe.title}
                    href={paths.recipe(lang, recipe.slug)}
                    course={toCourse(recipe.course)}
                    seed={recipe.slug}
                    imageUrl={mediaUrl(recipe.imageUrl)}
                    totalMinutes={recipe.minutes}
                    {...cardRating(recipe)}
                    {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                    isWebRecipe={recipe.origin === 'web'}
                    isMachineTranslated={recipe.origin === 'web' && recipe.language !== lang}
                    data-cy="landing-example"
                  />
                </li>
              ))}
            </ul>
          )}
        </section>
      ) : null}

      <section className={styles.section} aria-labelledby="landing-how">
        <h2 id="landing-how" className={styles.h2}>
          {t('landing.howTitle')}
        </h2>
        <ol className={styles.grid}>
          {STEPS.map((step) => (
            <li key={step.n} className={styles.step}>
              <span className={styles.stepNumber} aria-hidden="true">
                {step.n}
              </span>
              <h3 className={styles.h3}>{t(step.titleKey)}</h3>
              <p className={styles.muted}>{t(step.bodyKey, { recipesAt: RECIPES_AT, menusAt: MENUS_AT })}</p>
            </li>
          ))}
        </ol>
      </section>

      <section className={styles.section} aria-labelledby="landing-diets" data-cy="landing-diets">
        <div className={styles.sectionHead}>
          <h2 id="landing-diets" className={styles.h2}>
            {t('landing.dietsTitle')}
          </h2>
          <p className={styles.sub}>{t('landing.dietsBody')}</p>
        </div>
        <ul className={styles.dietTags}>
          {DIETS.map((diet) => (
            <li key={diet}>
              <Tag size="large" data-cy={`landing-diet-${diet}`}>
                {t(`diets.${diet}.title`)}
              </Tag>
            </li>
          ))}
        </ul>
        <div>
          <ButtonLink to={paths.diets(lang)} variant="outline" size="lg" iconEnd={<ArrowRightIcon />} data-cy="landing-diets-link">
            {t('landing.dietsLink')}
          </ButtonLink>
        </div>
      </section>

      <section className={styles.plans} aria-labelledby="landing-account-title" data-cy="landing-account">
        <h2 id="landing-account-title" className={styles.srOnly}>
          {t('landing.accountHeading')}
        </h2>
        <div className={styles.plan} data-cy="landing-guest">
          <h3 className={styles.planTitle}>{t('landing.guestTitle')}</h3>
          <ul className={styles.checks}>
            {GUEST_ITEMS.map((key) => (
              <li key={key} className={styles.check}>
                <CheckCircleIcon className={styles.checkIcon} />
                {t(key)}
              </li>
            ))}
          </ul>
          <p className={styles.note}>
            <LockIcon />
            {t('landing.guestCant')}
          </p>
        </div>
        <div className={cx(styles.plan, styles.planMember)} data-cy="landing-member">
          <div className={styles.planGlow} aria-hidden="true" />
          <h3 className={styles.planTitle}>{t('landing.memberTitle')}</h3>
          <ul className={styles.checks}>
            {MEMBER_ITEMS.map((key) => (
              <li key={key} className={styles.check}>
                <CheckCircleIcon className={styles.checkIcon} />
                {t(key)}
              </li>
            ))}
          </ul>
          <ButtonLink to={paths.signup(lang)} variant="gold" size="xl" block className={styles.planCta} data-cy="landing-signup">
            {t('landing.createAccount')}
          </ButtonLink>
        </div>
      </section>

      {limits ? (
        <section className={styles.section} aria-labelledby="landing-tiers-title" data-cy="landing-tiers">
          <div className={styles.sectionHead}>
            <h2 id="landing-tiers-title" className={styles.h2}>
              {t('landing.tiers.title')}
            </h2>
            <p className={styles.sub}>{t('landing.tiers.lead')}</p>
          </div>
          <ul className={styles.grid}>
            {TIERS.map((tier) => (
              <li key={tier} className={cx(styles.plan, tier === 'premium' && styles.planMember)} data-cy={`landing-tier-${tier}`}>
                {tier === 'premium' ? <div className={styles.planGlow} aria-hidden="true" /> : null}
                <h3 className={styles.tierTitle}>{t(`landing.tiers.${tier}.title`)}</h3>
                <ul className={styles.checks}>
                  {TIER_ITEMS.map((item) => (
                    <li key={item} className={styles.check} data-cy={`landing-tier-${tier}-${item}`}>
                      <CheckCircleIcon className={styles.checkIcon} />
                      {t(`landing.tiers.${tier}.${item}`, tierParams(limits[tier]))}
                    </li>
                  ))}
                </ul>
              </li>
            ))}
          </ul>
          <div>
            <ButtonLink to={paths.pro(lang)} variant="outline" size="lg" iconEnd={<ArrowRightIcon />} data-cy="landing-tiers-cta">
              {t('landing.tiers.cta')}
            </ButtonLink>
          </div>
        </section>
      ) : null}

    </div>
  );
}
