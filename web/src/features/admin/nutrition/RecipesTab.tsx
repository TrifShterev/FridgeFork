import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useListRecipeNutritionReview } from '../../../api/generated/endpoints/admin/admin';
import type { AdminRecipeReviewRowDto } from '../../../api/generated/model/adminRecipeReviewRowDto';
import { RecipeReviewReasonFilter } from '../../../api/generated/model/recipeReviewReasonFilter';
import { RecipeReviewStateFilter } from '../../../api/generated/model/recipeReviewStateFilter';
import { RecipeReviewStatusFilter } from '../../../api/generated/model/recipeReviewStatusFilter';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import styles from '../Admin.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import { useListTop } from '../adminListHelpers';
import { formatNumber } from './nutritionHelpers';
import { describeReviewError } from './recipeReviewText';
import { ReviewReasons } from './ReviewReasons';
import { useRecipeReview, type RecipeReviewOutcome } from './useRecipeReview';
import local from './NutritionRecipes.module.css';

const STATUSES = Object.values(RecipeReviewStatusFilter);
const REASONS = Object.values(RecipeReviewReasonFilter);
const STATES = Object.values(RecipeReviewStateFilter);

/** This tab's own query parameters; the products tab uses the unprefixed names. */
const PARAM = { status: 'rStatus', reason: 'rReason', review: 'rReview', q: 'rQ', page: 'rPage' } as const;

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

interface Notice {
  recipeId: string;
  /** Where the row was when the action started. */
  index: number;
  title: string;
  accepted: boolean;
  error?: unknown;
}

interface RecipeRowProps {
  row: AdminRecipeReviewRowDto;
  index: number;
  error: unknown;
  onStart: () => void;
  onDone: (notice: Notice) => void;
}

function RecipeRow({ row, index, error, onStart, onDone }: RecipeRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const review = useRecipeReview(row.recipeId, (outcome: RecipeReviewOutcome) => {
    onDone({ recipeId: row.recipeId, index, title: row.title, ...outcome });
  });
  const accepted = row.acceptedAt !== null && !row.needsReview;
  const titleId = `nutrition-recipe-title-${row.recipeId}`;
  return (
    <li className={local.row} tabIndex={-1} aria-labelledby={titleId} data-cy="nutrition-recipe-row" data-recipe-id={row.recipeId}>
      <div className={local.head}>
        <h2 id={titleId} className={local.title} data-cy="nutrition-recipe-row-title">
          {row.title}
        </h2>
        <div className={local.tags}>
          <Tag
            tone={row.status === 'high' ? 'success' : row.status === 'unavailable' ? 'missing' : 'notice'}
            data-cy="nutrition-recipe-row-status"
          >
            {t(`admin.nutrition.preview.status.${row.status}`)}
          </Tag>
          {accepted ? (
            <Tag tone="success" data-cy="nutrition-recipe-row-accepted">
              {t('admin.nutrition.review.accepted')}
            </Tag>
          ) : null}
          {row.hiddenByAdmin ? (
            <Tag tone="neutral" data-cy="nutrition-recipe-row-hidden">
              {t('admin.nutrition.review.hidden')}
            </Tag>
          ) : null}
          {row.isStale ? (
            <Tag tone="notice" data-cy="nutrition-recipe-row-stale">
              {t('admin.nutrition.review.recalculating')}
            </Tag>
          ) : null}
        </div>
      </div>
      <p className={styles.rowMeta} data-cy="nutrition-recipe-row-values">
        {row.kcalPerServing === null
          ? t('admin.nutrition.review.noEnergy')
          : t('admin.nutrition.review.kcalPerServing', { kcal: formatNumber(lang, row.kcalPerServing, 0) })}
        {' \u00b7 '}
        {t('admin.nutrition.review.servings', { count: row.baseServings })}
      </p>
      <ReviewReasons reasons={row.reasons} servings={row.baseServings} data-cy="nutrition-recipe-row-reasons" />
      {row.needsReview && row.acceptedAt !== null ? (
        <p className={styles.bannerInfo} data-cy="nutrition-recipe-row-lapsed">
          {t('admin.nutrition.review.lapsed')}
        </p>
      ) : null}
      {row.needsReview && !row.canAccept && !row.isStale ? (
        <p className={styles.hint} data-cy="nutrition-recipe-row-not-acceptable">
          {t('admin.nutrition.review.notAcceptable')}
        </p>
      ) : null}
      {error === undefined ? null : (
        <p className={styles.bannerError} role="alert" data-cy="nutrition-recipe-row-error">
          {describeReviewError(t, error)}
        </p>
      )}
      <div className={local.actions}>
        {accepted || row.canAccept ? (
          // One element for both actions, so that focus stays on it when the row remains in the list.
          <Button
            variant={accepted ? 'outline' : 'primary'}
            size="sm"
            loading={review.isPending}
            aria-describedby={titleId}
            onClick={() => {
              onStart();
              review.submit(!accepted, row.calculatedAt);
            }}
            data-cy={accepted ? 'nutrition-recipe-undo' : 'nutrition-recipe-accept'}
          >
            {accepted ? t('admin.nutrition.review.undo') : t('admin.nutrition.review.accept')}
          </Button>
        ) : null}
        <Link
          to={paths.adminRecipeEdit(lang, row.recipeId)}
          className={`${styles.inlineLink ?? ''} ${local.actionLink ?? ''}`}
          aria-describedby={titleId}
          data-cy="nutrition-recipe-edit"
        >
          {t('admin.nutrition.review.edit')}
        </Link>
        <Link
          to={paths.recipe(lang, row.slug)}
          className={`${styles.inlineLink ?? ''} ${local.actionLink ?? ''}`}
          aria-describedby={titleId}
          data-cy="nutrition-recipe-open"
        >
          {t('admin.nutrition.review.open')}
        </Link>
      </div>
    </li>
  );
}

