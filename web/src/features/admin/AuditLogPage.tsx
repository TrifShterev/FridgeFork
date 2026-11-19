import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useListAuditLog } from '../../api/generated/endpoints/admin/admin';
import type { AdminAuditEntryDto } from '../../api/generated/model/adminAuditEntryDto';
import type { ListAuditLogParams } from '../../api/generated/model/listAuditLogParams';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { parseIsoDate, toIsoDate } from '../../lib/dates';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { DateInput } from '../../ui/DateInput/DateInput';
import { formatDateTime } from '../../ui/format';
import { Input } from '../../ui/Input/Input';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { AdminPager, ResultCount } from './AdminListControls';
import { useListTop } from './adminListHelpers';
import styles from './Admin.module.css';
import auditStyles from './AdminAudit.module.css';

const PAGE_SIZE = 25;
/** How many characters of the details show before the row is opened. */
const DETAILS_PREVIEW = 48;

/** The start of a local calendar day (`yyyy-MM-dd`) as an ISO date-time, or undefined for an empty or unparsable value. */
function dayStartIso(day: string): string | undefined {
  const date = parseIsoDate(day);
  return date === null ? undefined : date.toISOString();
}

/** The start of the day AFTER `day`: the API's `to` is exclusive, while the field means "up to and including this day". */
function nextDayStartIso(day: string): string | undefined {
  const date = parseIsoDate(day);
  if (date === null) return undefined;
  date.setDate(date.getDate() + 1);
  return date.toISOString();
}

