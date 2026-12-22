import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { mediaUrl } from '../../api/http';
import { getGetSpinQuotaQueryKey, useGetSpinQuota } from '../../api/generated/endpoints/me/me';
import { SuggestionGate } from '../../api/generated/model/suggestionGate';
import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { ArrowRightIcon } from '../../ui/Icon/icons';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import { RecipeTicket, RecipeTicketSkeleton } from '../../ui/RecipeTicket/RecipeTicket';
import { SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import { useFridge } from '../fridge/useFridge';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { cardNutrition } from '../results/cardNutrition';
import { cardRating } from '../results/cardRating';
import { SpinControls } from '../results/SpinControls';
import { suggestionsQueryOptions, suggestionsScope, useSuggestions } from '../results/useSuggestions';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import { AddToListButton } from '../shoppingList/AddToListButton';
import { SpinHero } from '../spin/SpinHero';
import { TicketPrinter } from '../spin/TicketPrinter';
import { TicketRail } from '../spin/TicketRail';
import { useSpinShow, type SpinPhase } from '../spin/useSpinShow';
import styles from './KitchenHome.module.css';

/** The server accepts rounds 0 to 20. */
const MAX_ROUND = 20;

function railPhase(phase: SpinPhase, reducedMotion: boolean): SpinPhase {
  return reducedMotion && phase !== 'done' ? 'idle' : phase;
}

function isSpinQuotaError(error: unknown): boolean {
  return isApiError(error) && error.status === 429 && error.problem.code === 'spin-quota-exceeded';
}

/**
 * The desktop spin hero of Kitchen Home: the same bell, fork loader and printer as Suggestions, for the recipes spin
 * (the menus button leads to Suggestions, where the menus rail lives). The rail below shows the current set of
 * recipes for the fridge and the saved cooking time and diets, so it is the same set Suggestions shows.
 */
export function HomeSpin() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const capabilities = useCapabilities();
  const { requestSave, requestUnsave, requestUpsell } = useSaveGate();
  const saved = useSavedIds();
  const { items, loading: fridgeLoading } = useFridge();
  const [cookingTime] = useCookingTime();
  const [diets] = useDiets();
  const show = useSpinShow({ kind: 'recipes' });

  const scope = suggestionsScope(items, cookingTime, diets);
  const [rounds, setRounds] = useState({ scope, round: 0, reached: 0 });
  const round = rounds.scope === scope ? rounds.round : 0;
  const reached = rounds.scope === scope ? rounds.reached : 0;

  const resetShow = show.reset;
  useEffect(() => {
    resetShow();
  }, [scope, resetShow]);

  const first = useSuggestions(items, lang, cookingTime, diets);
  const current = useSuggestions(items, lang, cookingTime, diets, round, 0);
  const data = current.data ?? first.data;
  const busy = current.isPlaceholderData;
  const enough = items.length >= RECIPES_AT && first.data?.gate !== SuggestionGate.hint;

  const quotaQuery = useGetSpinQuota({ query: { enabled: user !== null, staleTime: 30_000 } });
  const quota = quotaQuery.data?.recipes;
  const refreshQuota = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetSpinQuotaQueryKey() });
  }, [queryClient]);
  const updated = current.isSuccess && !current.isPlaceholderData ? current.dataUpdatedAt : 0;
  useEffect(() => {
    if (round > 0 && updated > 0) refreshQuota();
  }, [round, updated, refreshQuota]);

  // A refused round was never charged: go back one (derived while rendering, once per error).
  const over = isSpinQuotaError(current.error);
  const [rolledBack, setRolledBack] = useState(0);
  if (over && rolledBack !== current.errorUpdatedAt) {
    setRolledBack(current.errorUpdatedAt);
    setRounds((previous) => {
      const back = Math.max(0, previous.round - 1);
      return { ...previous, round: back, reached: Math.min(previous.reached, back) };
    });
  }
  useEffect(() => {
    if (over) refreshQuota();
  }, [over, refreshQuota]);

  const [printed, setPrinted] = useState<(string | null)[]>([]);
  const waitUntil = quota !== undefined && quota.limit !== null && quota.remaining === 0 && round + 1 > reached ? quota.resetsAt : null;

  const spin = () => {
    if (!capabilities.canSpinRecipes) {
      requestUpsell('spinRecipes');
      return;
    }
    if (waitUntil !== null) return;
    const next = round + 1;
    const options = suggestionsQueryOptions(items, lang, cookingTime, diets, next, 0);
    setPrinted([]);
    const request = queryClient.query({ ...options, staleTime: 60_000 }).then((response) => {
      setPrinted(response.recipes.map((recipe) => recipe.title));
      return response;
    });
    show.run(request).catch(() => undefined);
    setRounds({ scope, round: next, reached: Math.max(reached, next) });
  };
  const rewind = () => {
    setRounds({ scope, round: Math.max(0, round - 1), reached });
  };

  const displayName = user?.displayName?.trim() ?? '';
  const firstName = displayName === '' ? null : (displayName.split(/\s+/)[0] ?? null);
  const recipes = data?.recipes ?? [];

  const ticket = (recipe: RecipeCardDto, index: number) => (
    <RecipeTicket
      key={recipe.recipeId}
      variant="spin"
      title={recipe.title}
      href={paths.recipe(lang, recipe.slug)}
      course={toCourse(recipe.course)}
      seed={recipe.slug}
      imageUrl={mediaUrl(recipe.imageUrl)}
      index={index + 1}
      totalMinutes={recipe.minutes}
      {...cardRating(recipe)}
      {...cardNutrition(recipe)}
      {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
      diets={recipe.diets}
      commentCount={recipe.commentCount}
      usedCount={recipe.usedProductIds.length}
      missing={recipe.missing.map((product) => product.name)}
      isMachineTranslated={recipe.origin === 'user' && recipe.language !== lang}
      saved={saved.recipes.has(recipe.recipeId)}
      onToggleSave={() => {
        if (saved.recipes.has(recipe.recipeId)) requestUnsave({ kind: 'recipe', recipeId: recipe.recipeId });
        else requestSave({ kind: 'recipe', recipeId: recipe.recipeId, slug: recipe.slug });
      }}
      footerAction={<AddToListButton recipeIds={[recipe.recipeId]} title={recipe.title} data-cy="home-recipe-add-to-list" />}
      data-cy="home-recipe"
    />
  );

  // Not enough products yet: a short invitation instead of the hero.
  if (!fridgeLoading && !enough && (items.length === 0 || first.data !== undefined)) {
    return (
      <section className={styles.invite} aria-labelledby="home-invite-title" data-cy="home-invite">
        <h2 id="home-invite-title" className={styles.inviteTitle}>
          {t('kitchenHome.invite.title', { count: Math.max(RECIPES_AT - items.length, 1) })}
        </h2>
        <p className={styles.inviteBody}>{t('kitchenHome.invite.body')}</p>
        <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="home-invite-cta">
          {t('kitchenHome.invite.cta')}
        </ButtonLink>
      </section>
    );
  }

  return (
    <>
      <SpinHero
        active={show.active}
        progress={show.progress}
        onSkip={show.skip}
        skipProps={show.skipProps}
        onRing={spin}
        bellDisabled={busy || user === null || !enough}
        bellReason={
          waitUntil === null ? undefined : (
            <QuotaWait feature="spins" resetsAt={waitUntil} showUpgrade onElapsed={refreshQuota} data-cy="home-recipes-quota" />
          )
        }
        data-cy="home-spin-hero"
      >
        <SpinControls
          section="recipes"
          round={round}
          allowed={capabilities.canSpinRecipes}
          hasMore={(data?.hasMoreRecipes ?? true) && round < MAX_ROUND}
          busy={busy}
          onSpin={spin}
          onRewind={rewind}
          quota={quota}
          nextReached={round + 1 <= reached}
          onQuotaElapsed={refreshQuota}
          waitOnBell
        />
        <SpinControls
          section="menus"
          round={0}
          allowed={capabilities.canSpinMenus}
          hasMore
          busy={false}
          onSpin={() => {
            void navigate(paths.recipes(lang));
          }}
          onRewind={() => undefined}
          {...(items.length < MENUS_AT ? { lockedHint: t('results.menusHint', { count: MENUS_AT - items.length }) } : {})}
        />
      </SpinHero>

      {(items.length > 0 && first.data === undefined) || fridgeLoading ? (
        <SkeletonGroup label={t('common.loading')} data-cy="home-rail-loading">
          <ul className={styles.skeletons}>
            <RecipeTicketSkeleton />
            <RecipeTicketSkeleton />
            <RecipeTicketSkeleton />
          </ul>
        </SkeletonGroup>
      ) : recipes.length > 0 ? (
        <div className={styles.railWrap}>
          <TicketRail
            phase={railPhase(show.phase, show.reducedMotion)}
            headingId="home-rail-title"
            title={t('kitchenHome.railTitle')}
            doneTitle={t('spin.rail.orderUpRecipes', { count: recipes.length })}
            printingTitle={t('spin.rail.printingTitle')}
            printer={<TicketPrinter titles={printed} name={firstName} />}
            count={recipes.length}
            skipProps={show.skipProps}
            headingDataCy="home-rail-heading"
            gridDataCy="home-rail-grid"
            data-cy="home-rail"
          >
            {recipes.map(ticket)}
          </TicketRail>
          <Link to={paths.recipes(lang)} className={styles.allLink} data-cy="home-suggestions">
            {t('kitchenHome.allSuggestions')}
            <ArrowRightIcon size={16} />
          </Link>
        </div>
      ) : null}
    </>
  );
}
