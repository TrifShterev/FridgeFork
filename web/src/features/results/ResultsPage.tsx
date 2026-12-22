import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useIsSignedIn } from '../../api/authToken';
import { getGetSpinQuotaQueryKey, useGetSpinQuota } from '../../api/generated/endpoints/me/me';
import type { MenuCardDto } from '../../api/generated/model/menuCardDto';
import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import { isApiError } from '../../api/problem';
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
import { ChevronLeftIcon, HeartIcon, LockIcon } from '../../ui/Icon/icons';
import { IconButton } from '../../ui/IconButton/IconButton';
import { MenuTicket } from '../../ui/MenuTicket/MenuTicket';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import { RecipeTicket, RecipeTicketSkeleton } from '../../ui/RecipeTicket/RecipeTicket';
import { SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUserState } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import { useFridge } from '../fridge/useFridge';
import { useFridges } from '../fridge/useFridges';
import { MENUS_AT, RECIPES_AT } from '../fridge/gates';
import { useCookingTime } from '../search/cookingTimeStore';
import { useDiets } from '../search/dietStore';
import { AddToListButton } from '../shoppingList/AddToListButton';
import { SpinHero } from '../spin/SpinHero';
import { TicketPrinter } from '../spin/TicketPrinter';
import { TicketRail } from '../spin/TicketRail';
import { useSpinShow, type SpinPhase } from '../spin/useSpinShow';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { cardNutrition } from './cardNutrition';
import { cardRating } from './cardRating';
import styles from './ResultsPage.module.css';
import { SpinAccountFailed, SpinControls, SpinFailed, type SpinSection } from './SpinControls';
import { loadSpinRounds, saveSpinRounds, type SpinRounds } from './spinRounds';
import { suggestionsQueryOptions, suggestionsScope, useSuggestions } from './useSuggestions';

type OwnedRounds = SpinRounds & { owner: string | null };

/** The server accepts rounds 0 to 20. */
const MAX_ROUND = 20;

/** The hero stays still under reduced motion: the rail shows the tickets (the previous ones while the answer is on its way). */
function railPhase(phase: SpinPhase, reducedMotion: boolean): SpinPhase {
  return reducedMotion && phase !== 'done' ? 'idle' : phase;
}

/** 429 `spin-quota-exceeded`: the 24 h spin quota of the section is used up. */
function isSpinQuotaError(error: unknown): boolean {
  return isApiError(error) && error.status === 429 && error.problem.code === 'spin-quota-exceeded';
}

const COURSES = ['starter', 'main', 'dessert'] as const;

