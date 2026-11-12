import { useTranslation } from 'react-i18next';
import type { ScanQuotaDto } from '../../api/generated/model/scanQuotaDto';
import { useLanguage } from '../../i18n/useLanguage';
import { formatResetTime } from './scanTime';
import styles from './SnapCapture.module.css';

/**
 * "2 of 3 left today · resets at 02:00" for a limited plan, "Unlimited photos" for a plan without a daily limit.
 * The reset is shown in the user's local time. Nothing while the quota has not loaded.
 */
export function QuotaLine({ quota }: { quota: ScanQuotaDto | undefined }) {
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

  const time = formatResetTime(lang, quota.resetsAt);
  const left = Math.max(0, quota.remaining ?? quota.dailyLimit - quota.usedToday);
  const text =
    left === 0
      ? t('snap.quota.used', { limit: quota.dailyLimit })
      : t('snap.quota.left', { left, limit: quota.dailyLimit });
  return (
    <p className={styles.quota} data-cy="snap-quota" data-state={left === 0 ? 'used' : 'left'}>
      <span data-cy="snap-quota-count">{text}</span>
      {time ? <span data-cy="snap-quota-reset">{` · ${t('snap.quota.resets', { time })}`}</span> : null}
    </p>
  );
}