/** Admin → Audit log: who did what, newest first. Filters sit in the address; every value is shown as plain text. */
export function AuditLogPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();

  const actor = searchParams.get('actor')?.trim() ?? '';
  const action = searchParams.get('action')?.trim() ?? '';
  const targetType = searchParams.get('type')?.trim() ?? '';
  const targetId = searchParams.get('target')?.trim() ?? '';
  const from = searchParams.get('from') ?? '';
  const to = searchParams.get('to') ?? '';
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

  // The text fields keep their own state so typing does not hit the API per key.
  const [actorText, setActorText] = useState(actor);
  const [actionText, setActionText] = useState(action);
  const [typeText, setTypeText] = useState(targetType);
  const [targetText, setTargetText] = useState(targetId);
  const debouncedActor = useDebouncedValue(actorText, 300);
  const debouncedAction = useDebouncedValue(actionText, 300);
  const debouncedType = useDebouncedValue(typeText, 300);
  const debouncedTarget = useDebouncedValue(targetText, 300);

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
    const wanted = {
      actor: debouncedActor.trim(),
      action: debouncedAction.trim(),
      type: debouncedType.trim(),
      target: debouncedTarget.trim(),
    };
    if (wanted.actor === actor && wanted.action === action && wanted.type === targetType && wanted.target === targetId) return;
    update(wanted);
    // Only the debounced text should trigger this; the URL values are what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedActor, debouncedAction, debouncedType, debouncedTarget]);

  const fromIso = from ? dayStartIso(from) : undefined;
  // "To" is the last day to include; the API's `to` is exclusive.
  const toIso = to ? nextDayStartIso(to) : undefined;
  const rangeInvalid = from !== '' && to !== '' && to < from;

  const params: ListAuditLogParams = {
    page,
    pageSize: PAGE_SIZE,
    ...(actor ? { actorEmail: actor } : {}),
    ...(action ? { action } : {}),
    ...(targetType ? { targetType } : {}),
    ...(targetId ? { targetId } : {}),
    ...(fromIso ? { from: fromIso } : {}),
    ...(toIso ? { to: toIso } : {}),
  };
  const list = useListAuditLog(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000, enabled: !rangeInvalid } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;
  const today = toIsoDate(new Date());

  let body: ReactNode;
  if (rangeInvalid) {
    body = null;
  } else if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-audit-loading">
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
      <p className={styles.empty} data-cy="admin-audit-empty">
        {t('admin.audit.empty')}
      </p>
    );
  } else {
    body = (
      <>
        {/* Wide table: it scrolls sideways on a phone (and is reachable by keyboard) instead of squeezing its columns. */}
        <div className={auditStyles.scroll} tabIndex={0} role="region" aria-label={t('admin.audit.tableLabel')} aria-busy={list.isPlaceholderData}>
          <table className={auditStyles.table} data-cy="admin-audit-table">
            <thead>
              <tr>
                <th scope="col">{t('admin.audit.when')}</th>
                <th scope="col">{t('admin.audit.actor')}</th>
                <th scope="col">{t('admin.audit.action')}</th>
                <th scope="col">{t('admin.audit.target')}</th>
                <th scope="col">{t('admin.audit.ip')}</th>
                <th scope="col">{t('admin.audit.details')}</th>
              </tr>
            </thead>
            <tbody>
              {list.data.items.map((entry) => (
                <AuditRow key={entry.id} entry={entry} lang={lang} />
              ))}
            </tbody>
          </table>
        </div>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={listTop.focusTop}
          data-cy="admin-audit"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-audit">
      <h1 className={styles.title} data-cy="admin-audit-title">
        {t('admin.audit.title')}
      </h1>
      <p className={styles.lead}>{t('admin.audit.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-audit-filters">
        <Input
          label={t('admin.audit.filterActor')}
          type="search"
          value={actorText}
          onChange={(event) => {
            setActorText(event.target.value);
          }}
          autoComplete="off"
          maxLength={256}
          data-cy="admin-audit-filter-actor"
        />
        <Input
          label={t('admin.audit.filterAction')}
          hint={t('admin.audit.filterActionHint')}
          value={actionText}
          onChange={(event) => {
            setActionText(event.target.value);
          }}
          autoComplete="off"
          maxLength={64}
          data-cy="admin-audit-filter-action"
        />
        <Input
          label={t('admin.audit.filterTargetType')}
          value={typeText}
          onChange={(event) => {
            setTypeText(event.target.value);
          }}
          autoComplete="off"
          maxLength={64}
          data-cy="admin-audit-filter-target-type"
        />
        <Input
          label={t('admin.audit.filterTargetId')}
          value={targetText}
          onChange={(event) => {
            setTargetText(event.target.value);
          }}
          autoComplete="off"
          maxLength={64}
          data-cy="admin-audit-filter-target-id"
        />
        <DateInput
          label={t('admin.audit.filterFrom')}
          value={from}
          max={today}
          onValueChange={(value) => {
            update({ from: value });
          }}
          data-cy="admin-audit-filter-from"
        />
        <DateInput
          label={t('admin.audit.filterTo')}
          value={to}
          max={today}
          {...(rangeInvalid ? { error: t('admin.audit.rangeInvalid') } : {})}
          onValueChange={(value) => {
            update({ to: value });
          }}
          data-cy="admin-audit-filter-to"
        />
      </div>

      <ResultCount
        innerRef={listTop.ref}
        text={list.data && !rangeInvalid ? t('admin.audit.count', { count: list.data.totalCount }) : ''}
        data-cy="admin-audit-count"
      />

      {body}
    </div>
  );
}

function AuditRow({ entry, lang }: { entry: AdminAuditEntryDto; lang: string }) {
  const { t } = useTranslation();
  const details = entry.details;
  return (
    <tr data-cy="admin-audit-row">
      <td className={auditStyles.nowrap} data-cy="admin-audit-row-when">
        {formatDateTime(lang, entry.at)}
      </td>
      <td data-cy="admin-audit-row-actor">{entry.actorEmail ?? entry.actorDisplayName ?? t('admin.audit.anonymous')}</td>
      <td data-cy="admin-audit-row-action">
        <code>{entry.action}</code>
      </td>
      <td data-cy="admin-audit-row-target">{entry.targetType === null && entry.targetId === null ? '' : `${entry.targetType ?? ''} ${entry.targetId ?? ''}`.trim()}</td>
      <td className={auditStyles.nowrap} data-cy="admin-audit-row-ip">
        {entry.ip ?? ''}
      </td>
      <td>
        {details === null ? null : (
          // Plain text: the details are JSON as stored, shown in a <pre> (never as HTML).
          <details className={auditStyles.details} data-cy="admin-audit-row-details">
            <summary>
              {details.length > DETAILS_PREVIEW ? `${details.slice(0, DETAILS_PREVIEW)}…` : details}
              <VisuallyHidden> {t('admin.audit.showDetails')}</VisuallyHidden>
            </summary>
            <pre className={auditStyles.pre}>{details}</pre>
          </details>
        )}
      </td>
    </tr>
  );
}
