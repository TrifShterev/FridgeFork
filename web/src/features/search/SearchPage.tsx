import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { mediaUrl } from '../../api/http';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { getSearchCatalogueQueryKey, useSearchCatalogue } from '../../api/generated/endpoints/recipes/recipes';
import { Course } from '../../api/generated/model/course';
import type { SearchCatalogueParams } from '../../api/generated/model/searchCatalogueParams';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { parseDiets } from '../../lib/diets';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { SearchIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { Select } from '../../ui/Select/Select';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { cardRating } from '../results/cardRating';
import { CUISINE_CODES } from '../admin/cuisines';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { useSavedIds } from '../auth/useSavedIds';
import styles from './Search.module.css';
import { UpsellCta } from '../pro/UpsellPrompt';

const PAGE_SIZE = 12;
const ANY = '';
const COURSES = Object.values(Course);
/** Upper bounds offered for the total time (minutes); the API takes `maxMinutes`. */
const MAX_MINUTES = ['15', '30', '60', '120'] as const;

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

function SearchSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={styles.grid} data-cy="search-loading">
      <RecipeCardSkeleton />
      <RecipeCardSkeleton />
      <RecipeCardSkeleton />
    </SkeletonGroup>
  );
}

/** Catalogue search (Pro and above). Everyone else sees what Pro adds, with a way to learn more. */
export function SearchPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const { canSearchCatalogue } = useCapabilities();

  if (bootstrapping || (signedIn && user === null)) {
    return (
      <div className={styles.page}>
        <SearchSkeleton label={t('common.loading')} />
      </div>
    );
  }

  // A guest is not redirected: this page says what search is, and offers the plans and an account.
  if (!signedIn) {
    return (
      <div className={styles.page}>
        <LockedFeature
          size="page"
          headingLevel="h1"
          icon={<SearchIcon size={26} />}
          title={t('search.guestTitle')}
          body={t('search.guestBody')}
          actions={
            <>
              <ButtonLink to={paths.pro(lang, { gate: 'search', next: paths.search(lang) })} variant="primary" size="lg" data-cy="search-guest-pro">
                {t('search.guestPlans')}
              </ButtonLink>
              <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="search-guest-login">
                {t('nav.login')}
              </ButtonLink>
              <ButtonLink to={paths.signup(lang)} variant="outline" size="lg" data-cy="search-guest-signup">
                {t('gate.createAccount')}
              </ButtonLink>
            </>
          }
          data-cy="search-guest"
        />
      </div>
    );
  }

  if (!canSearchCatalogue) {
    return (
      <div className={styles.page}>
        <LockedFeature
          size="page"
          headingLevel="h1"
          icon={<SearchIcon size={26} />}
          title={t('search.upsellTitle')}
          body={t('search.upsellBody')}
          actions={
            <UpsellCta plan="pro" showPrice data-cy="search-upsell-pro" />
          }
          data-cy="search-upsell"
        />
      </div>
    );
  }

  return <CatalogueSearch />;
}

