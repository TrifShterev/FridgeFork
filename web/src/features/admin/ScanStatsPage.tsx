import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useGetFridgeScanStats } from '../../api/generated/endpoints/admin/admin';
import type { FridgeScanDayStatsDto } from '../../api/generated/model/fridgeScanDayStatsDto';
import type { FridgeScanStatsResponse } from '../../api/generated/model/fridgeScanStatsResponse';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import adminStyles from './Admin.module.css';
import styles from './ScanStats.module.css';

const DAY_OPTIONS = ['7', '14', '30', '90'] as const;
const TOP_OPTIONS = ['10', '25', '50'] as const;

/** Sums over the window, with the rates weighted by the counts they are rates of. */
function totals(days: readonly FridgeScanDayStatsDto[]) {
  let scans = 0;
  let failed = 0;
  let fromFallback = 0;
  let confirmed = 0;
  let costUsd = 0;
  let acceptedWeighted = 0;
  for (const day of days) {
    scans += day.scans;
    failed += day.failed;
    fromFallback += day.fromFallback;
    confirmed += day.confirmed;
    costUsd += day.costUsd;
    acceptedWeighted += day.acceptanceRate * day.confirmed;
  }
  return {
    scans,
    failed,
    fromFallback,
    confirmed,
    costUsd,
    failureRate: scans === 0 ? 0 : failed / scans,
    fallbackRate: scans === 0 ? 0 : fromFallback / scans,
    acceptanceRate: confirmed === 0 ? 0 : acceptedWeighted / confirmed,
  };
}

