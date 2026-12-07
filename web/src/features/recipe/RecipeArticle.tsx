import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { ImageCreditDto } from '../../api/generated/model/imageCreditDto';
import { Origin } from '../../api/generated/model/origin';
import type { RecipeDetailDto } from '../../api/generated/model/recipeDetailDto';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import { Visibility } from '../../api/generated/model/visibility';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { toCourse, type Course } from '../../ui/catalogue';
import { cx } from '../../ui/cx';
import { formatDuration } from '../../ui/format';
import { LeafIcon } from '../../ui/Icon/icons';
import { PlaceholderPhoto } from '../../ui/PlaceholderPhoto/PlaceholderPhoto';
import { RecipeTicket } from '../../ui/RecipeTicket/RecipeTicket';
import { SourceLink } from '../../ui/SourceLink/SourceLink';
import { DietAllergyNote } from '../../ui/DietAllergyNote/DietAllergyNote';
import { Tag } from '../../ui/Tag/Tag';
import { cardRating } from '../results/cardRating';
import { TicketRail } from '../spin/TicketRail';
import { IngredientRow } from './IngredientRow';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import styles from './RecipeArticle.module.css';
import { CC_BY_SA_URL, recipeCrumbs } from './recipeSeo';

/** The hero photo's intrinsic size: reserves the space (no layout shift); the photo is cropped to the box by CSS. */
const PHOTO_WIDTH = 960;
const PHOTO_HEIGHT = 640;

/** The same product can be on several lines ("for the sauce"), so repeats get a counter in their key. */
function ingredientKeys(ingredients: readonly RecipeIngredientDto[]): [string, RecipeIngredientDto][] {
  const seen = new Map<string, number>();
  return ingredients.map((ingredient) => {
    const count = seen.get(ingredient.productId) ?? 0;
    seen.set(ingredient.productId, count + 1);
    return [`${ingredient.productId}-${count}`, ingredient];
  });
}

const courseClass: Record<Course, string | undefined> = {
  starter: styles.courseStarter,
  main: styles.courseMain,
  dessert: styles.courseDessert,
  side: styles.courseOther,
  drink: styles.courseOther,
  other: styles.courseOther,
};

/** "2026-11-01T10:00:00Z" as "1 Nov 2026". UTC and a fixed locale, so the server and the browser print the same text. */
function formatUpdated(lang: Language, iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeZone: 'UTC' }).format(date);
}

/** Photo credit link: only https URLs are linked (AGENTS rule 8); the name is plain text. */
function isHttps(url: string): boolean {
  return url.startsWith('https://');
}

interface CoverProps {
  title: string;
  course: Course;
  seed: string;
  photoUrl: string | undefined;
  onPhotoError: ((url: string) => void) | undefined;
  credit: ImageCreditDto | null | undefined;
}

/** The recipe photo with its credit, or the decorative placeholder photo when there is none. */
function Cover({ title, course, seed, photoUrl, onPhotoError, credit }: CoverProps) {
  const { t } = useTranslation();
  if (photoUrl === undefined) {
    return (
      <div className={styles.cover}>
        <PlaceholderPhoto course={course} seed={seed} priority data-cy="recipe-cover" />
      </div>
    );
  }
  return (
    <figure className={styles.photoFigure} data-cy="recipe-cover">
      {/* The cover is the page's LCP element: React hoists this hint into <head> (server render, edge and client alike). */}
      <link rel="preload" as="image" href={photoUrl} fetchPriority="high" />
      <img
        className={styles.coverPhoto}
        src={photoUrl}
        alt={title}
        width={PHOTO_WIDTH}
        height={PHOTO_HEIGHT}
        decoding="async"
        fetchPriority="high"
        onError={
          onPhotoError
            ? () => {
                onPhotoError(photoUrl);
              }
            : undefined
        }
        data-cy="recipe-photo"
      />
      {credit && isHttps(credit.url) ? (
        <figcaption className={styles.credit}>
          <a href={credit.url} target="_blank" rel="noopener noreferrer nofollow ugc" className={styles.creditLink} data-cy="recipe-photo-credit">
            {t('recipe.photoCredit', { name: credit.name })}
          </a>
        </figcaption>
      ) : null}
    </figure>
  );
}