/** Screen 3 - Suggestions: up to 3 recipe tickets and 3 three-course menu tickets for the fridge, spun with the hand bell. */
export function ResultsPage() {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { requestSave, requestUnsave, requestLogin, requestUpsell } = useSaveGate();
  const account = useCurrentUserState();
  const user = account.user;
  const capabilities = useCapabilities();
  const saved = useSavedIds();
  const { items } = useFridge();
  const fridges = useFridges();
  const [cookingTime, setCookingTime] = useCookingTime();
  const [diets, setDiets] = useDiets();
  const recipeShow = useSpinShow({ kind: 'recipes' });
  const menuShow = useSpinShow({ kind: 'menus' });

  // Each section has its own round. Rounds belong to one fridge, cooking time and diet choice and
  // start over from 0 when any of them change (derived during render, no effect).
  const scope = suggestionsScope(items, cookingTime, diets);
  // `maxRecipes` / `maxMenus` are the highest rounds reached in this scope: those are already charged (or cached),
  // so a spin back up to them is never blocked by the quota. Only a round beyond them is a new spin.
  // They are kept per signed-in owner in localStorage (spinRounds.ts): after a remount or reload the next Spin must ask for
  // the round above the highest one reached, because the server replays rounds already counted without moving the counter.
  const owner = user?.id ?? null;
  const [rounds, setRounds] = useState<OwnedRounds>(() => ({ owner, ...loadSpinRounds(owner, scope) }));
  // The account arrives after the first render and the scope can change: read the saved rounds of this owner and scope then.
  const roundsFor = (state: OwnedRounds): OwnedRounds =>
    state.owner === owner && state.scope === scope ? state : { owner, ...loadSpinRounds(owner, scope) };
  const current = roundsFor(rounds);
  const recipeRound = current.recipes;
  const menuRound = current.menus;
  const recipeReached = current.maxRecipes;
  const menuReached = current.maxMenus;
  useEffect(() => {
    if (rounds.owner !== null && rounds.owner === owner) saveSpinRounds(owner, rounds);
  }, [owner, rounds]);

  // A show belongs to one scope: another fridge or filter ends it (the old tickets are gone anyway).
  const resetRecipeShow = recipeShow.reset;
  const resetMenuShow = menuShow.reset;
  useEffect(() => {
    resetRecipeShow();
    resetMenuShow();
  }, [scope, resetRecipeShow, resetMenuShow]);

  // The first set drives the page (gate, empty states). Each section reads its own round, so spinning
  // one never changes the other, and a round shown before comes back from the cache.
  const suggestions = useSuggestions(items, lang, cookingTime, diets);
  const recipeQuery = useSuggestions(items, lang, cookingTime, diets, recipeRound, 0);
  const menuQuery = useSuggestions(items, lang, cookingTime, diets, 0, menuRound);
  const data = suggestions.data;
  const recipesData = recipeQuery.data ?? data;
  const menusData = menuQuery.data ?? data;
  const recipesBusy = recipeQuery.isPlaceholderData;
  const menusBusy = menuQuery.isPlaceholderData;

  const setRound = (section: SpinSection, round: number) => {
    setRounds({
      owner,
      scope,
      recipes: recipeRound,
      menus: menuRound,
      maxRecipes: section === 'recipes' ? Math.max(recipeReached, round) : recipeReached,
      maxMenus: section === 'menus' ? Math.max(menuReached, round) : menuReached,
      [section]: round,
    });
  };

  // The 24 h spin quota (signed-in users only). Unlimited plans get limit null and show no count.
  const queryClient = useQueryClient();
  const accountReady = user !== null;
  const quotaQuery = useGetSpinQuota({ query: { enabled: accountReady, staleTime: 30_000 } });
  const quota = accountReady ? quotaQuery.data : undefined;
  const refreshQuota = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: getGetSpinQuotaQueryKey() });
  }, [queryClient]);

  // Every spin that arrives is counted by the server: read the quota again. A 429 means the quota ran out
  // (maybe in another tab): go back one round and refresh, the wait line then takes over.
  const recipesUpdated = recipeQuery.isSuccess && !recipeQuery.isPlaceholderData ? recipeQuery.dataUpdatedAt : 0;
  const menusUpdated = menuQuery.isSuccess && !menuQuery.isPlaceholderData ? menuQuery.dataUpdatedAt : 0;
  useEffect(() => {
    if (recipeRound > 0 && recipesUpdated > 0) refreshQuota();
  }, [recipeRound, recipesUpdated, refreshQuota]);
  useEffect(() => {
    if (menuRound > 0 && menusUpdated > 0) refreshQuota();
  }, [menuRound, menusUpdated, refreshQuota]);
  const recipeOver = isSpinQuotaError(recipeQuery.error);
  const menuOver = isSpinQuotaError(menuQuery.error);
  useEffect(() => {
    if (recipeOver || menuOver) refreshQuota();
  }, [recipeOver, menuOver, refreshQuota]);
  // The rollback is derived while rendering (once per error), not in an effect.
  const [rolledBack, setRolledBack] = useState({ recipes: 0, menus: 0 });
  if (recipeOver && rolledBack.recipes !== recipeQuery.errorUpdatedAt) {
    setRolledBack((current) => ({ ...current, recipes: recipeQuery.errorUpdatedAt }));
    // The refused round was never charged, so it is not "reached" either.
    setRounds((previous) => {
      const base = roundsFor(previous);
      const back = Math.max(0, base.recipes - 1);
      return { ...base, recipes: back, maxRecipes: Math.min(base.maxRecipes, back) };
    });
  }
  if (menuOver && rolledBack.menus !== menuQuery.errorUpdatedAt) {
    setRolledBack((current) => ({ ...current, menus: menuQuery.errorUpdatedAt }));
    setRounds((previous) => {
      const base = roundsFor(previous);
      const back = Math.max(0, base.menus - 1);
      return { ...base, menus: back, maxMenus: Math.min(base.maxMenus, back) };
    });
  }

  const menuTitle = (menu: MenuCardDto) => t('results.menuTitle', { cuisine: cuisineName(i18n, t, menu.cuisine) });

  // What the printer prints: the real titles, filled in when the answer arrives (dashes before that).
  const [printed, setPrinted] = useState<{ recipes: (string | null)[]; menus: (string | null)[] }>({ recipes: [], menus: [] });

  // The show waits for the same request the section reads (the shared query options de-duplicate it with the hook's
  // fetch), so the tickets are in the cache when it ends. Errors reach the page through the query (429 roll-back,
  // "the fork got stuck"), so the show only has to end.
  const startShow = (section: SpinSection, next: number) => {
    const show = section === 'menus' ? menuShow : recipeShow;
    const options = suggestionsQueryOptions(items, lang, cookingTime, diets, section === 'recipes' ? next : 0, section === 'menus' ? next : 0);
    setPrinted((current) => ({ ...current, [section]: [] }));
    const request = queryClient.query({ ...options, staleTime: 60_000 }).then((response) => {
      setPrinted((current) => ({
        ...current,
        [section]: section === 'recipes' ? response.recipes.map((recipe) => recipe.title) : response.menus.map(menuTitle),
      }));
      return response;
    });
    show.run(request).catch(() => undefined);
  };

  // A spin clicked while the account is still loading waits here (the bell shows it is busy) and goes ahead once
  // /me has answered. When /me fails the click is not lost: an error with a retry takes its place.
  const [waiting, setWaiting] = useState<SpinSection | null>(null);
  const [accountFailed, setAccountFailed] = useState<SpinSection | null>(null);
  if (waiting !== null && account.failed && !account.fetching) {
    setAccountFailed(waiting);
    setWaiting(null);
  }
  const spin = (section: SpinSection) => {
    if (!signedIn) {
      requestLogin('spin');
      return;
    }
    if (user === null) {
      setAccountFailed(null);
      setWaiting(section);
      if (account.failed && !account.fetching) account.retry();
      return;
    }
    const allowed = section === 'menus' ? capabilities.canSpinMenus : capabilities.canSpinRecipes;
    if (!allowed) {
      requestUpsell('spinRecipes');
      return;
    }
    // Used up: the wait line is already on screen and the button is off. Rounds already reached are not new spins.
    const sectionQuota = section === 'menus' ? quota?.menus : quota?.recipes;
    const next = (section === 'menus' ? menuRound : recipeRound) + 1;
    const reached = section === 'menus' ? menuReached : recipeReached;
    if (sectionQuota?.limit !== null && sectionQuota?.remaining === 0 && next > reached) return;
    startShow(section, next);
    setRound(section, next);
  };
  const runWaiting = (section: SpinSection) => {
    setWaiting(null);
    spin(section);
  };
  useEffect(() => {
    if (waiting === null || !accountReady) return;
    // Runs the latest render's spin on purpose: the account has just arrived and the click that waited can go ahead.
    // eslint-disable-next-line react-hooks/set-state-in-effect -- one-shot hand-off from the waiting click
    runWaiting(waiting);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [accountReady, waiting]);
  const retryAccount = (section: SpinSection) => {
    setAccountFailed(null);
    setWaiting(section);
    account.retry();
  };

  // After a spin the new cards replace the old ones; screen-reader users hear how many came. Each message is a
  // new node, so two spins that give the same count are both announced. Derived while rendering, once per answer.
  const [spoken, setSpoken] = useState({ recipes: 0, menus: 0, n: 0, text: '' });
  const spinnedRecipes = recipeRound > 0 && recipesUpdated > 0 && spoken.recipes !== recipesUpdated;
  const spinnedMenus = menuRound > 0 && menusUpdated > 0 && spoken.menus !== menusUpdated;
  if (spinnedRecipes || spinnedMenus) {
    const section: SpinSection = spinnedRecipes ? 'recipes' : 'menus';
    const count = section === 'recipes' ? (recipeQuery.data?.recipes.length ?? 0) : (menuQuery.data?.menus.length ?? 0);
    setSpoken({
      recipes: spinnedRecipes ? recipesUpdated : spoken.recipes,
      menus: spinnedMenus && !spinnedRecipes ? menusUpdated : spoken.menus,
      n: spoken.n + 1,
      text: count === 0 ? t(`results.spinNone.${section}`) : t(`results.spinNew.${section}`, { count }),
    });
  }
  const rewind = (section: SpinSection) => {
    setRound(section, Math.max(0, (section === 'menus' ? menuRound : recipeRound) - 1));
  };
  const widerTime = widerCookingTime(cookingTime);
  const dietEmpty = data !== undefined && diets.length > 0 && data.recipes.length === 0 && data.menus.length === 0;
  const widenTo = widerTime !== null && widerTime !== 'any' ? widerTime : null;

  // "Add all missing": the missing products of every recipe and menu card on screen, in one request.
  const recipesShown = data !== undefined && !dietEmpty && !(data.recipes.length === 0 && cookingTime !== 'any');
  const menusShown = data?.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0;
  const allRecipeIds = [
    ...new Set([
      ...(recipesShown ? (recipesData?.recipes ?? []) : []).map((recipe) => recipe.recipeId),
      ...(menusShown ? (menusData?.menus ?? []) : []).flatMap((menu) => [menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId]),
    ]),
  ];
  const showAddAll = data !== undefined && data.gate !== SuggestionGate.hint && allRecipeIds.length > 0;

  const showIntro = items.length > 0 && data?.gate !== SuggestionGate.hint;
  const activeName = fridges.data?.fridges.find((fridge) => fridge.id === fridges.data?.activeFridgeId)?.name ?? null;
  const displayName = user?.displayName?.trim() ?? '';
  const firstName = displayName === '' ? null : (displayName.split(/\s+/)[0] ?? null);

  // The bell is the recipes spin. When its quota is used up the bell says when the next spin is free.
  const recipeQuota = quota?.recipes;
  const recipesWaitUntil =
    recipeQuota !== undefined && recipeQuota.limit !== null && recipeQuota.remaining === 0 && !(recipeRound + 1 <= recipeReached)
      ? recipeQuota.resetsAt
      : null;
  const activeShow = recipeShow.active ? recipeShow : menuShow.active ? menuShow : null;

  if (suggestions.isError) {
    return <QueryErrorView error={suggestions.error} onRetry={() => void suggestions.refetch()} />;
  }

  const recipeTicket = (recipe: RecipeCardDto, index: number) => (
    <RecipeTicket
      key={recipe.recipeId}
      variant="spin"
      layout="row"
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
        else {
          requestSave({
            kind: 'recipe',
            recipeId: recipe.recipeId,
            slug: recipe.slug,
          });
        }
      }}
      footerAction={<AddToListButton recipeIds={[recipe.recipeId]} title={recipe.title} data-cy="results-recipe-add-to-list" />}
      data-cy="results-recipe"
    />
  );

  const menuTicket = (menu: MenuCardDto, index: number) => {
    const title = menuTitle(menu);
    const isSaved = saved.menus.has(menu.menuId);
    const recipeIds: [string, string, string] = [menu.starter.recipeId, menu.main.recipeId, menu.dessert.recipeId];
    return (
      <MenuTicket
        key={menu.menuId}
        index={index + 1}
        title={title}
        courses={COURSES.map((course) => {
          const recipe = menu[course];
          return {
            course,
            title: recipe.title,
            href: paths.recipe(lang, recipe.slug),
            minutes: recipe.minutes,
            imageUrl: mediaUrl(recipe.imageUrl),
            seed: recipe.slug,
            borrowed: menu.borrowedCourses.includes(course),
            ...cardNutrition(recipe),
          };
        })}
        totalMinutes={menu.totalMinutes}
        missing={menu.missing.map((product) => product.name)}
        // "Cook this menu" opens the main course: it is the dish the menu is built around, and its page lists the steps.
        cookHref={paths.recipe(lang, menu.main.slug)}
        saveAction={
          <IconButton
            round
            icon={<HeartIcon filled={isSaved} />}
            aria-label={isSaved ? t('results.savedMenu', { title }) : t('results.saveMenu', { title })}
            aria-pressed={isSaved}
            onClick={() => {
              if (isSaved) {
                requestUnsave({
                  kind: 'menu',
                  menuId: menu.menuId,
                  restore: {
                    starterId: menu.starter.recipeId,
                    mainId: menu.main.recipeId,
                    dessertId: menu.dessert.recipeId,
                    theme: menu.cuisine,
                  },
                });
                return;
              }
              requestSave({ kind: 'menu', menuId: menu.menuId, recipeIds, theme: menu.cuisine });
            }}
            data-cy="menu-card-save"
          />
        }
        footerAction={<AddToListButton recipeIds={recipeIds} title={title} data-cy="menu-card-add-to-list" />}
        data-cy="menu-card"
      />
    );
  };

  return (
    <div className={styles.page} data-cy="results-page">
      <VisuallyHidden role="status" aria-live="polite" data-cy="results-spin-announcement">
        <span key={spoken.n}>{spoken.text}</span>
      </VisuallyHidden>

      {/* No heading and no "based on 0 products" when there is nothing to show yet: the notice below carries the h1. */}
      {showIntro ? (
        <header className={styles.intro}>
          <h1 className={styles.title} data-cy="results-title">
            {t('results.title')}
          </h1>
          <p className={styles.lead} data-cy="results-subtitle">
            {activeName === null
              ? t('results.basedOn', { count: items.length })
              : t('results.basedOnNamed', { count: items.length, name: activeName })}
            {' · '}
            <Link to={paths.fridge(lang)} className={styles.editLink} data-cy="results-edit-fridge">
              {t('results.editFridge')}
            </Link>
          </p>
        </header>
      ) : (
        <Link to={paths.fridge(lang)} className={styles.back} data-cy="results-edit-fridge">
          <ChevronLeftIcon />
          {t('results.editFridge')}
        </Link>
      )}

      {!signedIn ? (
        <div className={styles.banner} data-cy="results-guest-banner">
          <LockIcon className={styles.bannerIcon} />
          <p className={styles.bannerText}>{t('results.guestBanner')}</p>
          <ButtonLink to={paths.login(lang)} variant="dark" size="md" data-cy="results-login">
            {t('nav.login')}
          </ButtonLink>
        </div>
      ) : null}

      {showIntro ? (
        <SpinHero
          active={activeShow !== null}
          progress={activeShow?.progress ?? 0}
          onSkip={() => {
            activeShow?.skip();
          }}
          skipProps={activeShow?.skipProps}
          onRing={() => {
            spin('recipes');
          }}
          bellDisabled={recipesBusy || waiting !== null}
          bellReason={
            recipesWaitUntil !== null ? (
              <QuotaWait feature="spins" resetsAt={recipesWaitUntil} showUpgrade onElapsed={refreshQuota} data-cy="results-recipes-quota" />
            ) : undefined
          }
        >
          <SpinControls
            section="recipes"
            round={recipeRound}
            allowed={capabilities.canSpinRecipes}
            hasMore={(recipesData?.hasMoreRecipes ?? false) && recipeRound < MAX_ROUND}
            busy={recipesBusy || waiting === 'recipes'}
            onSpin={() => {
              spin('recipes');
            }}
            onRewind={() => {
              rewind('recipes');
            }}
            quota={quota?.recipes}
            nextReached={recipeRound + 1 <= recipeReached}
            onQuotaElapsed={refreshQuota}
            waitOnBell
          />
          {accountFailed === 'recipes' ? (
            <SpinAccountFailed
              section="recipes"
              onRetry={() => {
                retryAccount('recipes');
              }}
            />
          ) : null}
          {recipeQuery.isError && !recipeOver ? (
            <SpinFailed
              section="recipes"
              onRewind={() => {
                rewind('recipes');
              }}
            />
          ) : null}
          {data !== undefined ? (
            <SpinControls
              section="menus"
              round={menuRound}
              allowed={capabilities.canSpinMenus}
              hasMore={(menusData?.hasMoreMenus ?? false) && menuRound < MAX_ROUND}
              busy={menusBusy || waiting === 'menus'}
              onSpin={() => {
                spin('menus');
              }}
              onRewind={() => {
                rewind('menus');
              }}
              quota={quota?.menus}
              nextReached={menuRound + 1 <= menuReached}
              onQuotaElapsed={refreshQuota}
              lockedHint={
                data.gate === SuggestionGate.recipesAndMenus ? undefined : t('results.menusHint', { count: Math.max(MENUS_AT - data.productCount, 1) })
              }
            />
          ) : null}
          {accountFailed === 'menus' ? (
            <SpinAccountFailed
              section="menus"
              onRetry={() => {
                retryAccount('menus');
              }}
            />
          ) : null}
          {menuQuery.isError && !menuOver ? (
            <SpinFailed
              section="menus"
              onRewind={() => {
                rewind('menus');
              }}
            />
          ) : null}
        </SpinHero>
      ) : null}

      {showIntro ? (
        <div className={styles.filters} data-cy="results-filters">
          <CookingTimeFilter value={cookingTime} onChange={setCookingTime} compact data-cy="results-cooking-time" />
          <DietFilter value={diets} onChange={setDiets} compact data-cy="results-diets" />
        </div>
      ) : null}

      {items.length === 0 ? (
        <section className={styles.notice} aria-live="polite" data-cy="results-empty">
          <h1 className={styles.noticeTitle}>{t('results.emptyTitle')}</h1>
          <p className={styles.noticeBody}>{t('results.emptyBody')}</p>
          <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="results-empty-cta">
            {t('results.emptyCta')}
          </ButtonLink>
          <BlogLink article={BLOG_ARTICLE.whatToCook} textKey="blogLinks.cookFromWhatYouHave" data-cy="results-empty-blog-link" />
        </section>
      ) : data === undefined ? (
        <SkeletonGroup label={t('common.loading')} data-cy="results-loading">
          <ul className={styles.skeletons}>
            <RecipeTicketSkeleton />
            <RecipeTicketSkeleton />
            <RecipeTicketSkeleton />
          </ul>
        </SkeletonGroup>
      ) : data.gate === SuggestionGate.hint ? (
        <section className={styles.notice} aria-live="polite" data-cy="results-hint">
          <h1 className={styles.noticeTitle}>{t('results.hintTitle', { count: Math.max(RECIPES_AT - data.productCount, 1) })}</h1>
          <p className={styles.noticeBody}>{t('results.hintBody', { recipesAt: RECIPES_AT, menusAt: MENUS_AT })}</p>
          <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" data-cy="results-hint-cta">
            {t('results.emptyCta')}
          </ButtonLink>
        </section>
      ) : (
        <>
          {showAddAll ? (
            <div className={styles.addAll} data-cy="results-add-all">
              <AddToListButton recipeIds={allRecipeIds} label="all" block={false} data-cy="results-add-all-missing" />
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
            <TicketRail
              phase={railPhase(recipeShow.phase, recipeShow.reducedMotion)}
              headingId="results-recipes-title"
              title={t('results.recipesCount', { count: recipesData?.recipes.length ?? 0 })}
              doneTitle={t('spin.rail.orderUpRecipes', { count: recipesData?.recipes.length ?? 0 })}
              printingTitle={t('spin.rail.printingTitle')}
              printer={<TicketPrinter titles={printed.recipes} name={firstName} />}
              count={recipesData?.recipes.length ?? 0}
              skipProps={recipeShow.skipProps}
              className={recipesBusy ? styles.busy : undefined}
              headingDataCy="results-recipes-heading"
              gridDataCy="results-recipes-grid"
              data-cy="results-recipes"
            >
              {(recipesData?.recipes ?? []).map(recipeTicket)}
            </TicketRail>
          )}

          {data.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0 ? (
            <TicketRail
              phase={railPhase(menuShow.phase, menuShow.reducedMotion)}
              headingId="results-menus-title"
              title={t('results.menusCount', { count: menusData?.menus.length ?? 0 })}
              doneTitle={t('spin.rail.orderUpMenus', { count: menusData?.menus.length ?? 0 })}
              printingTitle={t('spin.rail.printingTitle')}
              printer={<TicketPrinter titles={printed.menus} name={firstName} />}
              count={menusData?.menus.length ?? 0}
              skipProps={menuShow.skipProps}
              className={menusBusy ? styles.busy : undefined}
              headingDataCy="results-menus-heading"
              gridDataCy="results-menus-grid"
              data-cy="results-menus"
            >
              {(menusData?.menus ?? []).map(menuTicket)}
            </TicketRail>
          ) : data.gate === SuggestionGate.recipes && !dietEmpty ? (
            <>
              <p className={styles.menusHint} data-cy="results-menus-hint">
                {t('results.menusHint', { count: Math.max(MENUS_AT - data.productCount, 1) })}
              </p>
              <BlogLink article={BLOG_ARTICLE.pantryStaples} textKey="blogLinks.pantryBasics" data-cy="results-menus-hint-blog-link" />
            </>
          ) : null}
          {data.gate === SuggestionGate.recipesAndMenus && data.menus.length > 0 ? (
            <BlogLink article={BLOG_ARTICLE.threeCourseMenus} textKey="blogLinks.menusHow" data-cy="results-menus-blog-link" />
          ) : null}
        </>
      )}
    </div>
  );
}