/** The search form and the paged results. State lives in the URL, so a search can be shared and reloaded. */
function CatalogueSearch() {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const { requestSave, requestUnsave } = useSaveGate();
  const saved = useSavedIds();
  const [searchParams, setSearchParams] = useSearchParams();

  const q = searchParams.get('q')?.trim() ?? '';
  const course = oneOf(COURSES, searchParams.get('course'));
  const cuisine = searchParams.get('cuisine') ?? '';
  const maxMinutes = oneOf(MAX_MINUTES, searchParams.get('max'));
  const diets = parseDiets(searchParams.getAll('diet'));
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

  // The text box keeps its own value so typing does not hit the API per key.
  const [text, setText] = useState(q);
  const debounced = useDebouncedValue(text, 300);

  const update = (changes: Record<string, string | null>, nextDiets?: readonly string[]) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (nextDiets) {
          next.delete('diet');
          for (const diet of nextDiets) next.append('diet', diet);
        }
        if (!('page' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
  };

  useEffect(() => {
    const trimmed = debounced.trim();
    if (trimmed === q) return;
    update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);

  const params: SearchCatalogueParams = {
    page,
    pageSize: PAGE_SIZE,
    ...(q ? { q } : {}),
    ...(course ? { course } : {}),
    ...(cuisine ? { cuisine } : {}),
    ...(maxMinutes ? { maxMinutes: Number(maxMinutes) } : {}),
    ...(diets.length > 0 ? { diets: [...diets] } : {}),
  };
  const result = useSearchCatalogue(params, {
    query: {
      queryKey: [...getSearchCatalogueQueryKey(params), lang],
      placeholderData: keepPreviousData,
      staleTime: 60_000,
    },
  });
  const data = result.data;
  const totalPages = data ? Math.max(1, Math.ceil(data.totalCount / data.pageSize)) : 1;
  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(cuisine ? [cuisine] : [])])];

  // 403 means the role lost Pro while the page was open.
  if (result.isError && isApiError(result.error) && result.error.status === 403) {
    return (
      <div className={styles.page}>
        <LockedFeature
          size="page"
          headingLevel="h1"
          title={t('search.upsellTitle')}
          body={t('search.upsellBody')}
          actions={
            <UpsellCta plan="pro" showPrice data-cy="search-upsell-pro" />
          }
          data-cy="search-upsell"
        />
      </div>
    );
  }

  return (
    <div className={styles.page} data-cy="search-page">
      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="search-title">
          {t('search.title')}
        </h1>
        <p className={styles.lead}>{t('search.lead')}</p>
      </header>

      <div className={styles.filters} role="search" data-cy="search-filters">
        <Input
          className={styles.filterQuery}
          label={t('search.query')}
          type="search"
          value={text}
          onChange={(event) => {
            setText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="search-query"
        />
        <Select
          label={t('search.course')}
          value={course ?? ANY}
          options={[
            { value: ANY, label: t('search.anyCourse') },
            ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
          ]}
          onChange={(event) => {
            update({ course: event.target.value });
          }}
          data-cy="search-course"
        />
        <Select
          label={t('search.cuisine')}
          value={cuisine}
          options={[
            { value: ANY, label: t('search.anyCuisine') },
            ...cuisineCodes.map((value) => ({ value, label: cuisineName(i18n, t, value) })),
          ]}
          onChange={(event) => {
            update({ cuisine: event.target.value });
          }}
          data-cy="search-cuisine"
        />
        <Select
          label={t('cookingTime.label')}
          value={maxMinutes ?? ANY}
          options={[
            { value: ANY, label: t('cookingTime.option.any') },
            ...MAX_MINUTES.map((value) => ({ value, label: t(`cookingTime.option.${value}`) })),
          ]}
          onChange={(event) => {
            update({ max: event.target.value });
          }}
          data-cy="search-time"
        />
        <DietFilter
          className={styles.filterDiets}
          value={diets}
          onChange={(next) => {
            update({}, next);
          }}
          data-cy="search-diets"
        />
      </div>

      {result.isError ? (
        <QueryErrorView
          error={result.error}
          onRetry={() => {
            void result.refetch();
          }}
        />
      ) : data === undefined ? (
        <SearchSkeleton label={t('common.loading')} />
      ) : data.items.length === 0 ? (
        <section className={styles.notice} aria-live="polite" data-cy="search-empty">
          <h2 className={styles.noticeTitle}>{t('search.emptyTitle')}</h2>
          <p className={styles.noticeBody}>{t('search.emptyBody')}</p>
        </section>
      ) : (
        <section aria-labelledby="search-count" className={styles.results} aria-busy={result.isPlaceholderData}>
          <h2 id="search-count" className={styles.count} data-cy="search-count">
            {t('search.count', { count: data.totalCount })}
          </h2>
          <ul className={styles.grid} data-cy="search-results">
            {data.items.map((recipe) => (
              <li key={recipe.recipeId}>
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
                  saved={saved.recipes.has(recipe.recipeId)}
                  onToggleSave={() => {
                    if (saved.recipes.has(recipe.recipeId)) requestUnsave({ kind: 'recipe', recipeId: recipe.recipeId });
                    else requestSave({ kind: 'recipe', recipeId: recipe.recipeId, slug: recipe.slug });
                  }}
                  data-cy="search-result"
                />
              </li>
            ))}
          </ul>
          <nav className={styles.pager} aria-label={t('pager.label')} data-cy="search-pager">
            <Button
              variant="outline"
              size="sm"
              disabled={page <= 1}
              onClick={() => {
                update({ page: String(page - 1) });
              }}
              data-cy="search-prev"
            >
              {t('pager.prev')}
            </Button>
            <span data-cy="search-page-number">{t('pager.pageOf', { page, total: totalPages })}</span>
            <Button
              variant="outline"
              size="sm"
              disabled={page >= totalPages}
              onClick={() => {
                update({ page: String(page + 1) });
              }}
              data-cy="search-next"
            >
              {t('pager.next')}
            </Button>
          </nav>
        </section>
      )}
    </div>
  );
}