/** Where the recipe comes from: the dataset licence, the followed gotvach.bg link, or the web source link. */
function Attribution({ recipe }: { recipe: RecipeDetailDto }) {
  const { t } = useTranslation();
  const source = recipe.contentSource;
  if (source === 'kaggle') {
    return (
      <section className={styles.attribution} aria-labelledby="recipe-source-title" data-cy="recipe-attribution">
        <h2 id="recipe-source-title" className={styles.h3}>
          {t('recipe.sourceTitle')}
        </h2>
        <p className={styles.attributionText} data-cy="recipe-attribution-kaggle">
          {t('recipe.attributionKaggle')}
        </p>
        <a href={CC_BY_SA_URL} target="_blank" rel="license noopener noreferrer" className={styles.attributionLink} data-cy="recipe-attribution-licence">
          {t('recipe.attributionLicence')}
        </a>
      </section>
    );
  }
  if (source === 'gotvach' && recipe.sourceUrl) {
    return (
      <section className={styles.attribution} aria-labelledby="recipe-source-title" data-cy="recipe-attribution">
        <h2 id="recipe-source-title" className={styles.h3}>
          {t('recipe.sourceTitle')}
        </h2>
        <p className={styles.attributionText}>{t('recipe.attributionSite')}</p>
        <SourceLink href={recipe.sourceUrl} kind="catalogue" data-cy="recipe-attribution-source" />
      </section>
    );
  }
  if (source === 'web' && recipe.sourceUrl) {
    return (
      <section className={styles.attribution} aria-labelledby="recipe-source-title" data-cy="recipe-attribution">
        <h2 id="recipe-source-title" className={styles.h3}>
          {t('recipe.sourceTitle')}
        </h2>
        <p className={styles.attributionText}>{t('recipe.attributionWeb')}</p>
        <SourceLink href={recipe.sourceUrl} kind="web" data-cy="recipe-attribution-source" />
      </section>
    );
  }
  return null;
}

export interface RecipeArticleProps {
  recipe: RecipeDetailDto;
  /** The page language. A prop (not read from the router), so the article also renders on the server. */
  lang: Language;
  /** The servings the amounts are shown for. */
  shownServings: number;
  /** Product ids in the user's fridge. Undefined: the fridge is not known (server render), so no "In your fridge" or "Missing" chips. */
  fridgeIds?: ReadonlySet<string> | undefined;
  /** The photo URL to show. Undefined: the recipe has none, or it failed to load (the placeholder photo is shown). */
  photoUrl?: string | undefined;
  /** The photo failed to load (the page remembers it and falls back to the placeholder). */
  onPhotoError?: ((url: string) => void) | undefined;
  /** The name of the user's company, for the "Shared within" tag. */
  companyName?: string | undefined;
  /** The ingredient list is being refreshed for other servings. */
  busy?: boolean;
  /** Slot: the back link or the mobile top bar, above the breadcrumb. */
  topBar?: ReactNode;
  /** Slot: the Fork-o-meter card (interactive). */
  rating?: ReactNode;
  /** Slot: Save, Add to cookbook, Plan it, Print (interactive). */
  actions?: ReactNode;
  /** Slot: the servings stepper (interactive). */
  servingsControl?: ReactNode;
  /** Slot: the recipe's shopping list card (interactive). */
  shopping?: ReactNode;
  /** Slot: the comments section (interactive). */
  comments?: ReactNode;
}

/**
 * The body of a recipe page: breadcrumb, hero, ingredients, method, attribution and the related-recipes row. It takes all
 * its data through props and fetches nothing, so the edge function can render it with `renderToString`. The interactive
 * parts (rating, actions, servings stepper, shopping list, comments) come in as slots and are simply absent on the server.
 */
