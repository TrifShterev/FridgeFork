import { useQueryClient } from '@tanstack/react-query';
import { useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useLocation } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import {
  getGetDashboardQueryKey,
  useListMyRecipes,
  useRemoveSavedMenu,
  useRemoveSavedRecipe,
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
import { RecipeCardSkeleton, Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { ShoppingList } from '../shoppingList/ShoppingList';
import { ShoppingListFloat } from '../shoppingList/ShoppingListFloat';
import styles from './Dashboard.module.css';
import { SavedMenuCard } from './SavedMenuCard';
import { useDashboard } from './useDashboard';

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

/**
 * The signed-in user's saved recipes and menus, with remove and print. Guests are sent to the login
 * page and come back here. Recipes and menus each show a count and the plan's cap; saves hidden by a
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
  const removeMenu = useRemoveSavedMenu();
  const listRef = useRef<HTMLDivElement>(null);
  const myRecipes = useListMyRecipes({ query: { enabled: signedIn && capabilities.canSubmitRecipes, staleTime: 30_000 } });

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
  const menuRemovingId = removeMenu.isPending ? removeMenu.variables.menuId : null;
  const limit = data.savedRecipeLimit;
  const atLimit = limit !== null && data.savedRecipeCount >= limit;
  const nothingSaved = data.recipes.length === 0 && data.unavailableRecipeIds.length === 0 && data.menus.length === 0;
  const menuLimit = data.savedMenuLimit;
  const menusAtLimit = menuLimit !== null && data.savedMenuCount >= menuLimit;

  const removed = (message: string) => {
    toast.show({ message, tone: 'success', 'data-cy': 'dashboard-removed-toast' });
    void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
  };
  const failed = () => {
    toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'dashboard-error-toast' });
  };
  const onRemoveRecipe = (recipeId: string) => {
    removeRecipe.mutate(
      { recipeId },
      {
        onSuccess: () => {
          removed(t('saved.recipeRemoved'));
        },
        onError: failed,
      },
    );
  };
  const onRemoveMenu = (menuId: string) => {
    removeMenu.mutate(
      { menuId },
      {
        onSuccess: () => {
          removed(t('saved.menuRemoved'));
        },
        onError: failed,
      },
    );
  };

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
        <ShoppingList variant="section" {...(location.hash === '#shopping-list' ? { focusToken: location.key } : {})} />
      </div>
      <ShoppingListFloat anchorRef={listRef} />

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

      {data.hiddenCount.total > 0 ? (
        <p className={cx(styles.banner, styles.noPrint)} role="status" data-cy="dashboard-hidden-banner">
          {t('dashboard.hiddenBanner', { count: data.hiddenCount.total })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="dashboard-hidden-banner-upgrade">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {atLimit ? (
        <p className={styles.banner} data-cy="dashboard-limit">
          {t('dashboard.limitFull', { limit })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="dashboard-limit-pro">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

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
            {data.recipes.map(({ recipe, savedAt }) => (
              <li key={recipe.recipeId} className={styles.item}>
                <RecipeCard
                  title={recipe.title}
                  href={paths.recipe(lang, recipe.slug)}
                  course={toCourse(recipe.course)}
                  seed={recipe.slug}
                  imageUrl={mediaUrl(recipe.imageUrl)}
                  totalMinutes={recipe.minutes}
                  {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                  isWebRecipe={recipe.origin === 'web'}
                  isMachineTranslated={recipe.origin === 'web' && recipe.language !== lang}
                  data-cy="dashboard-recipe"
                />
                <div className={styles.itemFoot}>
                  <span className={styles.savedOn}>{t('dashboard.savedOn', { date: formatDate(lang, savedAt) })}</span>
                  <Button
                    variant="outline"
                    size="sm"
                    className={styles.noPrint}
                    loading={recipeRemovingId === recipe.recipeId}
                    aria-label={t('dashboard.removeRecipe', { title: recipe.title })}
                    onClick={() => {
                      onRemoveRecipe(recipe.recipeId);
                    }}
                    data-cy="dashboard-recipe-remove"
                  >
                    {t('dashboard.remove')}
                  </Button>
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
                    onRemoveRecipe(recipeId);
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

      <section className={styles.section} aria-labelledby="dashboard-menus-title" data-cy="dashboard-menus">
          <h2 id="dashboard-menus-title" className={styles.h2}>
            {t('dashboard.menusTitle')}
          </h2>
          <p className={styles.savedOn} data-cy="dashboard-menus-count">
            {menuLimit === null
              ? t('dashboard.menusCount', { count: data.savedMenuCount })
              : t('dashboard.menusCountLimit', { count: data.savedMenuCount, limit: menuLimit })}
          </p>
          {menusAtLimit ? (
            <p className={cx(styles.banner, styles.noPrint)} data-cy="dashboard-menus-limit">
              {t('dashboard.limitFullMenus', { limit: menuLimit })}{' '}
              <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="dashboard-menus-limit-pro">
                {t('dashboard.limitCta')}
              </Link>
            </p>
          ) : null}
          {data.menus.length === 0 ? (
            <p className={styles.sectionLead} data-cy="dashboard-menus-empty">
              {t('dashboard.menusEmpty')}
            </p>
          ) : (
            <ul className={styles.grid}>
              {data.menus.map((menu) => (
                <li key={menu.menuId} className={styles.item}>
                  <SavedMenuCard
                    menu={menu}
                    removing={menuRemovingId === menu.menuId}
                    onRemove={() => {
                      onRemoveMenu(menu.menuId);
                    }}
                  />
                </li>
              ))}
            </ul>
          )}
      </section>
    </div>
  );
}
