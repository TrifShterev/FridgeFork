import { useTranslation } from 'react-i18next';
import type { AiOverviewDto } from '../../../api/generated/model/aiOverviewDto';
import { Tag } from '../../../ui/Tag/Tag';
import styles from './Ai.module.css';
import { useAiFormat } from './aiShared';

/** The strip above the tabs: provider, key, kill switch and the month's calls, cost and error rate. */
export function AiOverview({ overview }: { overview: AiOverviewDto }) {
  const { t } = useTranslation();
  const format = useAiFormat();
  const month = overview.monthToDate;

  return (
    <section className={styles.stack} aria-label={t('admin.ai.overview.label')} data-cy="admin-ai-overview">
      {overview.realCalls ? null : (
        <div className={`${styles.banner} ${styles.bannerFake}`} role="status" data-cy="admin-ai-fake-banner">
          {t('admin.ai.overview.fakeBanner')}
        </div>
      )}
      {overview.aiEnabled ? null : (
        <div className={`${styles.banner} ${styles.bannerOff}`} role="status" data-cy="admin-ai-killed-banner">
          {t('admin.ai.overview.killedBanner')}
        </div>
      )}
      <div className={styles.stats}>
        <div className={styles.stat} data-cy="admin-ai-overview-provider">
          <span className={styles.statLabel}>{t('admin.ai.overview.provider')}</span>
          <span className={styles.statValue}>{overview.provider}</span>
        </div>
        <div className={styles.stat} data-cy="admin-ai-overview-key">
          <span className={styles.statLabel}>{t('admin.ai.overview.apiKey')}</span>
          <span className={styles.statValue}>
            <Tag tone={overview.apiKeyConfigured ? 'success' : 'missing'}>
              {overview.apiKeyConfigured ? t('admin.ai.overview.keyConfigured') : t('admin.ai.overview.keyMissing')}
            </Tag>
          </span>
        </div>
        <div className={styles.stat} data-cy="admin-ai-overview-switch">
          <span className={styles.statLabel}>{t('admin.ai.overview.killSwitch')}</span>
          <span className={styles.statValue}>
            <Tag tone={overview.aiEnabled ? 'success' : 'missing'}>
              {overview.aiEnabled ? t('admin.ai.overview.on') : t('admin.ai.overview.off')}
            </Tag>
          </span>
        </div>
        <div className={styles.stat} data-cy="admin-ai-overview-calls">
          <span className={styles.statLabel}>{t('admin.ai.overview.monthCalls')}</span>
          <span className={styles.statValue}>{format.int(month.calls)}</span>
        </div>
        <div className={styles.stat} data-cy="admin-ai-overview-cost">
          <span className={styles.statLabel}>{t('admin.ai.overview.monthCost')}</span>
          <span className={styles.statValue}>{format.money(month.costUsd)}</span>
        </div>
        <div className={styles.stat} data-cy="admin-ai-overview-errors">
          <span className={styles.statLabel}>{t('admin.ai.overview.monthErrorRate')}</span>
          <span className={styles.statValue}>{format.percent(month.errorRate)}</span>
        </div>
      </div>
    </section>
  );
}
