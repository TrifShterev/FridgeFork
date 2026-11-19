import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatCountdown } from '../../lib/countdown';
import { useCountdown } from '../../lib/useCountdown';
import { useNextPlan } from '../../features/pro/useNextPlan';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './QuotaWait.module.css';

export interface QuotaWaitProps {
  /** What ran out: recipe and menu spins, or SnapMyFridge photos. */
  feature: 'spins' | 'photos';
  /** When the oldest counted use leaves the 24 h window (ISO date-time). */
  resetsAt: string;
  /** Offer the plans link (false at the top plan, where nothing gives more). */
  showUpgrade: boolean;
  /** Called once when the timer reaches 0: refetch the quota and turn the control back on. */
  onElapsed?: () => void;
  'data-cy': string;
}

/** "Upgrade for more spins or wait 5 h 12 min": the line next to a control whose 24 h quota is used up. */
export function QuotaWait({ feature, resetsAt, showUpgrade, onElapsed, 'data-cy': dataCy }: QuotaWaitProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const nextPlan = useNextPlan();
  const deadline = Date.parse(resetsAt);
  const seconds = useCountdown(Number.isNaN(deadline) ? null : deadline);
  const elapsed = useRef<string | null>(null);

  useEffect(() => {
    if (seconds > 0 || elapsed.current === resetsAt) return;
    elapsed.current = resetsAt;
    onElapsed?.();
  }, [onElapsed, resetsAt, seconds]);

  const time = formatCountdown(t, seconds);
  // Screen readers hear the time once a minute, not every second.
  const spoken = formatCountdown(t, Math.ceil(seconds / 60) * 60);

  return (
    <p className={styles.line} data-cy={dataCy}>
      {showUpgrade ? (
        <>
          <Link to={nextPlan === null ? paths.pro(lang) : paths.pro(lang, { plan: nextPlan })} className={styles.link} data-cy={`${dataCy}-upgrade`}>
            {t(`quota.upgrade.${feature}`)}
          </Link>{' '}
          {t('quota.orWait')}
        </>
      ) : (
        t('quota.waitOnly')
      )}{' '}
      <span className={styles.timer} aria-hidden="true" data-cy={`${dataCy}-timer`}>
        {time}
      </span>
      <VisuallyHidden role="status" aria-live="polite">
        {t('quota.spoken', { time: spoken })}
      </VisuallyHidden>
    </p>
  );
}
