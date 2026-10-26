import { useTranslation } from 'react-i18next';
import { useGetGoLiveStatus } from '../../api/generated/endpoints/admin/admin';
import type { GoLiveLanguageDto } from '../../api/generated/model/goLiveLanguageDto';
import { QueryErrorView } from '../../app/QueryErrorView';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { Tag } from '../../ui/Tag/Tag';
import styles from './Admin.module.css';

function formatDate(value: string | null, language: string): string | null {
  if (value === null) return null;
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return null;
  return new Intl.DateTimeFormat(language, { dateStyle: 'long' }).format(date);
}

function formatDateTime(value: string, language: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat(language, { dateStyle: 'medium', timeStyle: 'short' }).format(date);
}

/** Go-live progress: a bar per language, the weekly pace and the estimated finish date. */
export function GoLivePage() {
  const { t, i18n } = useTranslation();
  const status = useGetGoLiveStatus({ query: { staleTime: 10_000 } });

  if (status.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-golive-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (status.isError) {
    return (
      <QueryErrorView
        error={status.error}
        onRetry={() => {
          void status.refetch();
        }}
      />
    );
  }

  const data = status.data;
  const finish = formatDate(data.estimatedFinishDate, i18n.language);

  return (
    <div className={styles.page} data-cy="admin-golive">
      <h1 className={styles.title} data-cy="admin-golive-title">
        {t('admin.golive.title')}
      </h1>
      <p className={styles.lead}>{t('admin.golive.lead', { total: data.totalRecipes })}</p>

      <div className={styles.gate} data-cy="admin-golive-gate">
        <Tag tone={data.launchGateMet ? 'success' : 'notice'} size="large" data-cy="admin-golive-gate-status">
          {data.launchGateMet ? t('admin.golive.gateMet') : t('admin.golive.gateNotMet')}
        </Tag>
        <p data-cy="admin-golive-finish">
          {finish ? t('admin.golive.finish', { date: finish }) : t('admin.golive.finishUnknown')}
        </p>
      </div>

      <ul className={styles.languages}>
        {data.languages.map((language) => (
          <LanguageProgress key={language.lang} language={language} locale={i18n.language} />
        ))}
      </ul>

      <p className={styles.hint} data-cy="admin-golive-generated">
        {t('admin.golive.generated', { time: formatDateTime(data.generatedAt, i18n.language) })}
      </p>
    </div>
  );
}

function LanguageProgress({ language, locale }: { language: GoLiveLanguageDto; locale: string }) {
  const { t } = useTranslation();
  const finish = formatDate(language.estimatedFinishDate, locale);
  const maxWeek = Math.max(1, ...language.approvalsPerWeek.map((week) => week.count));
  const percent = Math.round(language.percentReviewed * 10) / 10;

  return (
    <li className={styles.language} data-cy={`admin-golive-${language.lang}`}>
      <ProgressBar
        value={language.reviewed}
        max={Math.max(language.total, 1)}
        label={t('admin.golive.languageLabel', { language: t(`language.${language.lang}`) })}
        valueText={t('admin.golive.progressText', { reviewed: language.reviewed, total: language.total, percent })}
        hint={t('admin.golive.remaining', { count: language.remaining })}
        tone={language.remaining === 0 ? 'success' : 'accent'}
        data-cy={`admin-golive-${language.lang}-progress`}
      />
      <dl className={styles.facts}>
        <div>
          <dt>{t('admin.golive.pace')}</dt>
          <dd data-cy={`admin-golive-${language.lang}-pace`}>{t('admin.golive.paceValue', { count: language.weeklyPace })}</dd>
        </div>
        <div>
          <dt>{t('admin.golive.estimate')}</dt>
          <dd data-cy={`admin-golive-${language.lang}-estimate`}>{finish ?? t('admin.golive.finishUnknown')}</dd>
        </div>
      </dl>
      <figure className={styles.weeks}>
        <figcaption className={styles.hint}>{t('admin.golive.weeks')}</figcaption>
        <ol className={styles.weekBars} data-cy={`admin-golive-${language.lang}-weeks`}>
          {language.approvalsPerWeek.map((week) => (
            <li key={week.weekStart} className={styles.weekItem}>
              <progress
                className={styles.weekBar}
                value={week.count}
                max={maxWeek}
                aria-label={t('admin.golive.weekLabel', {
                  date: formatDate(week.weekStart, locale) ?? week.weekStart,
                  count: week.count,
                })}
              />
              <span className={styles.weekCount}>{week.count}</span>
            </li>
          ))}
        </ol>
      </figure>
    </li>
  );
}
