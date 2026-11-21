import { useQueryClient } from '@tanstack/react-query';
import { lazy, Suspense, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation, useSearchParams } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import {
  getGetDashboardQueryKey,
  useListMyRecipes,
  useRemoveSavedRecipe,
  useSaveRecipe,
} from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { PlusIcon } from '../../ui/Icon/icons';
import { toCourse } from '../../ui/catalogue';
import { cx } from '../../ui/cx';
import { formatDate } from '../../ui/format';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { Tag } from '../../ui/Tag/Tag';
import { RecipeCardSkeleton, Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tabs } from '../../ui/Tabs/Tabs';
import { useToast } from '../../ui/Toast/toastContext';
import { cardRating } from '../results/cardRating';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { MIN_SEARCH_LENGTH } from '../kitchen/kitchenData';
import { KitchenSearchBox, KitchenSearchResults } from '../kitchen/KitchenSearch';
import { useKitchenSearchState } from '../kitchen/useKitchenSearchState';
import { MenusTab } from '../kitchen/menus/MenusTab';
import { KitchenAddToList } from '../kitchen/KitchenAddToList';
import { RecipeKitchenActions } from '../kitchen/RecipeKitchenActions';
import { CompanyRecipesSection } from '../company/CompanyRecipesSection';
import { ShoppingList } from '../shoppingList/ShoppingList';
import { ShoppingListFloat } from '../shoppingList/ShoppingListFloat';
import { UpsellPrompt } from '../pro/UpsellPrompt';
import styles from './Dashboard.module.css';
import { readListCollapsed, writeListCollapsed } from './listCollapseStorage';
import { useDashboard } from './useDashboard';

// The calendar and the cookbooks load when their tab opens.
const CookbooksTab = lazy(async () => ({ default: (await import('../kitchen/cookbooks/CookbooksTab')).CookbooksTab }));
const PlannerTab = lazy(async () => ({ default: (await import('../kitchen/planner/PlannerTab')).PlannerTab }));

const TABS = ['recipes', 'menus', 'cookbooks', 'planner'] as const;
type KitchenTab = (typeof TABS)[number];

function toTabId(value: string | null): KitchenTab {
  return TABS.find((tab) => tab === value) ?? 'recipes';
}

/** The name in the greeting: the display name, else the part of the email before the @. */
function greetingName(user: CurrentUserDto | null): string {
  if (user === null) return '';
  const display = user.displayName?.trim() ?? '';
  return display !== '' ? display : (user.email.split('@')[0] ?? '');
}

function DashboardSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.page} data-cy="dashboard-loading">
      <Skeleton shape="heading" width="md" />
      <div className={styles.grid}>
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
      </div>
    </SkeletonGroup>
  );
}

