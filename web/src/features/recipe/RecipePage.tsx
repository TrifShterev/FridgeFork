import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { backLabelKey, previousRoute } from '../../app/previousRoute';
import { useGetRecipe } from '../../api/generated/endpoints/recipes/recipes';
import { Visibility } from '../../api/generated/model/visibility';
import { useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { JsonLd } from '../../seo/JsonLd';
import { absoluteUrl, buildPageUrl } from '../../seo/meta';
import { recipeGraph } from '../../seo/schema';
import { NoIndexHead, SeoHead } from '../../seo/SeoHead';
import { Button } from '../../ui/Button/Button';
import { BookmarkIcon, ChevronLeftIcon, PrintIcon } from '../../ui/Icon/icons';
import { Stepper } from '../../ui/Stepper/Stepper';
import { RecipeComments } from '../comments/RecipeComments';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import { useFridge } from '../fridge/useFridge';
import { RecipeKitchenActions } from '../kitchen/RecipeKitchenActions';
import { RecipeShoppingList } from '../shoppingList/RecipeShoppingList';
import { useListedServings, useSetRecipeListServings } from '../shoppingList/useShoppingList';
import { RecipeArticle } from './RecipeArticle';
import styles from './RecipePage.module.css';
import { RecipeRating } from './RecipeRating';
import { recipeQueryKey } from './recipeQuery';
import { recipeCrumbs, recipeDescription, recipeLanguages, recipePhoto, recipeSchemaInput } from './recipeSeo';
import { RecipeSkeleton } from './RecipeSkeleton';

const MIN_SERVINGS = 1;
const MAX_SERVINGS = 50;
const SERVINGS_DELAY_MS = 250;

/** Screen 6: the recipe page. Fetching, gates and head tags live here; the page body is `RecipeArticle`. */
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
  // The cover photo URL that failed to load: the cover falls back to the placeholder.
  const [failedPhoto, setFailedPhoto] = useState<string | null>(null);
  // A recipe that is on the user's list opens at the list's servings, unless the stepper was moved.
  const listedServings = useListedServings(slug);
  const wanted = requested ?? listedServings ?? null;
  const servings = useDebouncedValue(wanted, SERVINGS_DELAY_MS);
  const params = servings === null ? undefined : { servings };

  const query = useGetRecipe(encodeURIComponent(slug), params, {
    query: {
      queryKey: recipeQueryKey(slug, params, lang, signedIn),
      placeholderData: keepPreviousData,
      staleTime: 5 * 60_000,
      enabled: slug !== '',
    },
  });
  const recipe = query.data;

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
  const imageUrl = recipePhoto(recipe);
  const photoUrl = imageUrl !== undefined && imageUrl !== failedPhoto ? imageUrl : undefined;
  // recipe.servings is the scaled count the API returned; baseServings is what the recipe is written for.
  const shownServings = wanted ?? recipe.baseServings;
  const isSaved = savedIds.recipes.has(recipe.id);
  const isPublic = recipe.visibility === Visibility.public;
  // Saving is for public recipes and for the author's own approved private ones; a pending recipe is not in My Kitchen yet.
  const canSave = isPublic || isApprovedMine;

  // Head: an indexable recipe gets its canonical, hreflang (only the languages it is shown in) and JSON-LD. Anything else
  // (gotvach.bg content, private or pending recipes) gets `noindex,nofollow` and nothing else.
  const path = `/recipes/${encodeURIComponent(recipe.slug)}`;
  const { languages, canonical } = recipeLanguages(recipe, lang);
  const crumbs = recipeCrumbs(recipe, lang, t);
  const head = recipe.isIndexable ? (
    <>
      <SeoHead
        title={recipe.title}
        description={recipeDescription(recipe, t)}
        path={path}
        language={canonical}
        languages={languages}
        type="article"
        {...(imageUrl ? { image: imageUrl, imageAlt: recipe.title } : {})}
      />
      <JsonLd
        data={recipeGraph({
          page: { url: buildPageUrl(canonical, path), name: recipe.title, description: recipeDescription(recipe, t), inLanguage: canonical },
          recipe: recipeSchemaInput(recipe, lang, t),
          crumbs: crumbs.map((crumb) => ({
            name: crumb.name,
            url: crumb.to ? absoluteUrl(crumb.to) : buildPageUrl(canonical, path),
          })),
        })}
      />
    </>
  ) : (
    <NoIndexHead title={recipe.title} />
  );

  const topBar = (
    // Back goes where the user came from (history), and falls back to the suggestions. The label names that place.
    <div className={styles.topBar} data-cy="recipe-topbar">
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
    </div>
  );

  const actions = (
    <>
      {canSave ? (
        <Button
          variant="primary"
          size="lg"
          iconStart={<BookmarkIcon size={18} filled={isSaved} />}
          aria-pressed={isSaved}
          onClick={() => {
            if (isSaved) requestUnsave({ kind: 'recipe', recipeId: recipe.id });
            else requestSave({ kind: 'recipe', recipeId: recipe.id, slug: recipe.slug });
          }}
          data-cy="recipe-save"
        >
          {isSaved ? t('recipeCard.saved') : t('recipeCard.save')}
        </Button>
      ) : null}
      {canSave ? <RecipeKitchenActions variant="page" recipeId={recipe.id} title={recipe.title} /> : null}
      <Button
        variant="outline"
        size="lg"
        iconStart={<PrintIcon size={18} />}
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
    </>
  );

  return (
    <>
      {head}
      <RecipeArticle
        recipe={recipe}
        lang={lang}
        shownServings={shownServings}
        fridgeIds={fridgeIds}
        photoUrl={photoUrl}
        onPhotoError={setFailedPhoto}
        companyName={companyName}
        busy={query.isPlaceholderData}
        topBar={topBar}
        rating={recipe.rating ? <RecipeRating recipeId={recipe.id} slug={recipe.slug} rating={recipe.rating} isMine={recipe.isMine} /> : null}
        actions={actions}
        servingsControl={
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
        }
        // Public recipes and the author's own approved ones (public or private) can be shopped for; pending or rejected ones cannot.
        shopping={
          canSave ? (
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
          ) : null
        }
        comments={isPublic ? <RecipeComments recipeId={recipe.id} count={recipe.commentCount} className={styles.comments} /> : null}
      />
    </>
  );
}
