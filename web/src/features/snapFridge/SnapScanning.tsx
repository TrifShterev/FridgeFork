import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { SnapLoader } from '../../ui/SnapLoader/SnapLoader';
import styles from './SnapCapture.module.css';

/** After this many seconds the scan is called slow and the message changes. */
export const SLOW_SCAN_SECONDS = 15;

export interface SnapScanningProps {
  onCancel: () => void;
}

/** The wait for a scan: the SnapLoader visual with Cancel, a "taking longer" note after 15 s, and the elapsed time. */
export function SnapScanning({ onCancel }: SnapScanningProps) {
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
    <div className={styles.scanning}>
      <SnapLoader onCancel={onCancel} data-cy="snap-scanning" />
      {/* One status region: the line changes once, when the scan turns slow, instead of every second. */}
      <div role="status" className={styles.scanNotes}>
        <p className={styles.noticeText} data-cy="snap-scanning-text">
          {slow ? t('snap.scanningSlow') : t('snap.scanning')}
        </p>
      </div>
      <p className={styles.lead}>{t('snap.scanningHint')}</p>
      <p className={styles.elapsed} aria-hidden="true" data-cy="snap-scanning-elapsed">
        {t('snap.elapsed', { seconds })}
      </p>
    </div>
  );
}
