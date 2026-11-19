import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useGetReviewQueue } from '../../api/generated/endpoints/admin/admin';
import type { ApprovalFilterDto } from '../../api/generated/model/approvalFilterDto';
import { ClassificationStatus } from '../../api/generated/model/classificationStatus';
import { Course } from '../../api/generated/model/course';
import { Language } from '../../api/generated/model/language';
import type { GetReviewQueueParams } from '../../api/generated/model/getReviewQueueParams';
import type { ReviewQueueItemDto } from '../../api/generated/model/reviewQueueItemDto';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { parseCookingTime, timeBounds } from '../../lib/cookingTime';
import { cuisineName } from '../../lib/cuisine';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { CookingTimeFilter } from '../../ui/CookingTimeFilter/CookingTimeFilter';
import { Input } from '../../ui/Input/Input';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tabs } from '../../ui/Tabs/Tabs';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './Admin.module.css';
import { AdminPager, ResultCount, SortSelect } from './AdminListControls';
import { sortedBy, useListTop } from './adminListHelpers';
import { BulkApprovePanel } from './BulkApprovePanel';
import { SubmissionsTab } from './SubmissionsTab';

const PAGE_SIZE = 25;
const ANY = '';

type StatusTab = 'draft' | 'reviewed' | 'submissions';
type ReviewLangFilter = Language | 'all';

const COURSES = Object.values(Course);
const CLASSIFICATIONS = Object.values(ClassificationStatus);

const QUEUE_SORTS = ['default', 'titleAsc', 'titleDesc', 'course', 'cuisine', 'updated'] as const;
type QueueSort = (typeof QUEUE_SORTS)[number];

function queueComparator(sort: QueueSort, collator: Intl.Collator): ((a: ReviewQueueItemDto, b: ReviewQueueItemDto) => number) | null {
  switch (sort) {
    case 'titleAsc':
      return (a, b) => collator.compare(a.sourceTitle, b.sourceTitle);
    case 'titleDesc':
      return (a, b) => collator.compare(b.sourceTitle, a.sourceTitle);
    case 'course':
      return (a, b) => collator.compare(a.course ?? '', b.course ?? '');
    case 'cuisine':
      return (a, b) => collator.compare(a.cuisine ?? '', b.cuisine ?? '');
    case 'updated':
      return (a, b) => b.updatedAt.localeCompare(a.updatedAt);
    case 'default':
      return null;
  }
}

function parseStatus(value: string | null): StatusTab {
  if (value === 'reviewed') return 'reviewed';
  return value === 'submissions' ? 'submissions' : 'draft';
}

function parseReviewLang(value: string | null): ReviewLangFilter {
  if (value === 'fi') return Language.fi;
  if (value === 'bg') return Language.bg;
  if (value === 'all') return 'all';
  return Language.en;
}

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

const statusTone: Record<string, TagTone> = {
  draft: 'missing',
  reviewed: 'success',
  machine: 'notice',
  source: 'neutral',
};

