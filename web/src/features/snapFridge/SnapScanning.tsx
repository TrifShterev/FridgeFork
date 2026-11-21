import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import styles from './SnapCapture.module.css';

/** After this many seconds the scan is called slow and the message changes. */
export const SLOW_SCAN_SECONDS = 15;

export interface SnapScanningProps {
  /** Object URL of the photo being analysed; the thumbnail is left out when there is none. */
  photoUrl: string | null;
  onCancel: () => void;
}

/** The wait for a scan: thumbnail, elapsed time, a "taking longer" note after 15 s, and a Cancel button. */
export function SnapScanning({ photoUrl, onCancel }: SnapScanningProps) {
  const { t } = useTranslation();
  const [seconds, setSeconds] = useState(0);

  useEffect(() => {
    const started = Date.now();
    const timer = window.setInterval(() => {
      setSeconds(Math.floor((Date.now() - started) / 1000));
    }, 1000);
    return () => {
      window.clearInterval(timer);
    };
  }, []);

  const slow = seconds >= SLOW_SCAN_SECONDS;

  return (
    <div className={styles.scanning} data-cy="snap-scanning">
      {photoUrl ? <img src={photoUrl} alt={t('snap.photoAlt')} className={styles.thumb} data-cy="snap-scanning-photo" /> : <Skeleton shape="block" width="md" />}
      {/* One status region: the line changes once, when the scan turns slow, instead of every second. */}
      <div role="status">
        <p className={styles.noticeText} data-cy="snap-scanning-text">
          {slow ? t('snap.scanningSlow') : t('snap.scanning')}
        </p>
      </div>
      <p className={styles.lead}>{t('snap.scanningHint')}</p>
      <p className={styles.elapsed} aria-hidden="true" data-cy="snap-scanning-elapsed">
        {t('snap.elapsed', { seconds })}
      </p>
      <Button variant="outline" size="md" onClick={onCancel} data-cy="snap-scanning-cancel">
        {t('snap.cancelScan')}
      </Button>
    </div>
  );
}
