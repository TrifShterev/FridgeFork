import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import {
  getGetNutritionReviewStatsQueryKey,
  getListNutritionReviewQueryKey,
  useConfirmNutritionMatchesBulk,
  useGetNutritionReviewStats,
  useListNutritionReview,
  useListNutritionSources,
} from '../../../api/generated/endpoints/admin/admin';
import { NutritionConfidenceFilter } from '../../../api/generated/model/nutritionConfidenceFilter';
import { NutritionMethodFilter } from '../../../api/generated/model/nutritionMethodFilter';
import { NutritionReviewStatusFilter } from '../../../api/generated/model/nutritionReviewStatusFilter';
import type { NutritionBulkSkipReason } from '../../../api/generated/model/nutritionBulkSkipReason';
import type { NutritionReviewRowDto } from '../../../api/generated/model/nutritionReviewRowDto';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { ProgressBar } from '../../../ui/ProgressBar/ProgressBar';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { VisuallyHidden } from '../../../ui/VisuallyHidden/VisuallyHidden';
import styles from '../Admin.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import userStyles from '../AdminUsers.module.css';
import { ConfirmAllDialog } from './ConfirmAllDialog';
import { labelLine } from '../labelLine';
import { NutritionDetail } from './NutritionDetail';
import { useConfirmAll } from './useConfirmAll';
import { describeNutritionError, formatNumber, MAX_BULK, otherNames, pickName, skipReasonKey, valuesLine } from './nutritionHelpers';
import local from './Nutrition.module.css';

const PAGE_SIZE = 50;
const STATUSES = Object.values(NutritionReviewStatusFilter);
const METHODS = Object.values(NutritionMethodFilter);
const CONFIDENCES = Object.values(NutritionConfidenceFilter);
const TRI = ['any', 'yes', 'no'] as const;
type Tri = (typeof TRI)[number];

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

function triToBool(value: Tri): boolean | undefined {
  return value === 'any' ? undefined : value === 'yes';
}

function Stats() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const stats = useGetNutritionReviewStats({ top: 1000 }, { query: { staleTime: 15_000 } });
  if (stats.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="nutrition-stats-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (stats.isError) {
    return (
      <p className={userStyles.formError} role="alert" data-cy="nutrition-stats-error">
        {describeNutritionError(t, stats.error)}
      </p>
    );
  }
  const s = stats.data;
  const required = s.gate.requiredDone;
  return (
    <section className={local.stats} aria-labelledby="nutrition-stats-title" data-cy="nutrition-stats">
      <div className={local.statsHead}>
        <h2 id="nutrition-stats-title">{t('admin.nutrition.stats.title', { top: s.top })}</h2>
        <Tag tone={s.gate.met ? 'success' : 'notice'} data-cy="nutrition-gate-status">
          {s.gate.met ? t('admin.nutrition.stats.gateMet') : t('admin.nutrition.stats.gateOpen')}
        </Tag>
      </div>
      <ProgressBar
        label={t('admin.nutrition.stats.done')}
        value={s.done}
        max={required}
        valueText={`${formatNumber(lang, s.done, 0)} / ${formatNumber(lang, required, 0)}`}
        hint={t('admin.nutrition.stats.doneHint', { confirmed: s.confirmed, noMatch: s.noMatch, negligible: s.negligible, suggested: s.suggested })}
        tone={s.gate.doneMet ? 'success' : 'accent'}
        data-cy="nutrition-gate-done"
      />
      <ProgressBar
        label={t('admin.nutrition.stats.convertible')}
        value={s.convertibleShare * 100}
        max={100}
        valueText={`${formatNumber(lang, s.convertibleShare * 100)} % / ${formatNumber(lang, s.gate.requiredConvertibleShare * 100, 0)} %`}
        hint={t('admin.nutrition.stats.convertibleHint', { noDensity: s.noDensityLines, noUnitWeight: s.noUnitWeightLines })}
        tone={s.gate.convertibleMet ? 'success' : 'accent'}
        data-cy="nutrition-gate-convertible"
      />
    </section>
  );
}