function TabFallback({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} data-cy="kitchen-tab-loading">
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

/**
 * My Kitchen: the signed-in user's saved recipes, menus, cookbooks and meal planner, with a search across them. The
 * shopping list, the banners and the search sit above the tabs (`?tab=recipes|menus|cookbooks|planner`). Guests are sent to the
 * login page and come back here. Recipes and menus each show a count and the plan's cap; saves hidden by a
 * downgrade are kept and announced in a banner; recipes that were taken off the site are listed so they can be removed.
 */
export function DashboardPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const location = useLocation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const capabilities = useCapabilities();
  const user = useCurrentUser();
  const toast = useToast();
  const queryClient = useQueryClient();
  const query = useDashboard(signedIn);
  const removeRecipe = useRemoveSavedRecipe();
  const saveRecipeAgain = useSaveRecipe();
  const listRef = useRef<HTMLDivElement>(null);
  const myRecipes = useListMyRecipes({ query: { enabled: signedIn && capabilities.canSubmitRecipes, staleTime: 30_000 } });
  const [searchParams, setSearchParams] = useSearchParams();
  const search = useKitchenSearchState();
  const tab = toTabId(searchParams.get('tab'));
  // Shopping list show/hide. A #shopping-list deep link opens it (the choice stored in the browser is not changed).
  const [storedCollapsed, setStoredCollapsed] = useState(readListCollapsed);
  // The deep link opens the list once per arrival (session-only override); the user's toggle always wins afterwards.
  const [openedForKey, setOpenedForKey] = useState<string | null>(null);
  const [override, setOverride] = useState<boolean | null>(null);
  const deepLinked = location.hash === '#shopping-list';
  if (deepLinked && openedForKey !== location.key) {
    setOpenedForKey(location.key);
    setOverride(false);
  }
  const listCollapsed = override ?? storedCollapsed;
  const toggleList = () => {
    const next = !listCollapsed;
    setOverride(null);
    setStoredCollapsed(next);
    writeListCollapsed(next);
  };

  if (bootstrapping) return <DashboardSkeleton label={t('common.loading')} />;
  if (!signedIn) {
    const next = encodeURIComponent(`${location.pathname}${location.search}`);
    return <Navigate to={`${paths.login(lang)}?next=${next}`} replace />;
  }
  if (query.isError) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  if (!query.data) return <DashboardSkeleton label={t('common.loading')} />;

  const data = query.data;
  const name = greetingName(user);
  const recipeRemovingId = removeRecipe.isPending ? removeRecipe.variables.recipeId : null;
  const limit = data.savedRecipeLimit;
  const atLimit = limit !== null && data.savedRecipeCount >= limit;
  const nothingSaved = data.recipes.length === 0 && data.unavailableRecipeIds.length === 0 && data.menus.length === 0;
  // Searching replaces the tabs once there is enough to look for.
  const searching = search.text.trim().length >= MIN_SEARCH_LENGTH;

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
  };
  const failed = () => {
    toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'dashboard-error-toast' });
  };
  /** The success toast, with Undo when the recipe can be saved again (not when it left the site). */
  const removed = (message: string, recipeId: string | null) => {
    toast.show({
      message,
      tone: 'success',
      'data-cy': 'dashboard-removed-toast',
      ...(recipeId
        ? {
            action: {
              label: t('common.undo'),
              onClick: () => {
                saveRecipeAgain.mutate({ recipeId }, { onSuccess: refresh, onError: failed });
              },
            },
          }
        : {}),
    });
    refresh();
  };
  const onRemoveRecipe = (recipeId: string, isMine: boolean, undoable: boolean) => {
    removeRecipe.mutate(
      { recipeId },
      {
        onSuccess: () => {
          removed(t(isMine ? 'dashboard.removedOwn' : 'saved.recipeRemoved'), undoable ? recipeId : null);
        },
        onError: failed,
      },
    );
  };

  const recipesTab = (
    <div className={styles.tabBody}>
      {capabilities.canSubmitRecipes ? (
        <section
          className={cx(styles.myRecipes, styles.noPrint)}
          aria-labelledby="dashboard-my-recipes-title"
          data-cy="dashboard-my-recipes"
        >
          <div className={styles.myRecipesText}>
            <h2 id="dashboard-my-recipes-title" className={styles.myRecipesTitle}>
              {t('dashboard.myRecipesTitle')}
            </h2>
            <p className={styles.sectionLead}>{t('dashboard.myRecipesBody')}</p>
            {myRecipes.data ? (
              <p className={styles.savedOn} data-cy="dashboard-my-recipes-count">
                {t('dashboard.myRecipesCount', { count: myRecipes.data.items.length })}
              </p>
            ) : null}
          </div>
          <div className={styles.myRecipesActions}>
            <ButtonLink to={paths.myRecipeNew(lang)} variant="primary" size="lg" iconStart={<PlusIcon />} data-cy="dashboard-add-recipe">
              {t('dashboard.addRecipe')}
            </ButtonLink>
            <ButtonLink to={paths.myRecipes(lang)} variant="outline" size="lg" data-cy="dashboard-my-recipes-link">
              {t('dashboard.myRecipesLink')}
            </ButtonLink>
          </div>
        </section>
      ) : null}

      {user?.company ? <CompanyRecipesSection company={user.company.name} /> : null}

      {nothingSaved ? (
        <section className={styles.empty} aria-live="polite" data-cy="dashboard-empty">
          <h2 className={styles.emptyTitle}>{t('dashboard.emptyTitle')}</h2>
          <p className={styles.emptyBody}>{t('dashboard.emptyBody')}</p>
          <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="dashboard-empty-cta">
            {t('dashboard.emptyCta')}
          </ButtonLink>
        </section>
      ) : null}

      {data.recipes.length > 0 ? (
        <section className={styles.section} aria-labelledby="dashboard-recipes-title" data-cy="dashboard-recipes">
          <h2 id="dashboard-recipes-title" className={styles.h2}>
            {t('dashboard.recipesTitle')}
          </h2>
          <ul className={styles.grid}>
            {data.recipes.map(({ recipe, savedAt, isMine }) => (
              <li key={recipe.recipeId} className={styles.item}>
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
                  data-cy="dashboard-recipe"
                />
                <div className={styles.itemFoot}>
                  <span className={styles.savedOn}>
                    {t('dashboard.savedOn', { date: formatDate(lang, savedAt) })}
                    {isMine ? (
                      <>
                        {' '}
                        <Tag tone="pantry" data-cy="dashboard-recipe-mine">
                          {t('dashboard.mineTag')}
                        </Tag>
                      </>
                    ) : null}
                  </span>
                  <div className={cx(styles.itemActions, styles.noPrint)}>
                    <KitchenAddToList recipeIds={[recipe.recipeId]} title={recipe.title} data-cy="dashboard-recipe-add-to-list" />
                    <RecipeKitchenActions recipeId={recipe.recipeId} title={recipe.title} />
                    <Button
                      variant="outline"
                      size="sm"
                      loading={recipeRemovingId === recipe.recipeId}
                      aria-label={t('dashboard.removeRecipe', { title: recipe.title })}
                      onClick={() => {
                        onRemoveRecipe(recipe.recipeId, isMine, true);
                      }}
                      data-cy="dashboard-recipe-remove"
                    >
                      {t('dashboard.remove')}
                    </Button>
                  </div>
                </div>
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {data.unavailableRecipeIds.length > 0 ? (
        <section
          className={cx(styles.section, styles.noPrint)}
          aria-labelledby="dashboard-unavailable-title"
          data-cy="dashboard-unavailable"
        >
          <h2 id="dashboard-unavailable-title" className={styles.h2}>
            {t('dashboard.unavailableTitle')}
          </h2>
          <p className={styles.sectionLead}>{t('dashboard.unavailableBody')}</p>
          <ul className={styles.rows}>
            {data.unavailableRecipeIds.map((recipeId) => (
              <li key={recipeId} className={styles.row} data-cy="dashboard-unavailable-item">
                <span>{t('dashboard.unavailableItem')}</span>
                <Button
                  variant="outline"
                  size="sm"
                  loading={recipeRemovingId === recipeId}
                  onClick={() => {
                    onRemoveRecipe(recipeId, false, false);
                  }}
                  data-cy="dashboard-unavailable-remove"
                >
                  {t('dashboard.remove')}
                </Button>
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </div>
  );

  return (
    <div className={styles.page} data-cy="dashboard-page">
      <header className={styles.head}>
        <div className={styles.headText}>
          <h1 className={styles.title} data-cy="dashboard-title">
            {name === '' ? t('dashboard.titleNoName') : t('dashboard.title', { name })}
          </h1>
          <p className={styles.lead}>{t('dashboard.lead')}</p>
          <p className={styles.count} data-cy="dashboard-count">
            {limit === null
              ? t('dashboard.count', { count: data.savedRecipeCount })
              : t('dashboard.countLimit', { count: data.savedRecipeCount, limit })}
          </p>
        </div>
        <div className={cx(styles.headActions, styles.noPrint)}>
          <ButtonLink to={paths.account(lang)} variant="outline" size="lg" data-cy="dashboard-account-link">
            {t('dashboard.accountLink')}
          </ButtonLink>
          {capabilities.recipePrint !== 'none' && !nothingSaved ? (
            <Button
              variant="outline"
              size="lg"
              className={styles.noPrint}
              onClick={() => {
                window.print();
              }}
              data-cy="dashboard-print"
            >
              {t('dashboard.print')}
            </Button>
          ) : null}
        </div>
      </header>

      {/* The shopping list, first: the "View list" toast and the fridge link land here (#shopping-list). */}
      <div id="shopping-list" ref={listRef} className={styles.noPrint} data-cy="dashboard-shopping-list">
        <ShoppingList
          variant="section"
          collapse={{ collapsed: listCollapsed, onToggle: toggleList }}
          {...(deepLinked ? { focusToken: location.key } : {})}
        />
      </div>
      <ShoppingListFloat anchorRef={listRef} />

      {data.hiddenCount.total > 0 ? (
        <div className={styles.noPrint}>
          <UpsellPrompt
            message={t('dashboard.hiddenBanner', { count: data.hiddenCount.total })}
            role="status"
            data-cy="dashboard-hidden-banner"
            ctaDataCy="dashboard-hidden-banner-upgrade"
          />
        </div>
      ) : null}

      {atLimit ? (
        <UpsellPrompt message={t('dashboard.limitFull', { limit })} data-cy="dashboard-limit" ctaDataCy="dashboard-limit-pro" />
      ) : null}

      <div className={styles.noPrint}>
        <KitchenSearchBox value={search.text} onChange={search.setText} />
      </div>

      {searching ? (
        <KitchenSearchResults query={search.query} />
      ) : (
        <Tabs
          label={t('kitchen.tabsLabel')}
          value={tab}
          onChange={(id) => {
            setSearchParams(
              (previous) => {
                const next = new URLSearchParams(previous);
                next.set('tab', id);
                return next;
              },
              { replace: true },
            );
          }}
          items={[
            { id: 'recipes', label: t('kitchen.tabs.recipes'), content: recipesTab },
            { id: 'menus', label: t('kitchen.tabs.menus'), content: <MenusTab /> },
            {
              id: 'cookbooks',
              label: t('kitchen.tabs.cookbooks'),
              content: (
                <Suspense fallback={<TabFallback label={t('common.loading')} />}>
                  <CookbooksTab />
                </Suspense>
              ),
            },
            {
              id: 'planner',
              label: t('kitchen.tabs.planner'),
              content: (
                <Suspense fallback={<TabFallback label={t('common.loading')} />}>
                  <PlannerTab />
                </Suspense>
              ),
            },
          ]}
          data-cy="kitchen-tabs"
        />
      )}
    </div>
  );
}