/** Review queue: status tabs with counts, filters, a selectable list and bulk approval. */
export function ReviewQueuePage() {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const [searchParams, setSearchParams] = useSearchParams();
  const listTop = useListTop();

  const status = parseStatus(searchParams.get('status'));
  const reviewLang = parseReviewLang(searchParams.get('lang'));
  const course = oneOf(COURSES, searchParams.get('course'));
  const classification = oneOf(CLASSIFICATIONS, searchParams.get('classification'));
  const cuisine = searchParams.get('cuisine')?.trim().toLowerCase() ?? '';
  const search = searchParams.get('q')?.trim() ?? '';
  const time = parseCookingTime(searchParams.get('time'));
  const bounds = timeBounds(time);
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const sort = QUEUE_SORTS.find((candidate) => candidate === searchParams.get('sort')) ?? 'default';

  // Text fields keep their own state so typing does not hit the API per key.
  const [cuisineText, setCuisineText] = useState(cuisine);
  const [searchText, setSearchText] = useState(search);
  const debouncedCuisine = useDebouncedValue(cuisineText, 300);
  const debouncedSearch = useDebouncedValue(searchText, 300);

  const update = (changes: Record<string, string | null>, resetPage = true) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (resetPage && !('page' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
  };

  useEffect(() => {
    const trimmedCuisine = debouncedCuisine.trim().toLowerCase();
    const trimmedSearch = debouncedSearch.trim();
    if (trimmedCuisine === cuisine && trimmedSearch === search) return;
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (trimmedCuisine) next.set('cuisine', trimmedCuisine);
        else next.delete('cuisine');
        if (trimmedSearch) next.set('q', trimmedSearch);
        else next.delete('q');
        next.delete('page');
        return next;
      },
      { replace: true },
    );
    // Only the debounced text should trigger this; the URL values are what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedCuisine, debouncedSearch]);

  const inSubmissions = status === 'submissions';
  // The "User recipes" tab has its own list; the queue request then only supplies the tab counts.
  const params: GetReviewQueueParams = inSubmissions
    ? { page: 1, pageSize: 1, status: 'draft' }
    : {
        page,
        pageSize: PAGE_SIZE,
        status,
        ...(reviewLang === 'all' ? {} : { reviewLang }),
        ...(course ? { course } : {}),
        ...(classification ? { classification } : {}),
        ...(cuisine ? { cuisine } : {}),
        ...(search ? { search } : {}),
        ...bounds,
      };
  const queue = useGetReviewQueue(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });

  // The selection is for these rows: a new filter or page drops it, a change of the (local) sort order does not.
  const keyParams = new URLSearchParams(searchParams);
  keyParams.delete('sort');
  const filterKey = keyParams.toString();
  const [selection, setSelection] = useState<{ key: string; ids: ReadonlySet<string> }>({
    key: filterKey,
    ids: new Set(),
  });
  const selectedIds = selection.key === filterKey ? selection.ids : new Set<string>();
  const items = queue.data?.items ?? [];
  const selectedItems = items.filter((item) => selectedIds.has(item.recipeId));
  const allOnPage = items.length > 0 && selectedItems.length === items.length;

  const toggle = (id: string) => {
    const next = new Set(selectedIds);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    setSelection({ key: filterKey, ids: next });
  };
  const toggleAll = () => {
    setSelection({ key: filterKey, ids: allOnPage ? new Set() : new Set(items.map((item) => item.recipeId)) });
  };

  const filter: ApprovalFilterDto = {
    course: course ?? null,
    cuisine: cuisine || null,
    classification: classification ?? null,
    search: search || null,
    minMinutes: bounds.minMinutes ?? null,
    maxMinutes: bounds.maxMinutes ?? null,
  };

  const totalPages = queue.data ? Math.max(1, Math.ceil(queue.data.totalCount / queue.data.pageSize)) : 1;
  const counts = queue.data?.counts;

  const courseOptions = [
    { value: ANY, label: t('admin.queue.anyCourse') },
    ...COURSES.map((value) => ({ value, label: t(`course.${value}`) })),
  ];
  const classificationOptions = [
    { value: ANY, label: t('admin.queue.anyClassification') },
    ...CLASSIFICATIONS.map((value) => ({ value, label: t(`admin.classification.${value}`) })),
  ];
  const langOptions = [
    { value: Language.bg, label: t('language.bg') },
    { value: Language.en, label: t('language.en') },
    { value: Language.fi, label: t('language.fi') },
    { value: 'all', label: t('admin.queue.bothLanguages') },
  ];

  // Select all and the bulk actions sit together above the list. The panel stays mounted when the list empties (all approved), so its Undo banner survives.
  const toolbar = inSubmissions ? null : (
    <div className={styles.bulkBar} data-cy="admin-queue-toolbar">
      {items.length > 0 ? (
        <label className={styles.selectAll}>
          <input type="checkbox" checked={allOnPage} onChange={toggleAll} data-cy="admin-queue-select-all" />
          <span>{t('admin.queue.selectAll')}</span>
        </label>
      ) : null}
      <BulkApprovePanel selected={selectedItems} reviewLang={reviewLang} filter={filter} />
    </div>
  );

  let list: ReactNode = null;
  if (inSubmissions) {
    list = null;
  } else if (queue.isPending) {
    list = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-queue-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (queue.isError) {
    list = (
      <QueryErrorView
        error={queue.error}
        onRetry={() => {
          void queue.refetch();
        }}
      />
    );
  } else if (items.length === 0) {
    list = (
      <p className={styles.empty} data-cy="admin-queue-empty">
        {t('admin.queue.empty')}
      </p>
    );
  } else {
    list = (
      <>
        <ul className={styles.rows} data-cy="admin-queue-list" aria-busy={queue.isPlaceholderData}>
          {sortedBy(items, queueComparator(sort, new Intl.Collator(lang))).map((item) => (
            <QueueRow
              key={item.recipeId}
              item={item}
              lang={lang}
              checked={selectedIds.has(item.recipeId)}
              onToggle={toggle}
              cuisineLabel={item.cuisine ? cuisineName(i18n, t, item.cuisine) : null}
            />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) }, false);
          }}
          onPaged={listTop.focusTop}
          data-cy="admin-queue"
        />
      </>
    );
  }

  // Until the counts are known the label has no number (never a misleading "(0)"); the tab is marked as loading.
  const tabLabel = (tab: StatusTab) =>
    counts ? t(`admin.queue.tab.${tab}`, { count: counts[tab] }) : t(`admin.queue.tab.${tab}Plain`);
  const countsLoading = !counts && !queue.isError;

  return (
    <div className={styles.page} data-cy="admin-queue">
      <h1 className={styles.title} data-cy="admin-queue-title">
        {t('admin.queue.title')}
      </h1>
      <p className={styles.lead}>{t('admin.queue.lead')}</p>

      {inSubmissions ? null : (
        <div className={styles.filters} role="search" data-cy="admin-queue-filters">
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
            data-cy="admin-queue-filter-search"
          />
          <Select
            label={t('admin.queue.reviewLang')}
            value={reviewLang}
            options={langOptions}
            onChange={(event) => {
              update({ lang: event.target.value });
            }}
            data-cy="admin-queue-filter-lang"
          />
          <Select
            label={t('admin.queue.course')}
            value={course ?? ANY}
            options={courseOptions}
            onChange={(event) => {
              update({ course: event.target.value });
            }}
            data-cy="admin-queue-filter-course"
          />
          <Select
            label={t('admin.queue.classification')}
            value={classification ?? ANY}
            options={classificationOptions}
            onChange={(event) => {
              update({ classification: event.target.value });
            }}
            data-cy="admin-queue-filter-classification"
          />
          <CookingTimeFilter
            variant="select"
            value={time}
            onChange={(next) => {
              update({ time: next === 'any' ? null : next });
            }}
            data-cy="admin-queue-filter-time"
          />
          <Input
            label={t('admin.queue.cuisine')}
            value={cuisineText}
            onChange={(event) => {
              setCuisineText(event.target.value);
            }}
            autoComplete="off"
            data-cy="admin-queue-filter-cuisine"
          />
          <SortSelect<QueueSort>
            value={sort}
            options={QUEUE_SORTS.map((value) => ({ value, label: t(`admin.sort.${value}`) }))}
            onChange={(next) => {
              // Sorting is local to the page: keep the page number.
              update({ sort: next === 'default' ? null : next }, false);
            }}
            data-cy="admin-queue-sort"
          />
        </div>
      )}

      <ResultCount
        innerRef={listTop.ref}
        text={
          counts && !inSubmissions
            ? t('admin.queue.counts', { draft: counts.draft, reviewed: counts.reviewed, total: queue.data?.totalCount ?? 0 })
            : ''
        }
        data-cy="admin-queue-counts"
      />

      <Tabs<StatusTab>
        label={t('admin.queue.statusTabs')}
        value={status}
        onChange={(next) => {
          update({ status: next });
        }}
        items={[
          { id: 'draft', label: tabLabel('draft'), loading: countsLoading, content: status === 'draft' ? (
              <>
                {toolbar}
                {list}
              </>
            ) : null },
          {
            id: 'reviewed',
            label: tabLabel('reviewed'),
            loading: countsLoading,
            content:
              status === 'reviewed' ? (
                <>
                  {toolbar}
                  {list}
                </>
              ) : null,
          },
          {
            id: 'submissions',
            label: tabLabel('submissions'),
            loading: countsLoading,
            content: inSubmissions ? (
              <SubmissionsTab
                page={page}
                onPageChange={(next) => {
                  update({ page: String(next) }, false);
                }}
              />
            ) : null,
          },
        ]}
        data-cy="admin-queue-status"
        tabDataCy="admin-queue-tab"
      />



    </div>
  );
}