/** Admin → Nutrition → Recipes: the recipes a plausibility rule flagged, with accept and undo. */
export function RecipesTab() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const status = oneOf(STATUSES, searchParams.get(PARAM.status)) ?? RecipeReviewStatusFilter.highAndMedium;
  const reason = oneOf(REASONS, searchParams.get(PARAM.reason)) ?? RecipeReviewReasonFilter.any;
  const state = oneOf(STATES, searchParams.get(PARAM.review)) ?? RecipeReviewStateFilter.needsReview;
  const q = searchParams.get(PARAM.q) ?? '';
  const page = Math.max(1, Number(searchParams.get(PARAM.page)) || 1);

  const [notice, setNotice] = useState<Notice | null>(null);

  const update = (changes: Partial<Record<keyof typeof PARAM, string | null>>) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes) as [keyof typeof PARAM, string | null][]) {
          if (value === null || value === '') next.delete(PARAM[key]);
          else next.set(PARAM[key], value);
        }
        if (!('page' in changes)) next.delete(PARAM.page);
        return next;
      },
      { replace: true },
    );
  };

  /** A change made by the Admin: the outcome of the last action no longer belongs to the list shown. */
  const filter = (changes: Partial<Record<keyof typeof PARAM, string | null>>) => {
    setNotice(null);
    update(changes);
  };

  const [searchText, setSearchText] = useState(q);
  const debounced = useDebouncedValue(searchText, 300);
  useEffect(() => {
    const trimmed = debounced.trim();
    if (trimmed !== q) update({ q: trimmed });
    // Only the debounced text triggers this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);

  const list = useListRecipeNutritionReview(
    { status, reason, review: state, page, lang, ...(q === '' ? {} : { q }) },
    { query: { placeholderData: keepPreviousData, staleTime: 0 } },
  );
  const items = list.data?.items ?? [];
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  useEffect(() => {
    if (list.data && !list.isPlaceholderData && page > totalPages) update({ page: String(totalPages) });
    // `update` only rewrites the URL.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list.data, list.isPlaceholderData, page, totalPages]);

  // When the row that held the focus left the list, move on to the row now in its place.
  const listRef = useRef<HTMLUListElement>(null);
  const { ref: countRef } = listTop;
  useEffect(() => {
    if (notice === null) return;
    const active = document.activeElement;
    if (active !== null && active !== document.body) return;
    const rows = listRef.current?.children;
    const next = rows?.[Math.min(notice.index, rows.length - 1)];
    if (next instanceof HTMLElement) next.focus();
    else countRef.current?.focus();
  }, [notice, countRef]);

  const failed = notice?.error === undefined ? null : notice;
  const failedRowShown = failed !== null && items.some((row) => row.recipeId === failed.recipeId);

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="nutrition-recipe-loading">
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
  } else if (items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="nutrition-recipe-empty">
        {t('admin.nutrition.review.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul ref={listRef} className={styles.rows} aria-busy={list.isFetching} data-cy="nutrition-recipe-list">
          {items.map((row, index) => (
            <RecipeRow
              key={row.recipeId}
              row={row}
              index={index}
              error={failed?.recipeId === row.recipeId ? failed.error : undefined}
              onStart={() => {
                setNotice(null);
              }}
              onDone={setNotice}
            />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={listTop.focusTop}
          data-cy="nutrition-recipe-pagination"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="nutrition-recipe-tab">
      <p className={styles.lead} data-cy="nutrition-recipe-lead">
        {t('admin.nutrition.review.lead')}
      </p>
      <div className={styles.filters} role="search" data-cy="nutrition-recipe-filters">
        <Select
          label={t('admin.nutrition.filters.status')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.nutrition.review.statusOption.${value}`) }))}
          onChange={(event) => {
            filter({ status: event.target.value === RecipeReviewStatusFilter.highAndMedium ? null : event.target.value });
          }}
          data-cy="nutrition-recipe-filter-status"
        />
        <Select
          label={t('admin.nutrition.review.filters.reason')}
          value={reason}
          options={REASONS.map((value) => ({ value, label: t(`admin.nutrition.review.reasonOption.${value}`) }))}
          onChange={(event) => {
            filter({ reason: event.target.value === RecipeReviewReasonFilter.any ? null : event.target.value });
          }}
          data-cy="nutrition-recipe-filter-reason"
        />
        <Select
          label={t('admin.nutrition.review.filters.state')}
          value={state}
          options={STATES.map((value) => ({ value, label: t(`admin.nutrition.review.stateOption.${value}`) }))}
          onChange={(event) => {
            filter({ review: event.target.value === RecipeReviewStateFilter.needsReview ? null : event.target.value });
          }}
          data-cy="nutrition-recipe-filter-review"
        />
        <Input
          label={t('admin.nutrition.review.filters.search')}
          type="search"
          value={searchText}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setNotice(null);
            setSearchText(event.target.value);
          }}
          data-cy="nutrition-recipe-search"
        />
      </div>
      <ResultCount
        innerRef={listTop.ref}
        text={list.data ? t('admin.nutrition.review.count', { count: list.data.totalCount }) : ''}
        data-cy="nutrition-recipe-count"
      />
      <p
        className={notice !== null && notice.error === undefined ? styles.bannerSuccess : local.announce}
        role="status"
        data-cy="nutrition-recipe-result"
      >
        {notice !== null && notice.error === undefined
          ? t(notice.accepted ? 'admin.nutrition.review.acceptedResult' : 'admin.nutrition.review.undoneResult', { title: notice.title })
          : ''}
      </p>
      {failed === null || failedRowShown ? null : (
        <p className={styles.bannerError} role="alert" data-cy="nutrition-recipe-error">
          {failed.title}: {describeReviewError(t, failed.error)}
        </p>
      )}
      {body}
    </div>
  );
}
