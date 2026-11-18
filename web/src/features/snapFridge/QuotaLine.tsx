import { useTranslation } from 'react-i18next';
import type { ScanQuotaDto } from '../../api/generated/model/scanQuotaDto';
import { useLanguage } from '../../i18n/useLanguage';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import { formatResetTime } from './scanTime';
import styles from './SnapCapture.module.css';

/**
 * "2 of 3 left · resets at 02:00" for a limited plan, "Unlimited photos" for a plan without a limit. At 0 it is the
 * "Upgrade for more photos or wait 5 h 12 min" line with a live timer; when the timer ends `onElapsed` refetches the
 * quota. The reset is shown in the user's local time. Nothing while the quota has not loaded.
 */
export function QuotaLine({ quota, onElapsed }: { quota: ScanQuotaDto | undefined; onElapsed?: () => void }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  if (!quota) return null;

  if (quota.dailyLimit === null) {
    return (
      <p className={styles.quota} data-cy="snap-quota" data-state="unlimited">
        {t('snap.quota.unlimited')}
      </p>
    );
  }

  const left = Math.max(0, quota.remaining ?? quota.dailyLimit - quota.usedToday);
  if (left === 0) {
    return (
      <div className={styles.quota}>
        <QuotaWait
          feature="photos"
          resetsAt={quota.resetsAt}
          showUpgrade
          {...(onElapsed ? { onElapsed } : {})}
          data-cy="snap-quota"
        />
      </div>
    );
  }

  const time = formatResetTime(lang, quota.resetsAt);
  return (
    <p className={styles.quota} data-cy="snap-quota" data-state="left">
      <span data-cy="snap-quota-count">{t('snap.quota.left', { left, limit: quota.dailyLimit })}</span>
      {time ? <span data-cy="snap-quota-reset">{` · ${t('snap.quota.resets', { time })}`}</span> : null}
    </p>
  );
}