/** Admin: SnapMyFridge usage per UTC day, cost, fallback and acceptance rates, and the most common unmatched labels. */
export function ScanStatsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [days, setDays] = useState<string>('30');
  const [top, setTop] = useState<string>('10');
  const stats = useGetFridgeScanStats({ days: Number(days), top: Number(top) }, { query: { staleTime: 30_000 } });

  const percent = new Intl.NumberFormat(lang, { style: 'percent', maximumFractionDigits: 1 });
  const money = new Intl.NumberFormat(lang, { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 });
  const whole = new Intl.NumberFormat(lang);
  const dayFormat = new Intl.DateTimeFormat(lang, { dateStyle: 'medium', timeZone: 'UTC' });

  return (
    <div className={adminStyles.page} data-cy="admin-scans">
      <h1 className={adminStyles.title} data-cy="admin-scans-title">
        {t('admin.scans.title')}
      </h1>
      <p className={adminStyles.lead}>{t('admin.scans.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-scans-filters">
        <Select
          label={t('admin.scans.days')}
          value={days}
          options={DAY_OPTIONS.map((value) => ({ value, label: t('admin.scans.daysOption', { count: Number(value) }) }))}
          onChange={(event) => {
            setDays(event.target.value);
          }}
          data-cy="admin-scans-days"
        />
        <Select
          label={t('admin.scans.top')}
          value={top}
          options={TOP_OPTIONS.map((value) => ({ value, label: value }))}
          onChange={(event) => {
            setTop(event.target.value);
          }}
          data-cy="admin-scans-top"
        />
      </div>

      {stats.isError ? (
        <QueryErrorView
          error={stats.error}
          onRetry={() => {
            void stats.refetch();
          }}
        />
      ) : stats.data === undefined ? (
        <SkeletonGroup label={t('common.loading')} data-cy="admin-scans-loading">
          <Skeleton shape="block" />
          <Skeleton shape="block" />
        </SkeletonGroup>
      ) : (
        <StatsBody data={stats.data} percent={percent} money={money} whole={whole} dayFormat={dayFormat} />
      )}
    </div>
  );
}

interface StatsBodyProps {
  data: FridgeScanStatsResponse;
  percent: Intl.NumberFormat;
  money: Intl.NumberFormat;
  whole: Intl.NumberFormat;
  dayFormat: Intl.DateTimeFormat;
}

function StatsBody({ data, percent, money, whole, dayFormat }: StatsBodyProps) {
  const { t } = useTranslation();
  const sum = totals(data.daily);
  const summary: readonly { key: string; label: string; value: string }[] = [
    { key: 'month', label: t('admin.scans.summary.month'), value: `${whole.format(data.monthToDate)} / ${whole.format(data.monthlyCap)}` },
    { key: 'scans', label: t('admin.scans.summary.scans'), value: whole.format(sum.scans) },
    { key: 'cost', label: t('admin.scans.summary.cost'), value: money.format(sum.costUsd) },
    { key: 'failure', label: t('admin.scans.summary.failure'), value: percent.format(sum.failureRate) },
    { key: 'fallback', label: t('admin.scans.summary.fallback'), value: percent.format(sum.fallbackRate) },
    { key: 'acceptance', label: t('admin.scans.summary.acceptance'), value: percent.format(sum.acceptanceRate) },
  ];

  return (
    <>
      <dl className={styles.summary} data-cy="admin-scans-summary">
        {summary.map((item) => (
          <div key={item.key} className={styles.stat} data-cy={`admin-scans-summary-${item.key}`}>
            <dt className={styles.statLabel}>{item.label}</dt>
            <dd className={styles.statValue}>{item.value}</dd>
          </div>
        ))}
      </dl>

      <section aria-labelledby="admin-scans-daily-title" className={styles.section}>
        <h2 id="admin-scans-daily-title" className={styles.sectionTitle}>
          {t('admin.scans.daily.title')}
        </h2>
        {data.daily.length === 0 ? (
          <p className={styles.empty} data-cy="admin-scans-empty">
            {t('admin.scans.empty')}
          </p>
        ) : (
          <div className={styles.scroll} tabIndex={0} role="region" aria-label={t('admin.scans.daily.title')}>
            <table className={styles.table} data-cy="admin-scans-table">
              <thead>
                <tr>
                  <th scope="col">{t('admin.scans.daily.day')}</th>
                  <th scope="col">{t('admin.scans.daily.scans')}</th>
                  <th scope="col">{t('admin.scans.daily.failed')}</th>
                  <th scope="col">{t('admin.scans.daily.poor')}</th>
                  <th scope="col">{t('admin.scans.daily.confirmed')}</th>
                  <th scope="col">{t('admin.scans.daily.cost')}</th>
                  <th scope="col">{t('admin.scans.daily.latency')}</th>
                  <th scope="col">{t('admin.scans.daily.fallback')}</th>
                  <th scope="col">{t('admin.scans.daily.acceptance')}</th>
                  <th scope="col">{t('admin.scans.daily.readyAcceptance')}</th>
                </tr>
              </thead>
              <tbody>
                {data.daily.map((day) => (
                  <tr key={day.day} data-cy="admin-scans-row">
                    <th scope="row">{dayFormat.format(new Date(`${day.day.slice(0, 10)}T00:00:00Z`))}</th>
                    <td>{whole.format(day.scans)}</td>
                    <td>{whole.format(day.failed)}</td>
                    <td>{whole.format(day.poorPhotos)}</td>
                    <td>{whole.format(day.confirmed)}</td>
                    <td>{money.format(day.costUsd)}</td>
                    <td>{t('admin.scans.daily.ms', { value: whole.format(Math.round(day.averageLatencyMs)) })}</td>
                    <td>{percent.format(day.fallbackRate)}</td>
                    <td>{percent.format(day.acceptanceRate)}</td>
                    <td>{percent.format(day.readyAcceptanceRate)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section aria-labelledby="admin-scans-unmatched-title" className={styles.section}>
        <h2 id="admin-scans-unmatched-title" className={styles.sectionTitle}>
          {t('admin.scans.unmatched.title')}
        </h2>
        <p className={styles.hint}>{t('admin.scans.unmatched.hint')}</p>
        {data.topUnmatchedLabels.length === 0 ? (
          <p className={styles.empty} data-cy="admin-scans-unmatched-empty">
            {t('admin.scans.unmatched.empty')}
          </p>
        ) : (
          <div className={styles.scroll} tabIndex={0} role="region" aria-label={t('admin.scans.unmatched.title')}>
            <table className={styles.table} data-cy="admin-scans-unmatched">
              <thead>
                <tr>
                  <th scope="col">{t('admin.scans.unmatched.label')}</th>
                  <th scope="col">{t('admin.scans.unmatched.count')}</th>
                </tr>
              </thead>
              <tbody>
                {data.topUnmatchedLabels.map((item) => (
                  <tr key={item.label} data-cy="admin-scans-unmatched-row">
                    {/* The label is AI output: plain text only. */}
                    <th scope="row">{item.label}</th>
                    <td>{whole.format(item.count)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}