export function RecipeArticle({
  recipe,
  lang,
  shownServings,
  fridgeIds,
  photoUrl,
  onPhotoError,
  companyName,
  busy = false,
  topBar,
  rating,
  actions,
  servingsControl,
  shopping,
  comments,
}: RecipeArticleProps) {
  const { t } = useTranslation();
  const course = toCourse(recipe.course);
  const isWeb = recipe.origin === Origin.web;
  const crumbs = recipeCrumbs(recipe, lang, t);
  const usedCount = fridgeIds
    ? recipe.ingredients.filter((ingredient) => !ingredient.isPantryStaple && fridgeIds.has(ingredient.productId)).length
    : 0;
  const updated = formatUpdated(lang, recipe.updatedAt);

  return (
    <article className={styles.page} aria-labelledby="recipe-title" data-cy="recipe-page">
      {topBar}

      <nav aria-label={t('recipe.crumbsLabel')} className={styles.crumbs} data-cy="recipe-breadcrumb">
        <ol className={styles.crumbList}>
          {crumbs.map((crumb) => (
            <li key={crumb.to ?? 'current'} className={styles.crumb}>
              {crumb.to ? (
                <Link to={crumb.to} className={styles.crumbLink} data-cy="recipe-breadcrumb-link">
                  {crumb.name}
                </Link>
              ) : (
                <span aria-current="page" className={styles.crumbCurrent} data-cy="recipe-breadcrumb-current">
                  {crumb.name}
                </span>
              )}
            </li>
          ))}
        </ol>
      </nav>

      <header className={styles.hero}>
        <Cover title={recipe.title} course={course} seed={recipe.slug} photoUrl={photoUrl} onPhotoError={onPhotoError} credit={recipe.imageCredit} />
        <div className={styles.heroText}>
          <div className={styles.tags}>
            <Tag size="large" className={cx(styles.courseTag, courseClass[course])} data-cy="recipe-course">
              {t(`course.${course}`)}
            </Tag>
            {usedCount > 0 ? (
              <Tag tone="success" size="large" data-cy="recipe-uses">
                {t('recipeCard.uses', { count: usedCount })}
              </Tag>
            ) : null}
            {recipe.visibility === Visibility.private ? (
              <Tag tone="neutral" size="large" data-cy="recipe-tag-private">
                {t('recipe.privateTag')}
              </Tag>
            ) : null}
            {recipe.visibility === Visibility.pending ? (
              <Tag tone="notice" size="large" data-cy="recipe-tag-pending">
                {t('recipe.pendingTag')}
              </Tag>
            ) : null}
            {recipe.isCompanyShared === true ? (
              <Tag tone="pantry" size="large" data-cy="recipe-tag-company-shared">
                {companyName ? t('recipe.companySharedTag', { company: companyName }) : t('recipe.companySharedTagPlain')}
              </Tag>
            ) : null}
            {isWeb ? (
              <Tag tone="notice" size="large" data-cy="recipe-tag-web">
                {t('tags.web')}
              </Tag>
            ) : null}
            {isWeb && recipe.language !== lang ? (
              <Tag tone="notice" size="large" data-cy="recipe-tag-translated">
                {t('tags.autoTranslated')}
              </Tag>
            ) : null}
          </div>
          <h1 id="recipe-title" className={styles.title} data-cy="recipe-title">
            {recipe.title}
          </h1>
          {recipe.authorName ? (
            <p className={styles.byline} data-cy="recipe-author">
              {t('recipe.author', { name: recipe.authorName })}
            </p>
          ) : null}
          {recipe.description ? (
            <p className={styles.description} data-cy="recipe-description">
              {recipe.description}
            </p>
          ) : null}

          <dl className={styles.facts}>
            <div className={styles.fact} data-cy="recipe-fact-time">
              <dt>{t('recipe.time')}</dt>
              <dd>{formatDuration(t, recipe.minutes)}</dd>
            </div>
            {recipe.difficulty ? (
              <div className={styles.fact} data-cy="recipe-fact-level">
                <dt>{t('recipe.level')}</dt>
                <dd>{t(`difficulty.${recipe.difficulty}`)}</dd>
              </div>
            ) : null}
            <div className={styles.fact} data-cy="recipe-fact-servings">
              <dt>{t('recipe.servings')}</dt>
              <dd>{shownServings}</dd>
            </div>
          </dl>

          {updated ? (
            <p className={styles.updated} data-cy="recipe-updated">
              <time dateTime={recipe.updatedAt}>{t('recipe.updated', { date: updated })}</time>
            </p>
          ) : null}

          {rating}
          {actions ? <div className={styles.actions}>{actions}</div> : null}

          {recipe.diets.length > 0 ? (
            <>
              <ul className={styles.diets} aria-label={t('recipe.dietsLabel')} data-cy="recipe-diets">
                {recipe.diets.map((diet) => (
                  <li key={diet} data-cy={`recipe-diet-${diet}`}>
                    <Tag tone="diet" icon={<LeafIcon size={12} />}>
                      {t(`diets.${diet}.title`)}
                    </Tag>
                  </li>
                ))}
              </ul>
              <DietAllergyNote compact />
            </>
          ) : null}
        </div>
      </header>

      <div className={styles.body}>
        <section className={styles.ingredients} aria-labelledby="recipe-ingredients-title" data-cy="recipe-ingredients">
          <h2 id="recipe-ingredients-title" className={styles.h2}>
            {t('recipe.ingredients')}
          </h2>
          {servingsControl}
          <ul className={styles.ingredientList} aria-busy={busy}>
            {ingredientKeys(recipe.ingredients).map(([key, ingredient]) => (
              <IngredientRow key={key} ingredient={ingredient} lang={lang} inFridge={fridgeIds ? fridgeIds.has(ingredient.productId) : undefined} />
            ))}
          </ul>
          {recipe.ingredients.some((ingredient) => ingredient.isPantryStaple) ? (
            <BlogLink article={BLOG_ARTICLE.pantryStaples} textKey="blogLinks.pantryWhat" data-cy="recipe-pantry-blog-link" />
          ) : null}
        </section>

        {shopping}

        <section className={styles.method} aria-labelledby="recipe-method-title" data-cy="recipe-method">
          <h2 id="recipe-method-title" className={styles.h2}>
            {t('recipe.method')}
          </h2>
          <ol className={styles.steps}>
            {recipe.steps.map((step) => (
              <li key={step.number} className={styles.step} data-cy="recipe-step">
                <span className={styles.stepNumber} aria-hidden="true">
                  {step.number}
                </span>
                {/* Plain text only: recipe text is never rendered as HTML. */}
                <p className={styles.stepText}>{step.text}</p>
              </li>
            ))}
          </ol>
        </section>

        <Attribution recipe={recipe} />

        {comments}
      </div>

      {recipe.related.length > 0 ? (
        <section className={styles.related} data-cy="recipe-related">
          <TicketRail
            phase="idle"
            headingId="recipe-related-title"
            title={t('recipe.related')}
            printingTitle={t('recipe.related')}
            count={recipe.related.length}
            headingDataCy="recipe-related-title"
            gridDataCy="recipe-related-list"
            data-cy="recipe-related-rail"
          >
            {recipe.related.map((related, index) => (
              <RecipeTicket
                key={related.recipeId}
                variant="browse"
                index={index + 1}
                title={related.title}
                href={paths.recipe(lang, related.slug)}
                course={toCourse(related.course)}
                seed={related.slug}
                imageUrl={mediaUrl(related.imageUrl)}
                totalMinutes={related.minutes}
                diets={related.diets}
                commentCount={related.commentCount}
                {...cardRating(related)}
                {...(related.difficulty ? { difficulty: related.difficulty } : {})}
                isWebRecipe={related.origin === 'web'}
                isMachineTranslated={related.origin === 'web' && related.language !== lang}
                data-cy="recipe-related-ticket"
              />
            ))}
          </TicketRail>
        </section>
      ) : null}
    </article>
  );
}
