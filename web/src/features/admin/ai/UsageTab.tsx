import { keepPreviousData } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useGetAiUsage, useListAiFeatures, useListAiModels, useListAiUsageErrors } from '../../../api/generated/endpoints/admin/admin';
import type { AiUsageReportDto } from '../../../api/generated/model/aiUsageReportDto';
import type { AiUsageRowDto } from '../../../api/generated/model/aiUsageRowDto';
import { AiUsageGroupBy } from '../../../api/generated/model/aiUsageGroupBy';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { DateInput } from '../../../ui/DateInput/DateInput';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import styles from './Ai.module.css';
import { describeAiError, featureName, useAiFormat, type AiFormat } from './aiShared';

const MAX_DAYS = 400;
const DAY_MS = 86_400_000;

function utcToday(): string {
  return new Date().toISOString().slice(0, 10);
}

function utcDaysAgo(days: number): string {
  return new Date(Date.now() - days * DAY_MS).toISOString().slice(0, 10);
}

function spanDays(from: string, to: string): number {
  return Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / DAY_MS) + 1;
}

/** Usage and cost: filters, totals, a cost-per-day chart, the grouped table and the latest errors. */
export function UsageTab() {
  const { t } = useTranslation();
  const format = useAiFormat();
  const [from, setFrom] = useState(() => utcDaysAgo(29));
  const [to, setTo] = useState(utcToday);
  const [feature, setFeature] = useState('');
  const [model, setModel] = useState('');
  const [groupBy, setGroupBy] = useState<AiUsageGroupBy>(AiUsageGroupBy.day);
  const features = useListAiFeatures({ query: { staleTime: 60_000 } });
  const models = useListAiModels({ query: { staleTime: 60_000 } });

  const rangeError =
    from === '' || to === ''
      ? t('admin.ai.usage.rangeRequired')
      : to < from
        ? t('admin.ai.usage.rangeInvalid')
        : spanDays(from, to) > MAX_DAYS
          ? t('admin.ai.usage.rangeTooLong', { days: MAX_DAYS })
          : null;
  const filter = { from, to, ...(feature ? { feature } : {}), ...(model ? { model } : {}) };
  const enabled = rangeError === null;
  const grouped = useGetAiUsage({ ...filter, groupBy }, { query: { enabled, placeholderData: keepPreviousData, staleTime: 30_000 } });
  const daily = useGetAiUsage({ ...filter, groupBy: AiUsageGroupBy.day }, { query: { enabled, placeholderData: keepPreviousData, staleTime: 30_000 } });
  const errors = useListAiUsageErrors({ ...filter, take: 50 }, { query: { enabled, placeholderData: keepPreviousData, staleTime: 30_000 } });

  const today = utcToday();
  let body: ReactNode = null;
  if (enabled) {
    if (grouped.isPending || daily.isPending) {
      body = (
        <SkeletonGroup label={t('common.loading')} className={styles.stack} data-cy="admin-ai-usage-loading">
          <Skeleton shape="block" />
          <Skeleton shape="block" />
        </SkeletonGroup>
      );
    } else if (grouped.isError) {
      body = (
        <QueryErrorView
          error={grouped.error}
          onRetry={() => {
            void grouped.refetch();
          }}
        />
      );
    } else {
      body = (
        <>
          <Totals totals={grouped.data.totals} format={format} />
          {daily.data ? <CostChart report={daily.data} format={format} /> : null}
          <GroupTable report={grouped.data} format={format} />
        </>
      );
    }
  }

  return (
    <div className={styles.stack} data-cy="admin-ai-usage">
      <div className={styles.toolbar} role="search" data-cy="admin-ai-usage-filters">
        <DateInput
          label={t('admin.ai.usage.from')}
          value={from}
          max={today}
          onValueChange={setFrom}
          data-cy="admin-ai-usage-from"
        />
        <DateInput
          label={t('admin.ai.usage.to')}
          value={to}
          max={today}
          {...(rangeError ? { error: rangeError } : {})}
          onValueChange={setTo}
          data-cy="admin-ai-usage-to"
        />
        <Select
          label={t('admin.ai.usage.feature')}
          value={feature}
          options={[
            { value: '', label: t('admin.ai.usage.allFeatures') },
            ...(features.data?.items ?? []).map((item) => ({ value: item.key, label: featureName(t, item.key) })),
          ]}
          onChange={(event) => {
            setFeature(event.target.value);
          }}
          data-cy="admin-ai-usage-feature"
        />
        <Select
          label={t('admin.ai.usage.model')}
          value={model}
          options={[
            { value: '', label: t('admin.ai.usage.allModels') },
            ...(models.data?.items ?? []).map((item) => ({ value: item.slug, label: item.slug })),
          ]}
          onChange={(event) => {
            setModel(event.target.value);
          }}
          data-cy="admin-ai-usage-model"
        />
        <Select
          label={t('admin.ai.usage.groupBy')}
          value={groupBy}
          options={[
            { value: AiUsageGroupBy.day, label: t('admin.ai.usage.byDay') },
            { value: AiUsageGroupBy.feature, label: t('admin.ai.usage.byFeature') },
            { value: AiUsageGroupBy.model, label: t('admin.ai.usage.byModel') },
          ]}
          onChange={(event) => {
            setGroupBy(
              event.target.value === AiUsageGroupBy.feature ? AiUsageGroupBy.feature : event.target.value === AiUsageGroupBy.model ? AiUsageGroupBy.model : AiUsageGroupBy.day,
            );
          }}
          data-cy="admin-ai-usage-group-by"
        />
      </div>

      {body}

      {enabled ? (
        <section className={styles.section} aria-labelledby="admin-ai-usage-errors-title" data-cy="admin-ai-usage-errors">
          <h3 id="admin-ai-usage-errors-title" className={styles.sectionTitle}>
            {t('admin.ai.usage.errorsTitle')}
          </h3>
          {errors.isPending ? (
            <Skeleton shape="block" />
          ) : errors.isError ? (
            <p role="alert">{describeAiError(t, errors.error)}</p>
          ) : errors.data.items.length === 0 ? (
            <p className={styles.empty} data-cy="admin-ai-usage-errors-empty">
              {t('admin.ai.usage.errorsEmpty')}
            </p>
          ) : (
            <div className={styles.scroll} tabIndex={0} role="region" aria-label={t('admin.ai.usage.errorsTitle')}>
              <table className={styles.table} data-cy="admin-ai-usage-errors-table">
                <thead>
                  <tr>
                    <th scope="col">{t('admin.ai.usage.when')}</th>
                    <th scope="col">{t('admin.ai.usage.feature')}</th>
                    <th scope="col">{t('admin.ai.usage.tier')}</th>
                    <th scope="col">{t('admin.ai.usage.model')}</th>
                    <th scope="col">{t('admin.ai.usage.outcome')}</th>
                    <th scope="col" className={styles.num}>
                      {t('admin.ai.usage.httpStatus')}
                    </th>
                    <th scope="col" className={styles.num}>
                      {t('admin.ai.usage.latency')}
                    </th>
                    <th scope="col">{t('admin.ai.usage.source')}</th>
                  </tr>
                </thead>
                <tbody>
                  {errors.data.items.map((entry, index) => (
                    <tr key={`${entry.createdAt}-${entry.featureKey}-${String(index)}`} data-cy="admin-ai-usage-error-row">
                      <td className={styles.nowrap}>{format.dateTime(entry.createdAt)}</td>
                      <td>{featureName(t, entry.featureKey)}</td>
                      <td>{entry.tier}</td>
                      <td className={styles.slug}>{entry.requestedModel}</td>
                      <td>{entry.outcome}</td>
                      <td className={styles.num}>{entry.httpStatus ?? '–'}</td>
                      <td className={styles.num}>{format.duration(entry.latencyMs)}</td>
                      <td>{entry.source}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      ) : null}
    </div>
  );
}

function Totals({ totals, format }: { totals: AiUsageRowDto; format: AiFormat }) {
  const { t } = useTranslation();
  const tiles: { id: string; label: string; value: string }[] = [
    { id: 'calls', label: t('admin.ai.usage.calls'), value: format.int(totals.calls) },
    { id: 'items', label: t('admin.ai.usage.items'), value: format.int(totals.items) },
    { id: 'tokens-in', label: t('admin.ai.usage.tokensIn'), value: format.compact(totals.promptTokens) },
    { id: 'tokens-out', label: t('admin.ai.usage.tokensOut'), value: format.compact(totals.completionTokens) },
    { id: 'cost', label: t('admin.ai.usage.cost'), value: format.money(totals.costUsd) },
    { id: 'error-rate', label: t('admin.ai.usage.errorRate'), value: format.percent(totals.errorRate) },
    { id: 'fallback-rate', label: t('admin.ai.usage.fallbackRate'), value: format.percent(totals.fallbackRate) },
    { id: 'p95', label: t('admin.ai.usage.p95'), value: format.duration(totals.p95LatencyMs) },
  ];
  return (
    <div className={styles.stats} data-cy="admin-ai-usage-totals">
      {tiles.map((tile) => (
        <div key={tile.id} className={styles.stat} data-cy={`admin-ai-usage-tile-${tile.id}`}>
          <span className={styles.statLabel}>{tile.label}</span>
          <span className={styles.statValue}>{tile.value}</span>
        </div>
      ))}
    </div>
  );
}

function barStep(cost: number, max: number): number {
  if (max <= 0 || cost <= 0) return 0;
  return Math.max(1, Math.round((cost / max) * 20));
}

function CostChart({ report, format }: { report: AiUsageReportDto; format: AiFormat }) {
  const { t } = useTranslation();
  const max = report.rows.reduce((highest, row) => Math.max(highest, row.costUsd), 0);
  if (report.rows.length === 0) return null;
  const first = report.rows[0];
  const last = report.rows[report.rows.length - 1];
  return (
    <section className={styles.section} aria-labelledby="admin-ai-usage-chart-title" data-cy="admin-ai-usage-chart">
      <h3 id="admin-ai-usage-chart-title" className={styles.sectionTitle}>
        {t('admin.ai.usage.chartTitle')}
      </h3>
      {/* Bars are decorative: the grouped table below has every number. Heights are 5% steps from a CSS class. */}
      <div className={styles.chart} role="img" aria-label={t('admin.ai.usage.chartLabel', { max: format.money(max) })}>
        {report.rows.map((row) => (
          <div key={row.key} className={styles.barCell} title={`${format.day(row.key)}: ${format.money(row.costUsd)}`} data-cy="admin-ai-usage-bar">
            <div className={`${styles.bar} ${styles[`h${String(barStep(row.costUsd, max))}`] ?? ''}`} />
          </div>
        ))}
      </div>
      <div className={styles.chartAxis}>
        <span>{first ? format.dayShort(first.key) : ''}</span>
        <span>{last ? format.dayShort(last.key) : ''}</span>
      </div>
    </section>
  );
}

function GroupTable({ report, format }: { report: AiUsageReportDto; format: AiFormat }) {
  const { t } = useTranslation();
  const label = (row: AiUsageRowDto): string =>
    report.groupBy === AiUsageGroupBy.day ? format.day(row.key) : report.groupBy === AiUsageGroupBy.feature ? featureName(t, row.key) : row.key;
  const groupTitle =
    report.groupBy === AiUsageGroupBy.day ? t('admin.ai.usage.byDay') : report.groupBy === AiUsageGroupBy.feature ? t('admin.ai.usage.byFeature') : t('admin.ai.usage.byModel');

  if (report.rows.length === 0) {
    return (
      <p className={styles.empty} data-cy="admin-ai-usage-empty">
        {t('admin.ai.usage.empty')}
      </p>
    );
  }
  return (
    <div className={styles.scroll} tabIndex={0} role="region" aria-label={groupTitle}>
      <table className={styles.table} data-cy="admin-ai-usage-table">
        <thead>
          <tr>
            <th scope="col">{groupTitle}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.calls')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.items')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.tokensIn')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.tokensOut')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.cost')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.errorRate')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.fallbackRate')}</th>
            <th scope="col" className={styles.num}>{t('admin.ai.usage.p95')}</th>
          </tr>
        </thead>
        <tbody>
          {report.rows.map((row) => (
            <tr key={row.key} data-cy="admin-ai-usage-row">
              <th scope="row" className={report.groupBy === AiUsageGroupBy.model ? styles.slug : undefined}>
                {label(row)}
              </th>
              <td className={styles.num}>{format.int(row.calls)}</td>
              <td className={styles.num}>{format.int(row.items)}</td>
              <td className={styles.num}>{format.int(row.promptTokens)}</td>
              <td className={styles.num}>{format.int(row.completionTokens)}</td>
              <td className={styles.num}>{format.money(row.costUsd)}</td>
              <td className={styles.num}>{format.percent(row.errorRate)}</td>
              <td className={styles.num}>{format.percent(row.fallbackRate)}</td>
              <td className={styles.num}>{format.duration(row.p95LatencyMs)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
