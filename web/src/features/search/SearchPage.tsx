import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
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
import { cx } from '../../ui/cx';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { ChoiceChips } from '../../ui/ChoiceChips/ChoiceChips';
import { DietFilter } from '../../ui/DietFilter/DietFilter';
import { FilterIcon, SearchIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { Modal } from '../../ui/Modal/Modal';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { Select } from '../../ui/Select/Select';
import { RecipeCardSkeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useIsPhone } from '../../ui/useIsPhone';
import { pageWindow } from '../hubs/hubSeo';
import { cardNutrition } from '../results/cardNutrition';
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
type MaxMinutes = (typeof MAX_MINUTES)[number];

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

/** The filters that live in the bottom sheet on phones and inline on desktop: course, cuisine, diets. */
interface FilterFieldsProps {
  course: Course | undefined;
  cuisine: string;
  cuisineCodes: readonly string[];
  diets: ReturnType<typeof parseDiets>;
  update: (changes: Record<string, string | null>, nextDiets?: readonly string[]) => void;
  idPrefix: string;
}

function FilterFields({ course, cuisine, cuisineCodes, diets, update, idPrefix }: FilterFieldsProps) {
  const { t, i18n } = useTranslation();
  return (
    <>
      <div className={styles.selects}>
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
          data-cy={`${idPrefix}-course`}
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
          data-cy={`${idPrefix}-cuisine`}
        />
      </div>
      <DietFilter
        value={diets}
        onChange={(next) => {
          update({}, next);
        }}
        data-cy={`${idPrefix}-diets`}
      />
    </>
  );
}

/** Numbered pages: real links with the current page marked, plus Previous and Next. */
function Pager({ page, totalPages, hrefFor }: { page: number; totalPages: number; hrefFor: (page: number) => string }) {
  const { t } = useTranslation();
  if (totalPages <= 1) return null;
  return (
    <nav className={styles.pager} aria-label={t('pager.label')} data-cy="search-pager">
      <ul className={styles.pages}>
        <li>
          {page > 1 ? (
            <Link to={hrefFor(page - 1)} replace rel="prev" className={styles.pageLink} data-cy="search-prev">
              {t('pager.prev')}
            </Link>
          ) : (
            <span className={cx(styles.pageLink, styles.pageDisabled)} aria-disabled="true" data-cy="search-prev">
              {t('pager.prev')}
            </span>
          )}
        </li>
        {pageWindow(page, totalPages).map(({ key, page: entry }) => (
          <li key={key}>
            {entry === null ? (
              <span className={styles.gap} aria-hidden="true">
                …
              </span>
            ) : entry === page ? (
              <span className={cx(styles.pageLink, styles.pageCurrent)} aria-current="page" data-cy="search-page-number">
                {entry}
              </span>
            ) : (
              <Link to={hrefFor(entry)} replace className={styles.pageLink} aria-label={t('hub.goToPage', { page: entry })} data-cy={`search-page-${entry}`}>
                {entry}
              </Link>
            )}
          </li>
        ))}
        <li>
          {page < totalPages ? (
            <Link to={hrefFor(page + 1)} replace rel="next" className={styles.pageLink} data-cy="search-next">
              {t('pager.next')}
            </Link>
          ) : (
            <span className={cx(styles.pageLink, styles.pageDisabled)} aria-disabled="true" data-cy="search-next">
              {t('pager.next')}
            </span>
          )}
        </li>
      </ul>
    </nav>
  );
}

/** The search form and the paged results. State lives in the URL, so a search can be shared and reloaded. */
function CatalogueSearch() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const phone = useIsPhone();
  const { requestSave, requestUnsave } = useSaveGate();
  const saved = useSavedIds();
  const [searchParams, setSearchParams] = useSearchParams();
  const [sheetOpen, setSheetOpen] = useState(false);

  const q = searchParams.get('q')?.trim() ?? '';
  const course = oneOf(COURSES, searchParams.get('course'));
  const cuisine = searchParams.get('cuisine') ?? '';
  const maxMinutes = oneOf(MAX_MINUTES, searchParams.get('max'));
  const diets = parseDiets(searchParams.getAll('diet'));
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

  // The text box keeps its own value so typing does not hit the API per key.
  const [text, setText] = useState(q);
  const debounced = useDebouncedValue(text, 300);
  /** The last query this page wrote to the URL: a different `q` came from elsewhere (the top bar search pill). */
  const writtenQuery = useRef(q);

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
    writtenQuery.current = trimmed;
    update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);

  useEffect(() => {
    if (q === writtenQuery.current) return;
    writtenQuery.current = q;
    setText(q);
  }, [q]);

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
  const sheetFilterCount = (course ? 1 : 0) + (cuisine ? 1 : 0) + diets.length;
  const hrefFor = (target: number) => {
    const next = new URLSearchParams(searchParams);
    if (target <= 1) next.delete('page');
    else next.set('page', String(target));
    const query = next.toString();
    return query ? `?${query}` : '?';
  };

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

  const timeOptions: { value: MaxMinutes | typeof ANY; label: string; 'data-cy': string }[] = [
    { value: ANY, label: t('cookingTime.option.any'), 'data-cy': 'search-time-any' },
    ...MAX_MINUTES.map((value) => ({ value, label: t(`cookingTime.option.${value}`), 'data-cy': `search-time-${value}` })),
  ];

  return (
    <div className={styles.page} data-cy="search-page">
      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="search-title">
          {t('search.title')}
        </h1>
        <p className={styles.lead}>{t('search.lead')}</p>
      </header>

      <div className={styles.filters} role="search" data-cy="search-filters">
        <div className={styles.queryRow}>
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
          {phone ? (
            <Button
              variant="outline"
              size="lg"
              iconStart={<FilterIcon />}
              onClick={() => {
                setSheetOpen(true);
              }}
              data-cy="search-filters-open"
            >
              {t('search.filters')}
              {sheetFilterCount > 0 ? (
                <span className={styles.badge} aria-label={t('search.filtersActive', { count: sheetFilterCount })} data-cy="search-filters-count">
                  {sheetFilterCount}
                </span>
              ) : null}
            </Button>
          ) : null}
        </div>
        <ChoiceChips
          label={t('cookingTime.label')}
          options={timeOptions}
          value={maxMinutes ?? ANY}
          onChange={(value) => {
            update({ max: value });
          }}
          className={styles.timeChips}
          data-cy="search-time"
        />
        {phone ? null : (
          <FilterFields course={course} cuisine={cuisine} cuisineCodes={cuisineCodes} diets={diets} update={update} idPrefix="search" />
        )}
      </div>

      {phone ? (
        <Modal
          open={sheetOpen}
          onClose={() => {
            setSheetOpen(false);
          }}
          title={t('search.filters')}
          className={styles.sheet}
          data-cy="search-sheet"
        >
          <div className={styles.sheetBody}>
            <FilterFields course={course} cuisine={cuisine} cuisineCodes={cuisineCodes} diets={diets} update={update} idPrefix="search-sheet" />
            <div className={styles.sheetActions}>
              {sheetFilterCount > 0 ? (
                <Button
                  variant="ghost"
                  size="lg"
                  onClick={() => {
                    update({ course: null, cuisine: null }, []);
                  }}
                  data-cy="search-sheet-clear"
                >
                  {t('search.clear')}
                </Button>
              ) : null}
              <Button
                variant="primary"
                size="lg"
                onClick={() => {
                  setSheetOpen(false);
                }}
                data-cy="search-sheet-apply"
              >
                {data ? t('search.show', { count: data.totalCount }) : t('search.showNone')}
              </Button>
            </div>
          </div>
        </Modal>
      ) : null}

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
                  variant="compact"
                  title={recipe.title}
                  href={paths.recipe(lang, recipe.slug)}
                  course={toCourse(recipe.course)}
                  seed={recipe.slug}
                  imageUrl={mediaUrl(recipe.imageUrl)}
                  totalMinutes={recipe.minutes}
                  diets={recipe.diets}
                  {...cardRating(recipe)}
                  {...cardNutrition(recipe)}
                  {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                  isMachineTranslated={recipe.origin === 'user' && recipe.language !== lang}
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
          <Pager page={page} totalPages={totalPages} hrefFor={hrefFor} />
        </section>
      )}
    </div>
  );
}
