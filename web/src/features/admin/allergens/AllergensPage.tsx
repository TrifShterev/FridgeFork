import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { getListAllergenReviewQueryKey, useConfirmProductAllergens, useConfirmProductAllergensBulk, useGetAllergenCodes, useListAllergenReview } from '../../../api/generated/endpoints/admin/admin';
import { AllergenConfidenceFilter } from '../../../api/generated/model/allergenConfidenceFilter';
import { AllergenReviewSort } from '../../../api/generated/model/allergenReviewSort';
import { AllergenReviewStatusFilter } from '../../../api/generated/model/allergenReviewStatusFilter';
import type { AllergenReviewRowDto } from '../../../api/generated/model/allergenReviewRowDto';
import { isApiError } from '../../../api/problem';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { cx } from '../../../ui/cx';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import styles from '../Admin.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import userStyles from '../AdminUsers.module.css';
import { describeAdminError } from '../adminErrors';
import localStyles from './Allergens.module.css';
import { CATEGORY_CODES, CEREAL_CODES, missingDetail, NUT_CODES, toggleAllergen } from './allergenRules';

const PAGE_SIZE = 25;
const STATUSES = Object.values(AllergenReviewStatusFilter);
const CONFIDENCES = Object.values(AllergenConfidenceFilter);
const SORTS = Object.values(AllergenReviewSort);

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** Admin review of the AI-drafted allergen sets per catalogue product. Only confirmed sets reach users. */
export function AllergensPage() {
  const { t } = useTranslation();
  const [searchParams, setSearchParams] = useSearchParams();
  const status = oneOf(STATUSES, searchParams.get('status')) ?? AllergenReviewStatusFilter.pending;
  const confidence = oneOf(CONFIDENCES, searchParams.get('confidence')) ?? AllergenConfidenceFilter.any;
  const sort = oneOf(SORTS, searchParams.get('sort')) ?? AllergenReviewSort.usage;
  const q = searchParams.get('q') ?? '';
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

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

  const [searchText, setSearchText] = useState(q);
  const debounced = useDebouncedValue(searchText, 300);
  useEffect(() => {
    const trimmed = debounced.trim();
    if (trimmed !== q) update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);

  const list = useListAllergenReview(
    { status, confidence, sort, page, pageSize: PAGE_SIZE, ...(q === '' ? {} : { q }) },
    { query: { placeholderData: keepPreviousData, staleTime: 15_000 } },
  );
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;
  const items = list.data?.items ?? [];

  // Row state lives here so "Approve this page" sees unsaved chip edits and rows already approved this session.
  const [selections, setSelections] = useState<Record<string, string[]>>({});
  const [savedRows, setSavedRows] = useState<Record<string, AllergenReviewRowDto>>({});
  const selectionOf = (item: AllergenReviewRowDto) => selections[item.productId] ?? item.allergens;
  const setSelection = (id: string, next: string[]) => {
    setSelections((previous) => ({ ...previous, [id]: next }));
  };
  const saveRow = (row: AllergenReviewRowDto) => {
    setSavedRows((previous) => ({ ...previous, [row.productId]: row }));
    setSelection(row.productId, row.allergens);
  };

  const queryClient = useQueryClient();
  const bulk = useConfirmProductAllergensBulk();
  const [confirming, setConfirming] = useState(false);
  const [bulkResult, setBulkResult] = useState<string | null>(null);
  const [bulkError, setBulkError] = useState<string | null>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);

  const open = items.filter((item) => (savedRows[item.productId] ?? item).status !== 'confirmed');
  // Rows with no AI draft are never approvable in bulk: they need a deliberate one-by-one review.
  const isUndrafted = (item: AllergenReviewRowDto) => (savedRows[item.productId] ?? item).status === 'unclassified';
  const drafted = open.filter((item) => !isUndrafted(item));
  const undraftedCount = open.length - drafted.length;
  const eligible = drafted.filter((item) => missingDetail(selectionOf(item)) === null);
  const skippedCount = drafted.length - eligible.length;

  // After a bulk approve on the pending filter the page may be past the end: step back to the last page.
  useEffect(() => {
    if (list.data && !list.isPlaceholderData && page > totalPages) update({ page: String(totalPages) });
    // `update` only rewrites the URL; the page numbers are what matter.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list.data, list.isPlaceholderData, page, totalPages]);

  const runBulk = () => {
    const skipped = skippedCount;
    setBulkError(null);
    setBulkResult(null);
    bulk.mutate(
      { data: { items: eligible.map((item) => ({ productId: item.productId, allergens: selectionOf(item) })) } },
      {
        onSuccess: (response) => {
          setConfirming(false);
          for (const row of response.items) saveRow(row);
          setBulkResult(
            [
              t('admin.allergens.bulk.approved', { count: response.items.length }),
              t('admin.allergens.bulk.skipped', { count: skipped }),
              t('admin.allergens.bulk.notFound', { count: response.notFound.length }),
              response.notDrafted.length > 0
                ? t('admin.allergens.bulk.notDrafted', { count: response.notDrafted.length })
                : '',
            ]
              .filter((part) => part !== '')
              .join(' '),
          );
          // On the pending filter the approved rows drop out, so the same page number shows the next batch.
          void queryClient.invalidateQueries({ queryKey: getListAllergenReviewQueryKey() });
        },
        onError: (failure) => {
          setConfirming(false);
          setBulkError(describeAdminError(t, failure));
        },
      },
    );
  };

  const approvePage = (cy: string) => (
    <Button
      variant="primary"
      size="md"
      loading={bulk.isPending}
      disabled={eligible.length === 0 || bulk.isPending}
      onClick={() => {
        setConfirming(true);
      }}
      data-cy={cy}
    >
      {t('admin.allergens.bulk.button', { count: eligible.length })}
    </Button>
  );

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-allergens-loading">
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
      <p className={styles.empty} data-cy="admin-allergens-empty">
        {t('admin.allergens.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <div className={localStyles.bulkBar} data-cy="admin-allergens-bulk-bar">
          {approvePage('admin-allergens-approve-page')}
        </div>
        {bulkResult === null ? null : (
          <p className={localStyles.bulkResult} role="status" data-cy="admin-allergens-bulk-result">
            {bulkResult}
          </p>
        )}
        {bulkError === null ? null : (
          <p className={userStyles.formError} role="alert" data-cy="admin-allergens-bulk-error">
            {bulkError}
          </p>
        )}
        <div className={localStyles.list} data-cy="admin-allergens-list">
          {items.map((item) => (
            <AllergenRow
              key={item.productId}
              item={item}
              selected={selectionOf(item)}
              saved={savedRows[item.productId] ?? null}
              onSelect={(next) => {
                setSelection(item.productId, next);
              }}
              onSaved={saveRow}
            />
          ))}
        </div>
        <div className={localStyles.bulkBar}>{approvePage('admin-allergens-approve-page-bottom')}</div>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={() => { /* the page shows every product */ }}
          data-cy="admin-allergens-pagination"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-allergens-page">
      <h1 className={styles.title} data-cy="admin-allergens-title">
        {t('admin.allergens.title')}
      </h1>
      <p className={styles.lead}>{t('admin.allergens.lead')}</p>
      <div className={styles.filters} role="search" data-cy="admin-allergens-filters">
        <Select
          label={t('admin.allergens.status.label')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.allergens.status.${value}`) }))}
          onChange={(event) => {
            update({ status: event.target.value === AllergenReviewStatusFilter.pending ? null : event.target.value });
          }}
          data-cy="admin-allergens-filter-status"
        />
        <Select
          label={t('admin.allergens.confidence.label')}
          value={confidence}
          options={CONFIDENCES.map((value) => ({ value, label: t(`admin.allergens.confidence.${value}`) }))}
          onChange={(event) => {
            update({ confidence: event.target.value === AllergenConfidenceFilter.any ? null : event.target.value });
          }}
          data-cy="admin-allergens-filter-confidence"
        />
        <Select
          label={t('admin.allergens.sort.label')}
          value={sort}
          options={SORTS.map((value) => ({ value, label: t(`admin.allergens.sort.${value}`) }))}
          onChange={(event) => {
            update({ sort: event.target.value === AllergenReviewSort.usage ? null : event.target.value });
          }}
          data-cy="admin-allergens-sort"
        />
        <Input
          label={t('admin.allergens.search')}
          type="search"
          value={searchText}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          data-cy="admin-allergens-search"
        />
      </div>
      <ResultCount text={list.data ? t('admin.allergens.count', { count: list.data.totalCount }) : ''} data-cy="admin-allergens-count" />
      {body}
      <Modal
        open={confirming}
        onClose={() => {
          setConfirming(false);
        }}
        title={t('admin.allergens.bulk.confirmTitle')}
        description={[
          t('admin.allergens.bulk.confirmBody', { count: eligible.length, skipped: skippedCount }),
          undraftedCount > 0 ? t('admin.allergens.bulk.confirmUndrafted', { count: undraftedCount }) : '',
        ]
          .filter((part) => part !== '')
          .join(' ')}
        initialFocusRef={cancelRef}
        data-cy="admin-allergens-bulk-dialog"
      >
        <div className={userStyles.formActions}>
          <Button
            ref={cancelRef}
            variant="ghost"
            onClick={() => {
              setConfirming(false);
            }}
            disabled={bulk.isPending}
            data-cy="admin-allergens-bulk-cancel"
          >
            {t('common.cancel')}
          </Button>
          <Button variant="primary" loading={bulk.isPending} onClick={runBulk} data-cy="admin-allergens-bulk-confirm">
            {t('admin.allergens.bulk.confirm', { count: eligible.length })}
          </Button>
        </div>
      </Modal>
    </div>
  );
}

interface AllergenRowProps {
  item: AllergenReviewRowDto;
  selected: string[];
  saved: AllergenReviewRowDto | null;
  onSelect: (next: string[]) => void;
  onSaved: (row: AllergenReviewRowDto) => void;
}

function AllergenRow({ item, selected, saved, onSelect, onSaved }: AllergenRowProps) {
  const { t } = useTranslation();
  const uiLang = useLanguage();
  const queryClient = useQueryClient();
  const confirm = useConfirmProductAllergens();
  const codes = useGetAllergenCodes({ query: { staleTime: Infinity } });
  const [error, setError] = useState<string | null>(null);
  const shown = saved ?? item;
  const missing = missingDetail(selected);
  const key = item.externalId ?? item.productId;

  const toggle = (code: string) => {
    onSelect(toggleAllergen(selected, code));
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (missing !== null) return;
    setError(null);
    confirm.mutate(
      { id: item.productId, data: { allergens: selected } },
      {
        onSuccess: (row) => {
          // Update in place; the pending list drops the row on its next load, so it does not jump under the admin.
          onSaved(row);
          void queryClient.invalidateQueries({ queryKey: getListAllergenReviewQueryKey(), refetchType: 'none' });
        },
        onError: (failure) => {
          const fieldErrors = isApiError(failure) ? failure.problem.errors?.allergens : undefined;
          setError(fieldErrors?.[0] ?? describeAdminError(t, failure));
        },
      },
    );
  };

  // Codes come from the server as plain strings; the cast only satisfies the typed key union (an unknown code shows its key).
  const chip = (code: string, group: string) => {
    const on = selected.includes(code);
    return (
      <button
        key={code}
        type="button"
        className={cx(localStyles.chip, on && localStyles.chipOn)}
        aria-pressed={on}
        onClick={() => {
          toggle(code);
        }}
        data-cy={`admin-allergens-chip-${code}`}
        data-group={group}
      >
        {t(`allergens.${group}.${code}` as 'allergens.codes.milk')}
      </button>
    );
  };

  const names = (['bg', 'en', 'fi'] as const).filter((code) => shown.names[code]);
  const sortedNames = [uiLang, ...names.filter((code) => code !== uiLang)].filter((code) => shown.names[code]);
  const approveLabel = selected.length === 0 ? t('admin.allergens.approveNone') : t('admin.allergens.approve');
  const confirmedTone = shown.status === 'confirmed' ? 'success' : shown.status === 'suggested' ? 'notice' : 'neutral';

  return (
    <form className={localStyles.card} onSubmit={submit} noValidate data-cy={`admin-allergens-row-${key}`} data-product-id={item.productId}>
      <div>
        <p className={localStyles.names} data-cy="admin-allergens-names">
          {sortedNames.map((code, index) => (
            <span key={code} className={index === 0 ? styles.rowTitle : localStyles.meta} lang={code}>
              {`${code.toUpperCase()} · ${shown.names[code] ?? ''}`}
            </span>
          ))}
        </p>
        <p className={localStyles.meta}>
          {item.externalId === null ? '' : `${item.externalId} · `}
          {t('admin.allergens.usage', { count: shown.usageCount })}
        </p>
      </div>
      <div className={localStyles.head}>
        <Tag tone={confirmedTone} data-cy="admin-allergens-status">
          {t(`admin.allergens.rowStatus.${shown.status}`)}
        </Tag>
        {shown.draftConfidence === null ? null : (
          <Tag tone={shown.draftConfidence === 'low' ? 'missing' : 'neutral'} data-cy="admin-allergens-confidence">
            {t('admin.allergens.draftConfidence', { level: t(`admin.allergens.confidence.${shown.draftConfidence}`) })}
          </Tag>
        )}
        {shown.reviewedAt === null ? null : (
          <span className={localStyles.meta} data-cy="admin-allergens-reviewed-at">
            {t('admin.allergens.reviewedAt', { date: new Date(shown.reviewedAt).toLocaleDateString(uiLang) })}
          </span>
        )}
      </div>
      {shown.draftReason ? (
        <p className={localStyles.meta} data-cy="admin-allergens-reason">
          {shown.draftReason}
        </p>
      ) : null}
      {codes.isError ? (
        <p className={userStyles.formError} role="alert">
          {describeAdminError(t, codes.error)}
        </p>
      ) : (
        <>
          <fieldset className={localStyles.chips}>
            <legend className={localStyles.meta}>{t('admin.allergens.categories')}</legend>
            {(codes.data?.categories ?? CATEGORY_CODES).map((code) => chip(code, 'codes'))}
          </fieldset>
          {selected.includes('gluten') ? (
            <fieldset className={cx(localStyles.chips, localStyles.sub)} data-cy="admin-allergens-cereals">
              <legend className={localStyles.meta}>{t('admin.allergens.cereals')}</legend>
              {(codes.data?.cereals ?? CEREAL_CODES).map((code) => chip(code, 'cereals'))}
            </fieldset>
          ) : null}
          {selected.includes('nuts') ? (
            <fieldset className={cx(localStyles.chips, localStyles.sub)} data-cy="admin-allergens-nuts">
              <legend className={localStyles.meta}>{t('admin.allergens.nutTypes')}</legend>
              {(codes.data?.nuts ?? NUT_CODES).map((code) => chip(code, 'nuts'))}
            </fieldset>
          ) : null}
        </>
      )}
      {selected.length === 0 ? (
        <p className={localStyles.meta} data-cy="admin-allergens-none">
          {t('admin.allergens.noneNote')}
        </p>
      ) : null}
      {missing === null ? null : (
        <p className={userStyles.formError} role="alert" data-cy="admin-allergens-detail-hint">
          {t(missing === 'gluten' ? 'admin.allergens.needCereal' : 'admin.allergens.needNut')}
        </p>
      )}
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-allergens-error">
          {error}
        </p>
      ) : null}
      <div className={localStyles.actions}>
        <Button type="submit" variant="primary" size="md" loading={confirm.isPending} disabled={missing !== null} data-cy="admin-allergens-approve">
          {approveLabel}
        </Button>
      </div>
    </form>
  );
}