interface QueueRowProps {
  item: ReviewQueueItemDto;
  lang: ReturnType<typeof useLanguage>;
  checked: boolean;
  onToggle: (id: string) => void;
  cuisineLabel: string | null;
}

function QueueRow({ item, lang, checked, onToggle, cuisineLabel }: QueueRowProps) {
  const { t } = useTranslation();
  return (
    <li className={styles.row} data-cy="admin-queue-row">
      <input
        type="checkbox"
        className={styles.rowCheck}
        checked={checked}
        onChange={() => {
          onToggle(item.recipeId);
        }}
        aria-label={t('admin.queue.selectRecipe', { title: item.sourceTitle })}
        data-cy="admin-queue-row-select"
      />
      <div className={styles.rowMain}>
        <Link to={paths.adminRecipe(lang, item.recipeId)} className={styles.rowTitle} data-cy="admin-queue-row-open">
          {item.sourceTitle}
        </Link>
        <p className={styles.rowMeta}>
          {item.course ? t(`course.${item.course}`) : t('admin.queue.noCourse')}
          {' · '}
          {cuisineLabel ?? t('admin.queue.noCuisine')}
          {' · '}
          {t(`admin.classification.${item.classification}`)}
        </p>
      </div>
      <div className={styles.rowTags}>
        <Tag tone="neutral" data-cy="admin-queue-row-source-lang">
          {t('admin.queue.sourceBadge', { lang: item.sourceLang.toUpperCase() })}
        </Tag>
        {item.translations.map((translation) => (
          <Tag
            key={translation.lang}
            tone={statusTone[translation.status] ?? 'neutral'}
            data-cy={`admin-queue-row-status-${translation.lang}`}
          >
            {t(`admin.queue.rowStatus`, {
              lang: translation.lang.toUpperCase(),
              status: t(`admin.status.${translation.status}`),
            })}
          </Tag>
        ))}
      </div>
    </li>
  );
}
