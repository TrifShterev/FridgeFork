import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { SuggestionGate } from '../../api/generated/model/suggestionGate';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { widerCookingTime } from '../../lib/cookingTime';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { ChevronLeftIcon, LockIcon } from '../../ui/Icon/icons';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useSaveGate } from '../auth/saveGateContext';
import { useFridge } from '../fridge/fridgeStore';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import { MenuCard } from './MenuCard';
import styles from './ResultsPage.module.css';
import { useSuggestions } from './useSuggestions';

/** Screen 3 — Recipes & menus: up to 3 recipe cards and 3 three-course menus for the guest fridge. */
export function ResultsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { requestSave } = useSaveGate();
  const { items } = useFridge();
  const [cookingTime, setCookingTime] = useCookingTime();
  const [diets, setDiets] = useDiets();
  const suggestions = useSuggestions(items, lang, cookingTime, diets);
  const names = new Map(items.map((item) => [item.productId, item.name]));
  const data = suggestions.data;
  const widerTime = widerCookingTime(cookingTime);
  const dietEmpty = data !== undefined && diets.length > 0 && data.recipes.length === 0 && data.menus.length === 0;
  const widenTo = widerTime !== null && widerTime !== 'any' ? widerTime : null;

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
          <section className={styles.section} aria-labelledby="results-recipes-title" data-cy="results-recipes">
            <h2 id="results-recipes-title" className={styles.h2}>
              {t('results.recipesCount', { count: data.recipes.length })}
              <span className={styles.h2Sub}>{t('results.recipesSub')}</span>
            </h2>
            <ul className={styles.grid}>
              {data.recipes.map((recipe) => (
                <li key={recipe.recipeId}>
                  <RecipeCard
                    title={recipe.title}
                    href={paths.recipe(lang, recipe.slug)}
                    course={toCourse(recipe.course)}
                    totalMinutes={recipe.minutes}
                    {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                    usedProducts={recipe.usedProductIds.flatMap((id) => {
                      const name = names.get(id);
                      return name === undefined ? [] : [name];
                    })}
                    missingProducts={recipe.missing.map((product) => product.name)}
                    isWebRecipe={recipe.origin === 'web'}
                    isMachineTranslated={recipe.origin === 'web' && recipe.language !== lang}
                    onToggleSave={() => {
                      requestSave({ kind: 'recipe', recipeId: recipe.recipeId, slug: recipe.slug });
                    }}
                    data-cy="results-recipe"
                  />
                </li>
              ))}
            </ul>
          </section>
          )}

          {data.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0 ? (
            <section className={styles.section} aria-labelledby="results-menus-title" data-cy="results-menus">
              <h2 id="results-menus-title" className={styles.h2}>
                {t('results.menusCount', { count: data.menus.length })}
                <span className={styles.h2Sub}>{t('results.menusSub')}</span>
              </h2>
              <ul className={styles.grid}>
                {data.menus.map((menu, index) => (
                  <li key={menu.menuId}>
                    <MenuCard
                      menu={menu}
                      index={index + 1}
                      onSave={() => {
                        requestSave({
                          kind: 'menu',
                          menuId: menu.menuId,
                          recipeIds: [menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId],
                        });
                      }}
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
