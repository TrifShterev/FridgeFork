import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './Auth.module.css';
import { formatCountdown } from '../../lib/countdown';

interface LockoutNoticeProps {
  /** Seconds left in the throttle wait (from `useCountdown`). The visible countdown renders only above 0. */
  seconds: number;
  'data-cy': string;
}

/**
 * "Too many attempts. Try again in 0:27." shown as a ticking countdown.
 * Screen readers hear it only twice: a hidden polite live region announces the starting time when the wait begins
 * and "You can try again now." when it ends. The visible ticking text is aria-hidden so it is not read every second.
 */
export function LockoutNotice({ seconds, 'data-cy': dataCy }: LockoutNoticeProps) {
  const { t } = useTranslation();
  const [announcement, setAnnouncement] = useState({ active: false, text: '' });

  // Adjust state while rendering (React's documented pattern) on the start and end transitions only.
  if (seconds > 0 && !announcement.active) {
    setAnnouncement({
      active: true,
      text: t('auth.errors.lockedOutCountdown', { time: formatCountdown(t, seconds) }),
    });
  } else if (seconds <= 0 && announcement.active) {
    setAnnouncement({ active: false, text: t('auth.errors.lockedOutOver') });
  }

  return (
    <>
      <VisuallyHidden role="status" aria-live="polite" aria-atomic="true">
        {announcement.text}
      </VisuallyHidden>
      {seconds > 0 ? (
        <p className={styles.lockout} aria-hidden="true" data-cy={dataCy}>
          {t('auth.errors.lockedOutCountdown', { time: formatCountdown(t, seconds) })}
        </p>
      ) : null}
    </>
  );
}