/** Admin review of the nutrition match per catalogue product: queue, detail panel, preview and bulk confirm. */
export function NutritionPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();
  const status = oneOf(STATUSES, searchParams.get('status')) ?? NutritionReviewStatusFilter.pending;
  const method = oneOf(METHODS, searchParams.get('method')) ?? NutritionMethodFilter.any;
  const confidence = oneOf(CONFIDENCES, searchParams.get('confidence')) ?? NutritionConfidenceFilter.any;
  const source = searchParams.get('source') ?? '';
  const density = oneOf(TRI, searchParams.get('density')) ?? 'any';
  const unitWeight = oneOf(TRI, searchParams.get('unitWeight')) ?? 'any';
  const q = searchParams.get('q') ?? '';
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const selectedId = searchParams.get('product');

  const update = (changes: Record<string, string | null>) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (!('page' in changes) && !('product' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
  };

  const [searchText, setSearchText] = useState(q);
  const debounced = useDebouncedValue(searchText, 300);
  useEffect(() => {
    const trimmed = debounced.trim();
    if (trimmed !== q) update({ q: trimmed });
    // Only the debounced text triggers this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);

  const sources = useListNutritionSources({ query: { staleTime: 60_000 } });
  const hasDensity = triToBool(density);
  const needsUnitWeight = triToBool(unitWeight);
  const list = useListNutritionReview(
    {
      status,
      method,
      confidence,
      page,
      pageSize: PAGE_SIZE,
      ...(source === '' ? {} : { source }),
      ...(hasDensity === undefined ? {} : { hasDensity }),
      ...(needsUnitWeight === undefined ? {} : { needsUnitWeight }),
      ...(q === '' ? {} : { q }),
    },
    { query: { placeholderData: keepPreviousData, staleTime: 15_000 } },
  );
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;
  const items = list.data?.items ?? [];

  useEffect(() => {
    if (list.data && !list.isPlaceholderData && page > totalPages) update({ page: String(totalPages) });
    // `update` only rewrites the URL.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list.data, list.isPlaceholderData, page, totalPages]);

  // Bulk selection: only suggested rows can be confirmed.
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [confirming, setConfirming] = useState(false);
  const [bulkResult, setBulkResult] = useState<string | null>(null);
  const [bulkError, setBulkError] = useState<string | null>(null);
  const bulk = useConfirmNutritionMatchesBulk();
  const cancelRef = useRef<HTMLButtonElement>(null);
  // Suggested rows, and AI "no match" rows nobody reviewed yet (confirming turns them into a reviewed no-match).
  const selectableOf = (row: NutritionReviewRowDto) => row.profile.status === 'suggested' || (row.profile.status === 'noMatch' && !row.isDone);
  const confirmAll = useConfirmAll({
    filters: {
      status,
      method,
      confidence,
      ...(source === '' ? {} : { source }),
      ...(hasDensity === undefined ? {} : { hasDensity }),
      ...(needsUnitWeight === undefined ? {} : { needsUnitWeight }),
      ...(q === '' ? {} : { q }),
    },
    onFinished: ({ result, error }) => {
      setSelected(new Set());
      setBulkResult(result);
      setBulkError(error);
    },
  });
  // Ticks never carry over to rows that are no longer shown.
  const viewKey = `${status}|${method}|${confidence}|${source}|${density}|${unitWeight}|${q}|${String(page)}`;
  const [selectionView, setSelectionView] = useState(viewKey);
  if (selectionView !== viewKey) {
    setSelectionView(viewKey);
    setSelected(new Set());
  }
  const selectableOnPage = items.filter(selectableOf);
  const tickedOnPage = selectableOnPage.filter((row) => selected.has(row.productId)).length;
  const chosen = items.filter((row) => selected.has(row.productId) && selectableOf(row));
  const toggle = (id: string, on: boolean) => {
    setSelected((previous) => {
      const next = new Set(previous);
      if (on) next.add(id);
      else next.delete(id);
      return next;
    });
  };
  const selectAll = () => {
    setSelected(new Set(items.filter(selectableOf).slice(0, MAX_BULK).map((row) => row.productId)));
  };

  const selectPage = (on: boolean) => {
    setSelected(on ? new Set(selectableOnPage.slice(0, MAX_BULK).map((row) => row.productId)) : new Set());
  };

  const runBulk = () => {
    setBulkError(null);
    setBulkResult(null);
    bulk.mutate(
      { data: { items: chosen.map((row) => ({ productId: row.productId, rowVersion: row.rowVersion })) } },
      {
        onSuccess: (response) => {
          setConfirming(false);
          setSelected(new Set());
          const reasons = new Map<NutritionBulkSkipReason, number>();
          for (const skipped of response.skipped) reasons.set(skipped.reason, (reasons.get(skipped.reason) ?? 0) + 1);
          setBulkResult(
            [
              t('admin.nutrition.bulk.confirmed', { count: response.confirmed.length }),
              response.skipped.length > 0
                ? t('admin.nutrition.bulk.skipped', {
                    count: response.skipped.length,
                    reasons: [...reasons].map(([reason, count]) => `${t(skipReasonKey(reason))} (${String(count)})`).join(', '),
                  })
                : '',
              response.notFound.length > 0 ? t('admin.nutrition.bulk.notFound', { count: response.notFound.length }) : '',
            ]
              .filter((part) => part !== '')
              .join(' '),
          );
          void queryClient.invalidateQueries({ queryKey: getListNutritionReviewQueryKey() });
          void queryClient.invalidateQueries({ queryKey: getGetNutritionReviewStatsQueryKey() });
        },
        onError: (failure) => {
          setConfirming(false);
          setBulkError(describeNutritionError(t, failure));
          void queryClient.invalidateQueries({ queryKey: getListNutritionReviewQueryKey() });
        },
      },
    );
  };

  const tableRow = (row: NutritionReviewRowDto) => {
    const name = pickName(row.names, lang);
    const others = otherNames(row.names, lang);
    const profile = row.profile;
    const isOpen = selectedId === row.productId;
    return (
      <tr key={row.productId} className={isOpen ? local.rowSelected : undefined} data-cy="nutrition-row" data-product-id={row.productId}>
        <td>
          <Checkbox
            checked={selected.has(row.productId)}
            disabled={!selectableOf(row) || (!selected.has(row.productId) && selected.size >= MAX_BULK)}
            onChange={(on) => {
              toggle(row.productId, on);
            }}
            label={<VisuallyHidden>{t('admin.nutrition.table.select', { name: name?.text ?? '' })}</VisuallyHidden>}
            data-cy="nutrition-row-select"
          />
        </td>
        <td>
          <button
            type="button"
            className={local.nameButton}
            aria-pressed={isOpen}
            title={others.map((other) => `${other.lang.toUpperCase()} \u00b7 ${other.text}`).join('\n')}
            onClick={() => {
              update({ product: isOpen ? null : row.productId });
            }}
            data-cy="nutrition-row-open"
            lang={name?.lang}
          >
            {name?.text ?? row.externalId ?? row.productId}
          </button>
          {others.map((other) => (
            <p key={other.lang} className={local.meta} lang={other.lang}>
              {other.text}
            </p>
          ))}
          {profile.yieldGroup === null ? null : (
            <p className={local.meta} data-cy="nutrition-row-yield-group">
              {t('admin.nutrition.yieldGroup.row', { label: labelLine(t, `admin.yieldGroup.${profile.yieldGroup}`, profile.yieldGroupSource, profile.yieldGroupConfidence) })}
            </p>
          )}
        </td>
        <td className={local.num}>{formatNumber(lang, row.usageCount, 0)}</td>
        <td>
          <Tag tone={profile.status === 'confirmed' ? 'success' : profile.status === 'suggested' ? 'notice' : 'neutral'} data-cy="nutrition-row-status">
            {t(`admin.nutrition.status.${profile.status}`)}
          </Tag>
          {profile.isNegligible ? <Tag tone="pantry">{t('admin.nutrition.negligible')}</Tag> : null}
        </td>
        <td>
          {profile.method === null ? (
            '\u2014'
          ) : (
            <>
              {t(`admin.nutrition.method.${profile.method}`)}
              {profile.aiConfidence === null ? null : (
                <Tag tone={profile.aiConfidence === 'low' ? 'missing' : 'neutral'} data-cy="nutrition-row-confidence">
                  {t(`admin.nutrition.confidence.${profile.aiConfidence}`)}
                </Tag>
              )}
            </>
          )}
        </td>
        <td>
          {row.food === null ? (
            '\u2014'
          ) : (
            <>
              <Tag tone="neutral">{row.food.source}</Tag>{' '}
              <span lang={pickName(row.food.names, lang)?.lang}>{pickName(row.food.names, lang)?.text}</span>
              <p className={local.meta}>{valuesLine(t, lang, row.food.per100G)}</p>
            </>
          )}
        </td>
        <td className={local.num}>{profile.densityGPerMl === null ? '\u2014' : formatNumber(lang, profile.densityGPerMl, 3)}</td>
        <td>
          <div className={local.badges}>
            {row.unitWeights.confirmed > 0 ? <Tag tone="success">{t('admin.nutrition.table.weightsConfirmed', { count: row.unitWeights.confirmed })}</Tag> : null}
            {row.unitWeights.suggested > 0 ? <Tag tone="notice">{t('admin.nutrition.table.weightsSuggested', { count: row.unitWeights.suggested })}</Tag> : null}
            {row.needsUnitWeight ? <Tag tone="missing">{t('admin.nutrition.table.needsWeight')}</Tag> : null}
          </div>
        </td>
      </tr>
    );
  };

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="nutrition-loading">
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
      <p className={styles.empty} data-cy="nutrition-empty">
        {t('admin.nutrition.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <div className={local.bulkBar} data-cy="nutrition-bulk-bar">
          <Button variant="outline" size="sm" onClick={selectAll} data-cy="nutrition-select-suggested">
            {t('admin.nutrition.bulk.selectSuggested')}
          </Button>
          <Button
            variant="primary"
            disabled={chosen.length === 0 || bulk.isPending}
            onClick={() => {
              setConfirming(true);
            }}
            data-cy="nutrition-bulk-confirm"
          >
            {t('admin.nutrition.bulk.button', { count: chosen.length, max: MAX_BULK })}
          </Button>
          <Button
            variant="outline"
            size="sm"
            loading={confirmAll.phase === 'checking' && confirmAll.scope === 'suggested'}
            disabled={confirmAll.phase !== 'idle' || bulk.isPending}
            onClick={() => {
              void confirmAll.check('suggested');
            }}
            data-cy="nutrition-confirm-all-suggested"
          >
            {t('admin.nutrition.bulkAll.suggestedButton')}
          </Button>
          <Button
            variant="outline"
            size="sm"
            loading={confirmAll.phase === 'checking' && confirmAll.scope === 'all'}
            disabled={confirmAll.phase !== 'idle' || bulk.isPending}
            onClick={() => {
              void confirmAll.check('all');
            }}
            data-cy="nutrition-confirm-all"
          >
            {t('admin.nutrition.bulkAll.allButton')}
          </Button>
        </div>
        <div className={local.scroll}>
          <table className={local.table} data-cy="nutrition-table">
            <thead>
              <tr>
                <th scope="col" className={local.selectAllCell}>
                  <Checkbox
                    checked={selectableOnPage.length > 0 && tickedOnPage === selectableOnPage.length}
                    indeterminate={tickedOnPage > 0 && tickedOnPage < selectableOnPage.length}
                    disabled={selectableOnPage.length === 0}
                    onChange={selectPage}
                    label={<VisuallyHidden>{t('admin.nutrition.table.selectPage')}</VisuallyHidden>}
                    data-cy="nutrition-select-page"
                  />
                </th>
                <th scope="col">{t('admin.nutrition.table.product')}</th>
                <th scope="col" className={local.num}>
                  {t('admin.nutrition.table.lines')}
                </th>
                <th scope="col">{t('admin.nutrition.table.status')}</th>
                <th scope="col">{t('admin.nutrition.table.method')}</th>
                <th scope="col">{t('admin.nutrition.table.food')}</th>
                <th scope="col" className={local.num}>
                  {t('admin.nutrition.table.density')}
                </th>
                <th scope="col">{t('admin.nutrition.table.weights')}</th>
              </tr>
            </thead>
            <tbody>{items.map(tableRow)}</tbody>
          </table>
        </div>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={() => { /* the list is short enough to keep the scroll position */ }}
          data-cy="nutrition-pagination"
        />
      </>
    );
  }

  const densityOptions = [
    { value: 'any', label: t('admin.nutrition.filters.hasDensity.any') },
    { value: 'yes', label: t('admin.nutrition.filters.hasDensity.yes') },
    { value: 'no', label: t('admin.nutrition.filters.hasDensity.no') },
  ];
  const weightOptions = [
    { value: 'any', label: t('admin.nutrition.filters.needsUnitWeight.any') },
    { value: 'yes', label: t('admin.nutrition.filters.needsUnitWeight.yes') },
    { value: 'no', label: t('admin.nutrition.filters.needsUnitWeight.no') },
  ];

  return (
    <div className={styles.page} data-cy="nutrition-page">
      <h1 className={styles.title} data-cy="nutrition-title">
        {t('admin.nutrition.title')}
      </h1>
      <p className={styles.lead}>{t('admin.nutrition.lead')}</p>
      <Stats />
      <div className={styles.filters} role="search" data-cy="nutrition-filters">
        <Select
          label={t('admin.nutrition.filters.status')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.nutrition.filters.statusOption.${value}`) }))}
          onChange={(event) => {
            update({ status: event.target.value === NutritionReviewStatusFilter.pending ? null : event.target.value });
          }}
          data-cy="nutrition-filter-status"
        />
        <Select
          label={t('admin.nutrition.filters.method')}
          value={method}
          options={METHODS.map((value) => ({ value, label: t(`admin.nutrition.filters.methodOption.${value}`) }))}
          onChange={(event) => {
            update({ method: event.target.value === NutritionMethodFilter.any ? null : event.target.value });
          }}
          data-cy="nutrition-filter-method"
        />
        <Select
          label={t('admin.nutrition.filters.confidence')}
          value={confidence}
          options={CONFIDENCES.map((value) => ({ value, label: t(`admin.nutrition.confidence.${value}`) }))}
          onChange={(event) => {
            update({ confidence: event.target.value === NutritionConfidenceFilter.any ? null : event.target.value });
          }}
          data-cy="nutrition-filter-confidence"
        />
        <Select
          label={t('admin.nutrition.filters.source')}
          value={source}
          options={[{ value: '', label: t('admin.nutrition.filters.any') }, ...(sources.data?.items ?? []).map((item) => ({ value: item.code, label: item.name }))]}
          onChange={(event) => {
            update({ source: event.target.value });
          }}
          data-cy="nutrition-filter-source"
        />
        <Select
          label={t('admin.nutrition.filters.hasDensity.label')}
          value={density}
          options={densityOptions}
          onChange={(event) => {
            update({ density: event.target.value === 'any' ? null : event.target.value });
          }}
          data-cy="nutrition-filter-density"
        />
        <Select
          label={t('admin.nutrition.filters.needsUnitWeight.label')}
          value={unitWeight}
          options={weightOptions}
          onChange={(event) => {
            update({ unitWeight: event.target.value === 'any' ? null : event.target.value });
          }}
          data-cy="nutrition-filter-unit-weight"
        />
        <Input
          label={t('admin.nutrition.filters.search')}
          type="search"
          value={searchText}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          data-cy="nutrition-search"
        />
      </div>
      <ResultCount text={list.data ? t('admin.nutrition.count', { count: list.data.totalCount }) : ''} data-cy="nutrition-count" />
      {bulkResult === null ? null : (
        <p className={local.notice} role="status" data-cy="nutrition-bulk-result">
          {bulkResult}
        </p>
      )}
      {bulkError === null ? null : (
        <p className={userStyles.formError} role="alert" data-cy="nutrition-bulk-error">
          {bulkError}
        </p>
      )}
      <div className={selectedId === null ? local.layout : `${local.layout} ${local.layoutWithDetail}`}>
        <div className={styles.page}>{body}</div>
        {selectedId === null ? null : (
          <div className={local.detailWrap}>
            <NutritionDetail
              key={selectedId}
              productId={selectedId}
              onClose={() => {
                update({ product: null });
              }}
            />
          </div>
        )}
      </div>
      <ConfirmAllDialog state={confirmAll} />
      <Modal
        open={confirming}
        onClose={() => {
          setConfirming(false);
        }}
        title={t('admin.nutrition.bulk.confirmTitle')}
        description={t('admin.nutrition.bulk.confirmBody', { count: chosen.length })}
        initialFocusRef={cancelRef}
        data-cy="nutrition-bulk-dialog"
      >
        <div className={userStyles.formActions}>
          <Button ref={cancelRef} variant="ghost" disabled={bulk.isPending} onClick={() => { setConfirming(false); }} data-cy="nutrition-bulk-cancel">
            {t('common.cancel')}
          </Button>
          <Button variant="primary" loading={bulk.isPending} onClick={runBulk} data-cy="nutrition-bulk-confirm-yes">
            {t('admin.nutrition.bulk.confirmYes', { count: chosen.length })}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
