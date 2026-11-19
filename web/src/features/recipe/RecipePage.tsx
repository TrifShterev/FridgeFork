import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { backLabelKey, previousRoute } from '../../app/previousRoute';
import { getGetRecipeQueryKey, useGetRecipe } from '../../api/generated/endpoints/recipes/recipes';
import type { ImageCreditDto } from '../../api/generated/model/imageCreditDto';
import { Origin } from '../../api/generated/model/origin';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import { Visibility } from '../../api/generated/model/visibility';
import { mediaUrl } from '../../api/http';
import { useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { toCourse, type Course } from '../../ui/catalogue';
import { cx } from '../../ui/cx';
import { formatDuration } from '../../ui/format';
import { BookmarkIcon, ChevronLeftIcon, LeafIcon } from '../../ui/Icon/icons';
import { PlaceholderPhoto } from '../../ui/PlaceholderPhoto/PlaceholderPhoto';
import { Stepper } from '../../ui/Stepper/Stepper';
import { Tag } from '../../ui/Tag/Tag';
import { RecipeComments } from '../comments/RecipeComments';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import { useFridge } from '../fridge/useFridge';
import { RecipeShoppingList } from '../shoppingList/RecipeShoppingList';
import { useListedServings, useSetRecipeListServings } from '../shoppingList/useShoppingList';
import { IngredientRow } from './IngredientRow';
import styles from './RecipePage.module.css';
import { RecipeRating } from './RecipeRating';
import { RecipeSkeleton } from './RecipeSkeleton';

const MIN_SERVINGS = 1;
const MAX_SERVINGS = 50;
const SERVINGS_DELAY_MS = 250;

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

/** Photo credit link: only https URLs are linked (AGENTS rule 8); the name is plain text. */
function isHttps(url: string): boolean {
  return url.startsWith('https://');
}

interface RecipeCoverProps {
  course: Course;
  /** Picks which of the course's placeholder photos is shown (the recipe slug). */
  seed: string;
  /** The photo to show; undefined when there is none or it failed to load (the parent tracks that). */
  photoUrl: string | undefined;
  onPhotoError: (url: string) => void;
  credit: ImageCreditDto | null | undefined;
}

/**
 * The hero cover: the recipe photo with its credit line, or the placeholder photo with its watermark when there is
 * no photo (also when the photo fails to load). Remembering the failed URL resets the fallback for another recipe.
 */
function RecipeCover({ course, seed, photoUrl, onPhotoError, credit }: RecipeCoverProps) {
  const { t } = useTranslation();

  if (photoUrl === undefined) {
    return (
      <div className={styles.cover}>
        <PlaceholderPhoto course={course} seed={seed} data-cy="recipe-cover" />
      </div>
    );
  }
  return (
    <figure className={styles.photoFigure} data-cy="recipe-cover">
      <img
        className={styles.coverPhoto}
        src={photoUrl}
        alt=""
        decoding="async"
        fetchPriority="high"
        onError={() => {
          onPhotoError(photoUrl);
        }}
        data-cy="recipe-photo"
      />
      {credit && isHttps(credit.url) ? (
        <figcaption className={styles.credit}>
          <a
            href={credit.url}
            target="_blank"
            rel="noopener noreferrer nofollow ugc"
            className={styles.creditLink}
            data-cy="recipe-photo-credit"
          >
            {t('recipe.photoCredit', { name: credit.name })}
          </a>
        </figcaption>
      ) : null}
    </figure>
  );
}

/** Screen 6 — Recipe detail: hero facts, servings stepper with scaled ingredients, numbered method. */
export function RecipePage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const cameFrom = previousRoute();
  const { slug = '' } = useParams();
  const [searchParams] = useSearchParams();
  const printRequested = searchParams.get('print') === '1';
  const printed = useRef(false);
  const { requestSave, requestUnsave, requestLogin, requestUpsell } = useSaveGate();
  const signedIn = useIsSignedIn();
  const { recipePrint } = useCapabilities();
  const companyName = useCurrentUser()?.company?.name;
  const savedIds = useSavedIds();
  const { items } = useFridge();
  // null = the recipe's own servings. The stepper updates at once; the request waits for a pause.
  const [requested, setRequested] = useState<number | null>(null);
  // The cover photo URL that failed to load: the cover, course tag and credit all fall back together.
  const [failedPhoto, setFailedPhoto] = useState<string | null>(null);
  // A recipe that is on the user's list opens at the list's servings, unless the stepper was moved.
  const listedServings = useListedServings(slug);
  const wanted = requested ?? listedServings ?? null;
  const servings = useDebouncedValue(wanted, SERVINGS_DELAY_MS);
  const params = servings === null ? undefined : { servings };

  const query = useGetRecipe(encodeURIComponent(slug), params, {
    query: {
      queryKey: [...getGetRecipeQueryKey(encodeURIComponent(slug), params), lang, signedIn],
      placeholderData: keepPreviousData,
      staleTime: 5 * 60_000,
      enabled: slug !== '',
    },
  });
  const recipe = query.data;

  useEffect(() => {
    if (!recipe) return;
    const previous = document.title;
    const own = `${recipe.title} · ${t('common.appName')}`;
    document.title = own;
    return () => {
      if (document.title === own) document.title = previous;
    };
  }, [recipe, t]);

  // The author may print every approved recipe of their own, on any plan; otherwise the plan decides.
  const isApprovedMine = recipe?.isMine === true && (recipe.visibility === Visibility.public || recipe.visibility === Visibility.private);
  const isSavedRecipe = recipe !== undefined && savedIds.recipes.has(recipe.id);
  const canPrint = recipePrint === 'any' || (recipePrint === 'saved' && isSavedRecipe) || isApprovedMine;

  // `?print=1` (from My Recipes): open the print dialog once, after the recipe has loaded.
  useEffect(() => {
    if (!printRequested || printed.current || !recipe || query.isPlaceholderData || !canPrint) return;
    printed.current = true;
    window.print();
  }, [printRequested, recipe, query.isPlaceholderData, canPrint]);

  // The recipe is on the user's list at some servings: the stepper starts there, and moving it updates the list.
  const recipeId = recipe?.id;
  const { mutate: setListServings } = useSetRecipeListServings();

  useEffect(() => {
    if (requested === null || servings === null || recipeId === undefined || listedServings === undefined) return;
    if (servings !== listedServings) setListServings({ recipeId, data: { servings } });
  }, [requested, servings, listedServings, recipeId, setListServings]);

  if (query.isError) return <QueryErrorView error={query.error} onRetry={() => void query.refetch()} />;
  if (!recipe) return <RecipeSkeleton />;

  const fridgeIds = new Set(items.map((item) => item.productId));
  const usedCount = recipe.ingredients.filter((ingredient) => !ingredient.isPantryStaple && fridgeIds.has(ingredient.productId)).length;
  const isWeb = recipe.origin === Origin.web;
  const course = toCourse(recipe.course);
  const imageUrl = mediaUrl(recipe.imageUrl);
  const photoUrl = imageUrl !== undefined && imageUrl !== failedPhoto ? imageUrl : undefined;
  // recipe.servings is the scaled count the API returned; baseServings is what the recipe is written for.
  const shownServings = wanted ?? recipe.baseServings;
  const isSaved = savedIds.recipes.has(recipe.id);
  const isPublic = recipe.visibility === Visibility.public;
  // Saving is for public recipes and for the author's own approved private ones; a pending recipe is not in My Kitchen yet.
  const canSave = isPublic || isApprovedMine;

  return (
    <article className={styles.page} aria-labelledby="recipe-title" data-cy="recipe-page">
      {/* Back goes where the user came from (history), and falls back to the suggestions. The label names that place. */}
      <Link
        to={cameFrom ? `${cameFrom.pathname}${cameFrom.search}` : paths.recipes(lang)}
        className={styles.back}
        onClick={(event) => {
          if (!cameFrom || event.metaKey || event.ctrlKey || event.shiftKey || event.button !== 0) return;
          event.preventDefault();
          void navigate(-1);
        }}
        data-cy="recipe-back"
      >
        <ChevronLeftIcon />
        {t(`recipe.backTo.${backLabelKey(cameFrom)}`)}
      </Link>

      <header className={styles.hero}>
        <RecipeCover course={course} seed={recipe.slug} photoUrl={photoUrl} onPhotoError={setFailedPhoto} credit={recipe.imageCredit} />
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

          {recipe.rating ? (
            <RecipeRating recipeId={recipe.id} slug={recipe.slug} rating={recipe.rating} isMine={recipe.isMine} />
          ) : null}

          <div className={styles.actions}>
            {canSave ? (
              <Button
                variant="primary"
                size="lg"
                iconStart={<BookmarkIcon size={18} filled={isSaved} />}
                aria-pressed={isSaved}
                onClick={() => {
                  if (isSaved) requestUnsave({ kind: 'recipe', recipeId: recipe.id });
                  else {
                    requestSave({
                      kind: 'recipe',
                      recipeId: recipe.id,
                      slug: recipe.slug,
                    });
                  }
                }}
                data-cy="recipe-save"
              >
                {isSaved ? t('recipeCard.saved') : t('recipeCard.save')}
              </Button>
            ) : null}
            <Button
              variant="outline"
              size="lg"
              onClick={() => {
                // A guest is sent to the plans page and comes back to this recipe after logging in.
                if (!signedIn) {
                  requestLogin('print');
                  return;
                }
                // Free: never. Pro: saved recipes only. Premium and above: any recipe. The author: every approved recipe of their own.
                if (canPrint) window.print();
                else requestUpsell('print');
              }}
              data-cy="recipe-print"
            >
              {t('recipe.print')}
            </Button>
          </div>
          {recipe.diets.length > 0 ? (
            <ul className={styles.diets} aria-label={t('recipe.dietsLabel')} data-cy="recipe-diets">
              {recipe.diets.map((diet) => (
                <li key={diet} data-cy={`recipe-diet-${diet}`}>
                  <Tag tone="diet" icon={<LeafIcon size={12} />}>
                    {t(`diets.${diet}.title`)}
                  </Tag>
                </li>
              ))}
            </ul>
          ) : null}
        </div>
      </header>

      <div className={styles.body}>
        <section className={styles.ingredients} aria-labelledby="recipe-ingredients-title" data-cy="recipe-ingredients">
          <h2 id="recipe-ingredients-title" className={styles.h2}>
            {t('recipe.ingredients')}
          </h2>
          <Stepper
            className={styles.stepper}
            label={t('recipe.servings')}
            value={shownServings}
            min={MIN_SERVINGS}
            max={MAX_SERVINGS}
            formatValue={(value) => t('recipeCard.servings', { count: value })}
            onChange={setRequested}
            data-cy="recipe-servings"
          />
          <ul className={styles.ingredientList} aria-busy={query.isPlaceholderData}>
            {ingredientKeys(recipe.ingredients).map(([key, ingredient]) => (
              <IngredientRow key={key} ingredient={ingredient} inFridge={fridgeIds.has(ingredient.productId)} />
            ))}
          </ul>
        </section>

        {/* Public recipes and the author's own approved ones (public or private) can be shopped for; pending or rejected ones cannot. */}
        {canSave ? (
          <RecipeShoppingList
            className={styles.shopping}
            recipeId={recipe.id}
            title={recipe.title}
            defaultServings={recipe.baseServings}
            shownServings={shownServings}
            ingredients={recipe.ingredients}
            fridgeIds={fridgeIds}
            busy={query.isPlaceholderData}
          />
        ) : null}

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

        {isPublic ? <RecipeComments recipeId={recipe.id} className={styles.comments} /> : null}
      </div>
    </article>
  );
}
