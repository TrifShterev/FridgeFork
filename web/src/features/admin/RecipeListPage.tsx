import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useListAdminRecipes } from '../../api/generated/endpoints/admin/admin';
import { AdminRecipeSort } from '../../api/generated/model/adminRecipeSort';
import type { AdminRecipeSummaryDto } from '../../api/generated/model/adminRecipeSummaryDto';
import { ClassificationStatus } from '../../api/generated/model/classificationStatus';
import { Course } from '../../api/generated/model/course';
import { DeletedFilter } from '../../api/generated/model/deletedFilter';
import { Difficulty } from '../../api/generated/model/difficulty';
import { Language } from '../../api/generated/model/language';
import type { ListAdminRecipesParams } from '../../api/generated/model/listAdminRecipesParams';
import { Origin } from '../../api/generated/model/origin';
import { TranslationStateFilter } from '../../api/generated/model/translationStateFilter';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { parseCookingTime, timeBounds } from '../../lib/cookingTime';
import { cuisineName } from '../../lib/cuisine';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { PlusIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './Admin.module.css';
import recipeStyles from './AdminRecipes.module.css';
import { CUISINE_CODES } from './cuisines';

const PAGE_SIZE = 25;
const ANY = '';
const LANGS = [Language.bg, Language.en, Language.fi] as const;

const COURSES = Object.values(Course);
const ORIGINS = Object.values(Origin);
const VISIBILITIES = Object.values(Visibility);
const DIFFICULTIES = Object.values(Difficulty);
const CLASSIFICATIONS = Object.values(ClassificationStatus);
const STATES = Object.values(TranslationStateFilter);
const DELETED = Object.values(DeletedFilter);
const SORTS = Object.values(AdminRecipeSort);

const statusTone: Record<string, TagTone> = {
  draft: 'missing',
  reviewed: 'success',
  machine: 'notice',
  source: 'neutral',
};

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** Admin recipe list: search, filters, sorting and paging over every recipe, including soft-deleted ones. */
export function RecipeListPage() {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const [searchParams, setSearchParams] = useSearchParams();

  const search = searchParams.get('q')?.trim() ?? '';
  const origin = oneOf(ORIGINS, searchParams.get('origin'));
  const visibility = oneOf(VISIBILITIES, searchParams.get('visibility'));
  const course = oneOf(COURSES, searchParams.get('course'));
  const cuisine = searchParams.get('cuisine') ?? '';
  const time = parseCookingTime(searchParams.get('time'));
  const difficulty = oneOf(DIFFICULTIES, searchParams.get('difficulty'));
  const classification = oneOf(CLASSIFICATIONS, searchParams.get('classification'));
  const bgStatus = oneOf(STATES, searchParams.get('bgStatus'));
  const enStatus = oneOf(STATES, searchParams.get('enStatus'));
  const fiStatus = oneOf(STATES, searchParams.get('fiStatus'));
  const deleted = oneOf(DELETED, searchParams.get('deleted')) ?? DeletedFilter.exclude;
  const sort = oneOf(SORTS, searchParams.get('sort')) ?? AdminRecipeSort.updatedDesc;
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

  // The search box keeps its own text so typing does not hit the API per key.
  const [searchText, setSearchText] = useState(search);
  const debouncedSearch = useDebouncedValue(searchText, 300);

  const update = (changes: Record<string, string | null>) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (!('page' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
  };

  useEffect(() => {
    const trimmed = debouncedSearch.trim();
    if (trimmed === search) return;
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (trimmed) next.set('q', trimmed);
        else next.delete('q');
        next.delete('page');
        return next;
      },
      { replace: true },
    );
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedSearch]);

  const params: ListAdminRecipesParams = {
    page,
    pageSize: PAGE_SIZE,
    sort,
    deleted,
    ...(search ? { q: search } : {}),
    ...(origin ? { origin } : {}),
    ...(visibility ? { visibility } : {}),
    ...(course ? { course } : {}),
    ...(cuisine ? { cuisine } : {}),
    ...timeBounds(time),
    ...(difficulty ? { difficulty } : {}),
    ...(classification ? { classification } : {}),
    ...(bgStatus ? { bgStatus } : {}),
    ...(enStatus ? { enStatus } : {}),
    ...(fiStatus ? { fiStatus } : {}),
  };
  const list = useListAdminRecipes(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  const anyOption = (label: string) => ({ value: ANY, label });
  const cuisineCodes = [...new Set([...CUISINE_CODES, ...(cuisine ? [cuisine] : [])])];
  const statusOptions = (anyLabel: string) => [
    anyOption(anyLabel),
    ...STATES.map((value) => ({ value, label: t(`admin.recipes.state.${value}`) })),
  ];

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-recipes-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (list.isError) {
    body = (
      <QueryErrorView
        error={list.error}
        onRetry={() => {
          void list.refetch();
        }}
      />
    );
  } else if (list.data.items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="admin-recipes-empty">
        {t('admin.recipes.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul className={styles.rows} data-cy="admin-recipes-list" aria-busy={list.isPlaceholderData}>
          {list.data.items.map((item) => (
            <RecipeRow
              key={item.id}
              item={item}
              cuisineLabel={item.cuisine ? cuisineName(i18n, t, item.cuisine) : null}
            />
          ))}
        </ul>
        <nav className={styles.pager} aria-label={t('admin.queue.pagination')} data-cy="admin-recipes-pager">
          <Button
            variant="outline"
            size="sm"
            disabled={page <= 1}
            onClick={() => {
              update({ page: String(page - 1) });
            }}
            data-cy="admin-recipes-prev"
          >
            {t('admin.queue.prev')}
          </Button>
          <span data-cy="admin-recipes-page">{t('admin.queue.pageOf', { page, total: totalPages })}</span>
          <Button
            variant="outline"
            size="sm"
            disabled={page >= totalPages}
            onClick={() => {
              update({ page: String(page + 1) });
            }}
            data-cy="admin-recipes-next"
          >
            {t('admin.queue.next')}
          </Button>
        </nav>
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-recipes">
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="admin-recipes-title">
          {t('admin.recipes.title')}
        </h1>
        <ButtonLink
          to={paths.adminRecipeNew(lang)}
          variant="primary"
          size="md"
          iconStart={<PlusIcon />}
          data-cy="admin-recipes-new"
        >
          {t('admin.recipes.new')}
        </ButtonLink>
      </div>
      <p className={styles.lead}>{t('admin.recipes.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-recipes-filters">
        <Input
          className={styles.filterSearch}
          label={t('admin.queue.search')}
          type="search"
          value={searchText}
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="admin-recipes-filter-search"
        />
        <Select
          label={t('admin.recipes.origin')}
          value={origin ?? ANY}
          options={[
            anyOption(t('admin.recipes.anyOrigin')),
            ...ORIGINS.map((value) => ({ value, label: t(`admin.recipes.originValue.${value}`) })),
          ]}
          onChange={(event) => {
            update({ origin: event.target.value });
          }}
          data-cy="admin-recipes-filter-origin"
        />
        <Select
          label={t('admin.recipes.visibility')}
          value={visibility ?? ANY}
          options={[
            anyOption(t('admin.recipes.anyVisibility')),
            ...VISIBILITIES.map((value) => ({ value, label: t(`admin.recipes.visibilityValue.${value}`) })),
          ]}
          onChange={(event) => {
            update({ visibility: event.target.value });
          }}
          data-cy="admin-recipes-filter-visibility"
        />
        <Select
          label={t('admin.queue.course')}
          value={course ?? ANY}
          options={[
            anyOption(t('admin.queue.anyCourse')),
            ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
          ]}
          onChange={(event) => {
            update({ course: event.target.value });
          }}
          data-cy="admin-recipes-filter-course"
        />
        <Select
          label={t('admin.queue.cuisine')}
          value={cuisine}
          options={[
            anyOption(t('admin.recipes.anyCuisine')),
            ...cuisineCodes.map((value) => ({ value, label: cuisineName(i18n, t, value) })),
          ]}
          onChange={(event) => {
            update({ cuisine: event.target.value });
          }}
          data-cy="admin-recipes-filter-cuisine"
        />
        <CookingTimeFilter
          variant="select"
          value={time}
          onChange={(next) => {
            update({ time: next === 'any' ? null : next });
          }}
          data-cy="admin-recipes-filter-time"
        />
        <Select
          label={t('admin.recipes.difficulty')}
          value={difficulty ?? ANY}
          options={[
            anyOption(t('admin.recipes.anyDifficulty')),
            ...DIFFICULTIES.map((value) => ({ value, label: t(`difficulty.${value}`) })),
          ]}
          onChange={(event) => {
            update({ difficulty: event.target.value });
          }}
          data-cy="admin-recipes-filter-difficulty"
        />
        <Select
          label={t('admin.queue.classification')}
          value={classification ?? ANY}
          options={[
            anyOption(t('admin.queue.anyClassification')),
            ...CLASSIFICATIONS.map((value) => ({ value, label: t(`admin.classification.${value}`) })),
          ]}
          onChange={(event) => {
            update({ classification: event.target.value });
          }}
          data-cy="admin-recipes-filter-classification"
        />
        <Select
          label={t('admin.recipes.langStatus', { lang: 'BG' })}
          value={bgStatus ?? ANY}
          options={statusOptions(t('admin.recipes.anyStatus'))}
          onChange={(event) => {
            update({ bgStatus: event.target.value });
          }}
          data-cy="admin-recipes-filter-bg-status"
        />
        <Select
          label={t('admin.recipes.langStatus', { lang: 'EN' })}
          value={enStatus ?? ANY}
          options={statusOptions(t('admin.recipes.anyStatus'))}
          onChange={(event) => {
            update({ enStatus: event.target.value });
          }}
          data-cy="admin-recipes-filter-en-status"
        />
        <Select
          label={t('admin.recipes.langStatus', { lang: 'FI' })}
          value={fiStatus ?? ANY}
          options={statusOptions(t('admin.recipes.anyStatus'))}
          onChange={(event) => {
            update({ fiStatus: event.target.value });
          }}
          data-cy="admin-recipes-filter-fi-status"
        />
        <Select
          label={t('admin.recipes.deleted')}
          value={deleted}
          options={DELETED.map((value) => ({ value, label: t(`admin.recipes.deletedValue.${value}`) }))}
          onChange={(event) => {
            update({ deleted: event.target.value === DeletedFilter.exclude ? null : event.target.value });
          }}
          data-cy="admin-recipes-filter-deleted"
        />
        <Select
          label={t('admin.recipes.sort')}
          value={sort}
          options={SORTS.map((value) => ({ value, label: t(`admin.recipes.sortValue.${value}`) }))}
          onChange={(event) => {
            update({ sort: event.target.value === AdminRecipeSort.updatedDesc ? null : event.target.value });
          }}
          data-cy="admin-recipes-sort"
        />
      </div>

      {list.data ? (
        <p className={styles.counts} data-cy="admin-recipes-count">
          {t('admin.recipes.count', { count: list.data.totalCount })}
        </p>
      ) : null}

      {body}
    </div>
  );
}

interface RecipeRowProps {
  item: AdminRecipeSummaryDto;
  cuisineLabel: string | null;
}

function RecipeRow({ item, cuisineLabel }: RecipeRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const isDeleted = item.deletedAt !== null;
  return (
    <li className={styles.row} data-cy="admin-recipes-row">
      <div className={styles.rowMain}>
        <Link
          to={paths.adminRecipeEdit(lang, item.id)}
          className={styles.rowTitle}
          lang={item.titleLang}
          data-cy="admin-recipes-row-open"
        >
          {item.title}
        </Link>
        <p className={styles.rowMeta}>
          {item.course ? t(`course.${item.course}`) : t('admin.queue.noCourse')}
          {' · '}
          {cuisineLabel ?? t('admin.queue.noCuisine')}
          {' · '}
          {t('admin.recipes.minutesShort', { count: item.minutes })}
        </p>
        <div className={recipeStyles.tags}>
          <Tag tone={item.origin === Origin.catalogue ? 'neutral' : 'notice'} data-cy="admin-recipes-row-origin">
            {t(`admin.recipes.originValue.${item.origin}`)}
          </Tag>
          <Tag tone="neutral" data-cy="admin-recipes-row-visibility">
            {t(`admin.recipes.visibilityValue.${item.visibility}`)}
          </Tag>
          {isDeleted ? (
            <Tag tone="missing" data-cy="admin-recipes-row-deleted">
              {t('admin.recipes.deletedBadge')}
            </Tag>
          ) : null}
        </div>
      </div>
      <div className={styles.rowTags}>
        {LANGS.map((code) => {
          const entry = item.translations.find((translation) => translation.lang === code);
          return (
            <Tag
              key={code}
              tone={entry ? (statusTone[entry.status] ?? 'neutral') : 'missing'}
              data-cy={`admin-recipes-row-status-${code}`}
            >
              {t('admin.queue.rowStatus', {
                lang: code.toUpperCase(),
                status: entry ? t(`admin.status.${entry.status}`) : t('admin.recipes.state.missing'),
              })}
            </Tag>
          );
        })}
      </div>
      <div className={recipeStyles.rowActions}>
        <ButtonLink to={paths.adminRecipeEdit(lang, item.id)} variant="outline" size="sm" data-cy="admin-recipes-row-edit">
          {t('admin.recipes.edit')}
        </ButtonLink>
        {isDeleted ? null : (
          <ButtonLink
            to={paths.adminRecipe(lang, item.id)}
            variant="secondary"
            size="sm"
            data-cy="admin-recipes-row-translations"
          >
            {t('admin.recipes.translations')}
          </ButtonLink>
        )}
      </div>
    </li>
  );
}
