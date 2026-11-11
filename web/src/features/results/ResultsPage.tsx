import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useIsSignedIn } from '../../api/authToken';
import { SuggestionGate } from '../../api/generated/model/suggestionGate';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { widerCookingTime } from '../../lib/cookingTime';
import { cuisineName } from '../../lib/cuisine';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { ChevronLeftIcon, LockIcon } from '../../ui/Icon/icons';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import { useFridge } from '../fridge/fridgeStore';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import { AddToListButton } from '../shoppingList/AddToListButton';
import { collectMissing, type MissingEntry } from '../shoppingList/shoppingListModel';
import { MenuCard } from './MenuCard';
import styles from './ResultsPage.module.css';
import { SpinControls, SpinFailed, type SpinSection } from './SpinControls';
import { suggestionsScope, useSuggestions } from './useSuggestions';

/** The server accepts rounds 0 to 20. */
const MAX_ROUND = 20;

/** Screen 3 — Recipes & menus: up to 3 recipe cards and 3 three-course menus for the guest fridge. */
export function ResultsPage() {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { requestSave, requestUnsave, requestLogin, requestUpsell } = useSaveGate();
  const user = useCurrentUser();
  const capabilities = useCapabilities();
  const saved = useSavedIds();
  const { items } = useFridge();
  const [cookingTime, setCookingTime] = useCookingTime();
  const [diets, setDiets] = useDiets();

  // Each section has its own round. Rounds belong to one fridge, cooking time and diet choice and
  // start over from 0 when any of them change (derived during render, no effect).
  const scope = suggestionsScope(items, cookingTime, diets);
  const [rounds, setRounds] = useState({ scope, recipes: 0, menus: 0 });
  const recipeRound = rounds.scope === scope ? rounds.recipes : 0;
  const menuRound = rounds.scope === scope ? rounds.menus : 0;

  // The first set drives the page (gate, empty states). Each section reads its own round, so spinning
  // one never changes the other, and a round shown before comes back from the cache.
  const suggestions = useSuggestions(items, lang, cookingTime, diets);
  const recipeQuery = useSuggestions(items, lang, cookingTime, diets, recipeRound, 0);
  const menuQuery = useSuggestions(items, lang, cookingTime, diets, 0, menuRound);
  const names = new Map(items.map((item) => [item.productId, item.name]));
  const data = suggestions.data;
  const recipesData = recipeQuery.data ?? data;
  const menusData = menuQuery.data ?? data;
  const recipesBusy = recipeQuery.isPlaceholderData;
  const menusBusy = menuQuery.isPlaceholderData;

  const setRound = (section: SpinSection, round: number) => {
    setRounds({ scope, recipes: recipeRound, menus: menuRound, [section]: round });
  };
  const spin = (section: SpinSection) => {
    if (!signedIn) {
      requestLogin('spin');
      return;
    }
    if (user === null) return; // signed in, account still loading
    const allowed = section === 'menus' ? capabilities.canSpinMenus : capabilities.canSpinRecipes;
    if (!allowed) {
      requestUpsell('spinRecipes');
      return;
    }
    setRound(section, (section === 'menus' ? menuRound : recipeRound) + 1);
  };
  const rewind = (section: SpinSection) => {
    setRound(section, Math.max(0, (section === 'menus' ? menuRound : recipeRound) - 1));
  };
  const widerTime = widerCookingTime(cookingTime);
  const dietEmpty = data !== undefined && diets.length > 0 && data.recipes.length === 0 && data.menus.length === 0;
  const widenTo = widerTime !== null && widerTime !== 'any' ? widerTime : null;

  // "Add all missing": the missing products of every recipe and menu card on screen, in one request.
  const recipesShown = data !== undefined && !dietEmpty && !(data.recipes.length === 0 && cookingTime !== 'any');
  const menusShown = data?.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0;
  const shownEntries: MissingEntry[] = [
    ...(recipesShown ? (recipesData?.recipes ?? []) : []).map((recipe) => ({
      recipeIds: [recipe.recipeId],
      productIds: recipe.missing.map((product) => product.productId),
    })),
    ...(menusShown ? (menusData?.menus ?? []) : []).map((menu) => ({
      recipeIds: [menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId],
      productIds: menu.missing.map((product) => product.productId),
    })),
  ];
  const allMissing = data !== undefined && data.gate !== SuggestionGate.hint ? collectMissing(shownEntries) : null;

  if (suggestions.isError) {
    return <QueryErrorView error={suggestions.error} onRetry={() => void suggestions.refetch()} />;
  }

  return (
    <div className={styles.page} data-cy="results-page">
      <Link to={paths.fridge(lang)} className={styles.back} data-cy="results-edit-fridge">
        <ChevronLeftIcon />
        {t('results.editFridge')}
      </Link>

      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="results-title">
          {t('results.title')}
        </h1>
        <p className={styles.lead} data-cy="results-subtitle">
          {t('results.basedOn', { count: items.length })}
        </p>
      </header>

      <CookingTimeFilter
        value={cookingTime}
        onChange={setCookingTime}
        className={styles.timeFilter}
        data-cy="results-cooking-time"
      />

      <DietFilter value={diets} onChange={setDiets} className={styles.timeFilter} data-cy="results-diets" />

      {!signedIn ? (
        <div className={styles.banner} data-cy="results-guest-banner">
          <LockIcon className={styles.bannerIcon} />
          <p className={styles.bannerText}>{t('results.guestBanner')}</p>
          <ButtonLink to={paths.login(lang)} variant="dark" size="md" data-cy="results-login">
            {t('nav.login')}
          </ButtonLink>
        </div>
      ) : null}

      {items.length === 0 ? (
        <section className={styles.notice} aria-live="polite" data-cy="results-empty">
          <h2 className={styles.noticeTitle}>{t('results.emptyTitle')}</h2>
          <p className={styles.noticeBody}>{t('results.emptyBody')}</p>
          <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="results-empty-cta">
            {t('results.emptyCta')}
          </ButtonLink>
        </section>
      ) : data === undefined ? (
        <SkeletonGroup label={t('common.loading')} className={styles.skeletons} data-cy="results-loading">
          <RecipeCardSkeleton />
          <RecipeCardSkeleton />
          <RecipeCardSkeleton />
        </SkeletonGroup>
      ) : data.gate === SuggestionGate.hint ? (
        <section className={styles.notice} aria-live="polite" data-cy="results-hint">
          <h2 className={styles.noticeTitle}>{t('results.hintTitle', { count: Math.max(RECIPES_AT - data.productCount, 1) })}</h2>
          <p className={styles.noticeBody}>{t('results.hintBody')}</p>
          <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="results-hint-cta">
            {t('results.emptyCta')}
          </ButtonLink>
        </section>
      ) : (
        <>
          {allMissing !== null && allMissing.productIds.length > 0 ? (
            <div className={styles.addAll} data-cy="results-add-all">
              <AddToListButton
                recipeIds={allMissing.recipeIds}
                productIds={allMissing.productIds}
                trimmed={allMissing.trimmed}
                label="all"
                block={false}
                data-cy="results-add-all-missing"
              />
            </div>
          ) : null}
          {dietEmpty ? (
            <section className={styles.notice} aria-live="polite" data-cy="results-diet-empty">
              <h2 className={styles.noticeTitle}>
                {cookingTime !== 'any'
                  ? t('dietEmpty.titleWithTime', { time: t(`cookingTime.option.${cookingTime}`) })
                  : t('dietEmpty.title')}
              </h2>
              <p className={styles.noticeBody}>{t('dietEmpty.body')}</p>
              <div className={styles.noticeActions}>
                <Button
                  variant="primary"
                  size="lg"
                  onClick={() => {
                    setDiets([]);
                  }}
                  data-cy="results-diet-clear"
                >
                  {t('dietEmpty.clear')}
                </Button>
                {cookingTime !== 'any' ? (
                  <Button
                    variant="outline"
                    size="lg"
                    onClick={() => {
                      setCookingTime('any');
                    }}
                    data-cy="results-time-clear"
                  >
                    {t('dietEmpty.clearTime')}
                  </Button>
                ) : null}
                <ButtonLink to={paths.diets(lang)} variant="outline" size="lg" data-cy="results-diet-info">
                  {t('dietEmpty.info')}
                </ButtonLink>
              </div>
            </section>
          ) : data.recipes.length === 0 && cookingTime !== 'any' ? (
            <section className={styles.notice} aria-live="polite" data-cy="results-time-empty">
              <h2 className={styles.noticeTitle}>
                {t('cookingTime.emptyTitle', { time: t(`cookingTime.option.${cookingTime}`) })}
              </h2>
              <p className={styles.noticeBody}>{t('cookingTime.emptyBody')}</p>
              <div className={styles.noticeActions}>
                {widenTo !== null ? (
                  <Button
                    variant="primary"
                    size="lg"
                    onClick={() => {
                      setCookingTime(widenTo);
                    }}
                    data-cy="results-time-widen"
                  >
                    {t('cookingTime.widen', { time: t(`cookingTime.option.${widenTo}`) })}
                  </Button>
                ) : null}
                <Button
                  variant={widenTo !== null ? 'outline' : 'primary'}
                  size="lg"
                  onClick={() => {
                    setCookingTime('any');
                  }}
                  data-cy="results-time-clear"
                >
                  {t('cookingTime.clear')}
                </Button>
              </div>
            </section>
          ) : (
          <section
            className={styles.section}
            aria-labelledby="results-recipes-title"
            aria-busy={recipesBusy}
            data-cy="results-recipes"
          >
            <div className={styles.sectionHead}>
              <h2 id="results-recipes-title" className={styles.h2}>
                {t('results.recipesCount', { count: recipesData?.recipes.length ?? 0 })}
                <span className={styles.h2Sub}>{t('results.recipesSub')}</span>
              </h2>
            </div>
            <SpinControls
              section="recipes"
              round={recipeRound}
              allowed={capabilities.canSpinRecipes}
              hasMore={(recipesData?.hasMoreRecipes ?? false) && recipeRound < MAX_ROUND}
              busy={recipesBusy}
              onSpin={() => {
                spin('recipes');
              }}
              onRewind={() => {
                rewind('recipes');
              }}
            />
            {recipeQuery.isError ? (
              <SpinFailed
                section="recipes"
                onRewind={() => {
                  rewind('recipes');
                }}
              />
            ) : null}
            <ul className={styles.grid} aria-busy={recipesBusy}>
              {(recipesData?.recipes ?? []).map((recipe) => (
                <li key={recipe.recipeId}>
                  <RecipeCard
                    title={recipe.title}
                    href={paths.recipe(lang, recipe.slug)}
                    course={toCourse(recipe.course)}
                    seed={recipe.slug}
                    imageUrl={mediaUrl(recipe.imageUrl)}
                    totalMinutes={recipe.minutes}
                    {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                    usedProducts={recipe.usedProductIds.flatMap((id) => {
                      const name = names.get(id);
                      return name === undefined ? [] : [name];
                    })}
                    missingProducts={recipe.missing.map((product) => product.name)}
                    isWebRecipe={recipe.origin === 'web'}
                    isMachineTranslated={recipe.origin === 'web' && recipe.language !== lang}
                    saved={saved.recipes.has(recipe.recipeId)}
                    onToggleSave={() => {
                      if (saved.recipes.has(recipe.recipeId)) requestUnsave({ kind: 'recipe', recipeId: recipe.recipeId });
                      else {
                        requestSave({
                          kind: 'recipe',
                          recipeId: recipe.recipeId,
                          slug: recipe.slug,
                          ...(recipe.missing.length > 0 ? { missingProductIds: recipe.missing.map((product) => product.productId) } : {}),
                        });
                      }
                    }}
                    {...(recipe.missing.length > 0
                      ? {
                          footerAction: (
                            <AddToListButton
                              recipeIds={[recipe.recipeId]}
                              productIds={recipe.missing.map((product) => product.productId)}
                              title={recipe.title}
                              data-cy="results-recipe-add-to-list"
                            />
                          ),
                        }
                      : {})}
                    data-cy="results-recipe"
                  />
                </li>
              ))}
            </ul>
          </section>
          )}

          {data.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0 ? (
            <section
              className={styles.section}
              aria-labelledby="results-menus-title"
              aria-busy={menusBusy}
              data-cy="results-menus"
            >
              <div className={styles.sectionHead}>
                <h2 id="results-menus-title" className={styles.h2}>
                  {t('results.menusCount', { count: menusData?.menus.length ?? 0 })}
                  <span className={styles.h2Sub}>{t('results.menusSub')}</span>
                </h2>
              </div>
              <SpinControls
                section="menus"
                round={menuRound}
                allowed={capabilities.canSpinMenus}
                hasMore={(menusData?.hasMoreMenus ?? false) && menuRound < MAX_ROUND}
                busy={menusBusy}
                onSpin={() => {
                  spin('menus');
                }}
                onRewind={() => {
                  rewind('menus');
                }}
              />
              {menuQuery.isError ? (
                <SpinFailed
                  section="menus"
                  onRewind={() => {
                    rewind('menus');
                  }}
                />
              ) : null}
              <ul className={styles.grid} aria-busy={menusBusy}>
                {(menusData?.menus ?? []).map((menu, index) => (
                  <li key={menu.menuId}>
                    <MenuCard
                      menu={menu}
                      index={index + 1}
                      saved={saved.menus.has(menu.menuId)}
                      onSave={() => {
                        if (saved.menus.has(menu.menuId)) {
                          requestUnsave({ kind: 'menu', menuId: menu.menuId });
                          return;
                        }
                        requestSave({
                          kind: 'menu',
                          menuId: menu.menuId,
                          recipeIds: [menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId],
                          theme: menu.cuisine,
                          ...(menu.missing.length > 0 ? { missingProductIds: menu.missing.map((product) => product.productId) } : {}),
                        });
                      }}
                      {...(menu.missing.length > 0
                        ? {
                            addToList: (
                              <AddToListButton
                                recipeIds={[menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId]}
                                productIds={menu.missing.map((product) => product.productId)}
                                title={t('results.menuTitle', { cuisine: cuisineName(i18n, t, menu.cuisine) })}
                                data-cy="menu-card-add-to-list"
                              />
                            ),
                          }
                        : {})}
                    />
                  </li>
                ))}
              </ul>
            </section>
          ) : data.gate === SuggestionGate.recipes && !dietEmpty ? (
            <p className={styles.menusHint} data-cy="results-menus-hint">
              {t('results.menusHint', { count: Math.max(MENUS_AT - data.productCount, 1) })}
            </p>
          ) : null}
        </>
      )}
    </div>
  );
}
