import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { getGetFeaturedRecipesQueryKey, useGetFeaturedRecipes } from '../../api/generated/endpoints/recipes/recipes';
import { mediaUrl } from '../../api/http';
import { BLOG_ARTICLE } from '../../blog/articles';
import { APP_IS_OPEN } from '../../blog/ctaHref';
import { blogTeaser } from '../../blog/links';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { DIETS } from '../../lib/diets';
import { tierParams, usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { useRecipeFacets } from '../../lib/useRecipeFacets';
import { JsonLd } from '../../seo/JsonLd';
import { buildPageUrl } from '../../seo/meta';
import { landingGraph } from '../../seo/schema';
import { SeoHead } from '../../seo/SeoHead';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Card } from '../../ui/Card/Card';
import { toCourse } from '../../ui/catalogue';
import { ArrowRightIcon, CheckIcon, LockIcon } from '../../ui/Icon/icons';
import { RecipeTicket, RecipeTicketSkeleton } from '../../ui/RecipeTicket/RecipeTicket';
import { BlogCard } from '../blog/BlogCard';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { cardNutrition } from '../results/cardNutrition';
import { cardRating } from '../results/cardRating';
import { TicketRail } from '../spin/TicketRail';
import { LandingHero } from './LandingHero';
import styles from './LandingPage.module.css';

/** How many random photo recipes the dishes rail shows. */
const FEATURED_COUNT = 3;
const FEATURED_PARAMS = { count: FEATURED_COUNT } as const;
/** How many cuisine hubs the "Browse recipes" section links (the biggest first). */
const CUISINE_LINKS = 6;
/** How many course hubs it links. */
const COURSE_LINKS = 5;

const STEPS = [
  { n: 1, tagKey: 'landing.step1Tag', titleKey: 'landing.step1Title', bodyKey: 'landing.step1Body' },
  { n: 2, tagKey: 'landing.step2Tag', titleKey: 'landing.step2Title', bodyKey: 'landing.step2Body' },
  { n: 3, tagKey: 'landing.step3Tag', titleKey: 'landing.step3Title', bodyKey: 'landing.step3Body' },
] as const;

const GUEST_ITEMS = ['landing.guestItem1', 'landing.guestItem2', 'landing.guestItem3'] as const;
const MEMBER_ITEMS = ['landing.memberItem1', 'landing.memberItem2', 'landing.memberItem3', 'landing.memberItem4'] as const;

const TIERS = ['free', 'pro', 'premium'] as const;
const TIER_ITEMS = ['item1', 'item2', 'item3'] as const;

/**
 * The three articles of "From the blog": before launch the guides on cooking from your fridge, wasting less and date labels; at launch
 * the date-label article gives way to meal planning (docs/blog-drafts/README.md section 3).
 */
const BLOG_SLOT_IDS = APP_IS_OPEN
  ? [BLOG_ARTICLE.whatToCook, BLOG_ARTICLE.stopWasting, BLOG_ARTICLE.mealPlanning]
  : [BLOG_ARTICLE.whatToCook, BLOG_ARTICLE.stopWasting, BLOG_ARTICLE.dateLabels];

/** "From the blog": the published articles in this language (a missing or draft one is left out); nothing at all when there are none. */
function BlogSlot() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const posts = BLOG_SLOT_IDS.flatMap((id) => blogTeaser(lang, id) ?? []);
  if (posts.length === 0) return null;
  return (
    <section className={styles.section} aria-labelledby="landing-blog-title" data-cy="landing-blog">
      <h2 id="landing-blog-title" className={styles.h2}>
        {t('landing.blogTitle')}
      </h2>
      <ul className={styles.blogGrid}>
        {posts.map((post) => (
          <li key={post.slug}>
            <BlogCard post={post} headingLevel={3} data-cy="landing-blog-post" />
          </li>
        ))}
      </ul>
      <div>
        <ButtonLink to={paths.blog(lang)} variant="outline" size="lg" iconEnd={<ArrowRightIcon />} data-cy="landing-blog-all">
          {t('landing.blogAll')}
        </ButtonLink>
      </div>
    </section>
  );
}

/** Screen 1: the guest landing page (brand register). Rendered by `HomeLayout` for guests at `/:lang`. */
export function LandingPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  // The tier numbers come from GET /plans; the section waits for them, so no wrong figure is ever shown.
  const limits = usePlanLimitsOrUndefined();
  const facets = useRecipeFacets(lang);
  const cuisines = (facets?.cuisines ?? []).slice(0, CUISINE_LINKS);
  const courses = (facets?.courses ?? []).slice(0, COURSE_LINKS);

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
      <SeoHead title={t('seo.landing.title')} description={t('seo.landing.description')} path="" language={lang} />
      <JsonLd
        data={landingGraph({
          page: { url: buildPageUrl(lang, ''), name: t('seo.landing.title'), description: t('seo.landing.description'), inLanguage: lang },
          appDescription: t('seo.landing.description'),
        })}
      />

      <LandingHero />

      <section className={styles.section} aria-labelledby="landing-how" data-cy="landing-how">
        <h2 id="landing-how" className={styles.h2}>
          {t('landing.howTitle')}
        </h2>
        <div className={styles.steel} aria-hidden="true" />
        <ol className={styles.tickets} data-cy="landing-steps">
          {STEPS.map((step) => (
            <li key={step.n} className={styles.ticketItem}>
              <div className={styles.ticket} data-cy={`landing-step-${step.n}`}>
                <span className={styles.clip} aria-hidden="true" />
                <div className={styles.paper}>
                  <p className={styles.ticketHeader}>
                    #{String(step.n).padStart(2, '0')} · {t(step.tagKey)}
                  </p>
                  <h3 className={styles.h3}>{t(step.titleKey)}</h3>
                  <p className={styles.muted}>{t(step.bodyKey, { recipesAt: RECIPES_AT, menusAt: MENUS_AT })}</p>
                </div>
              </div>
            </li>
          ))}
        </ol>
      </section>

      {showDishes ? (
        <div className={styles.section} data-cy="landing-dishes">
          {featured.isPending ? (
            <div role="status" aria-label={t('common.loading')} data-cy="landing-examples-loading">
              <ul className={styles.skeletons}>
                <RecipeTicketSkeleton />
                <RecipeTicketSkeleton />
                <RecipeTicketSkeleton />
              </ul>
            </div>
          ) : (
            <TicketRail
              phase="idle"
              headingId="landing-dishes-heading"
              title={t('landing.dishesTitle')}
              printingTitle={t('landing.dishesTitle')}
              count={dishes.length}
              headingDataCy="landing-dishes-title"
              gridDataCy="landing-examples"
              data-cy="landing-dishes-rail"
            >
              {dishes.map((recipe, index) => (
                <RecipeTicket
                  key={recipe.recipeId}
                  variant="browse"
                  index={index + 1}
                  title={recipe.title}
                  href={paths.recipe(lang, recipe.slug)}
                  course={toCourse(recipe.course)}
                  seed={recipe.slug}
                  imageUrl={mediaUrl(recipe.imageUrl)}
                  totalMinutes={recipe.minutes}
                  diets={recipe.diets}
                  commentCount={recipe.commentCount}
                  {...cardRating(recipe)}
                  {...cardNutrition(recipe)}
                  {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                  isMachineTranslated={recipe.origin === 'user' && recipe.language !== lang}
                  data-cy="landing-example"
                />
              ))}
            </TicketRail>
          )}
          <p className={styles.sub}>{t('landing.dishesSubtitle')}</p>
        </div>
      ) : null}

      {cuisines.length > 0 || courses.length > 0 ? (
        <section className={styles.section} aria-labelledby="landing-browse" data-cy="landing-browse">
          <div className={styles.sectionHead}>
            <h2 id="landing-browse" className={styles.h2}>
              {t('landing.browseTitle')}
            </h2>
            <p className={styles.sub}>{t('landing.browseBody')}</p>
          </div>
          {cuisines.length > 0 ? (
            <div className={styles.group}>
              <h3 className={styles.h3}>{t('landing.cuisineTitle')}</h3>
              <ul className={styles.pills} data-cy="landing-cuisines">
                {cuisines.map((entry) => (
                  <li key={entry.cuisine}>
                    <Link to={paths.cuisineHub(lang, entry.cuisine)} className={styles.pill} data-cy="landing-cuisine">
                      {t(`cuisine.${entry.cuisine}` as 'cuisine.italian', { defaultValue: entry.cuisine })}
                    </Link>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}
          {courses.length > 0 ? (
            <div className={styles.group}>
              <h3 className={styles.h3}>{t('landing.courseTitle')}</h3>
              <ul className={styles.pills} data-cy="landing-courses">
                {courses.map((entry) => (
                  <li key={entry.course}>
                    <Link to={paths.courseHub(lang, entry.course)} className={styles.pill} data-cy="landing-course">
                      {t(`course.${toCourse(entry.course)}`)}
                    </Link>
                  </li>
                ))}
              </ul>
            </div>
          ) : null}
        </section>
      ) : null}

      <section className={styles.section} aria-labelledby="landing-diets" data-cy="landing-diets">
        <div className={styles.sectionHead}>
          <h2 id="landing-diets" className={styles.h2}>
            {t('landing.dietsTitle')}
          </h2>
          <p className={styles.sub}>{t('landing.dietsBody')}</p>
        </div>
        <ul className={styles.pills}>
          {DIETS.map((diet) => (
            <li key={diet}>
              <Link to={paths.diets(lang)} className={styles.pill} data-cy={`landing-diet-${diet}`}>
                {t(`diets.${diet}.title`)}
              </Link>
            </li>
          ))}
        </ul>
        <div>
          <ButtonLink to={paths.diets(lang)} variant="outline" size="lg" iconEnd={<ArrowRightIcon />} data-cy="landing-diets-link">
            {t('landing.dietsLink')}
          </ButtonLink>
        </div>
      </section>

      <section className={styles.section} aria-labelledby="landing-snap-title" data-cy="landing-snap">
        <Card tone="lavender" className={styles.snap}>
          <div className={styles.snapText}>
            <h2 id="landing-snap-title" className={styles.h2}>
              {t('landing.snapTitle')}
            </h2>
            <p className={styles.sub}>{t('landing.snapBody')}</p>
          </div>
          <ButtonLink to={paths.snapMyFridge(lang)} variant="primary" size="lg" iconEnd={<ArrowRightIcon />} data-cy="landing-snap-link">
            {t('landing.snapCta')}
          </ButtonLink>
        </Card>
      </section>

      <section className={styles.plans} aria-labelledby="landing-account-title" data-cy="landing-account">
        <h2 id="landing-account-title" className={styles.srOnly}>
          {t('landing.accountHeading')}
        </h2>
        <Card className={styles.plan} data-cy="landing-guest">
          <h3 className={styles.planTitle}>{t('landing.guestTitle')}</h3>
          <ul className={styles.checks}>
            {GUEST_ITEMS.map((key) => (
              <li key={key} className={styles.check}>
                <CheckIcon className={styles.checkIcon} size={18} />
                {t(key)}
              </li>
            ))}
          </ul>
          <p className={styles.note}>
            <LockIcon />
            {t('landing.guestCant')}
          </p>
        </Card>
        <Card tone="blush" className={styles.plan} data-cy="landing-member">
          <h3 className={styles.planTitle}>{t('landing.memberTitle')}</h3>
          <ul className={styles.checks}>
            {MEMBER_ITEMS.map((key) => (
              <li key={key} className={styles.check}>
                <CheckIcon className={styles.checkIcon} size={18} />
                {t(key)}
              </li>
            ))}
          </ul>
          <ButtonLink to={paths.signup(lang)} variant="primary" size="xl" block className={styles.planCta} data-cy="landing-signup">
            {t('landing.createAccount')}
          </ButtonLink>
        </Card>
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
              <li key={tier} className={styles.tier}>
                <Card tone={tier === 'premium' ? 'blush' : 'plain'} className={styles.plan} data-cy={`landing-tier-${tier}`}>
                  <h3 className={styles.tierTitle}>{t(`landing.tiers.${tier}.title`)}</h3>
                  <ul className={styles.checks}>
                    {TIER_ITEMS.map((item) => (
                      <li key={item} className={styles.check} data-cy={`landing-tier-${tier}-${item}`}>
                        <CheckIcon className={styles.checkIcon} size={18} />
                        {t(`landing.tiers.${tier}.${item}`, tierParams(limits[tier]))}
                      </li>
                    ))}
                  </ul>
                </Card>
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

      <BlogSlot />
      <div className={styles.end} />
    </div>
  );
}
